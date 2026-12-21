using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Cli;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>environment.json</c> (contract §6.8, §4.2): the environment switch. The kinds of case:
/// <c>resolve</c> (a config, optionally <c>TRADESMART_ENVIRONMENT</c>, through the constructor or <c>FromEnv</c>, for a
/// client or a stream, with the warnings it logs), <c>variables</c> (which variables and saved logins each environment
/// reads, for a client and a stream, and the notes its errors end with), <c>token_file</c> (the default file names, and
/// the token file's environment on read, save and logout), <c>auth_note</c>, <c>server_auth</c> and
/// <c>generate_session</c> (the environment note on an authentication refusal the server sent).
/// </summary>
/// <remarks>
/// The vectors' messages name the Python login and logout commands; this SDK's are <c>dnx TradeSmart.Tool login</c> and
/// <c>dnx TradeSmart.Tool logout</c>, so its messages are compared with those commands mapped back to the Python ones.
/// The environment is always an injected <see cref="IEnvironment"/>, never the process's.
/// </remarks>
public sealed class EnvironmentVectorsTests : IDisposable
{
    private const string File = "environment.json";

    private static readonly Dictionary<string, string?> SyntheticCredentials = new()
    {
        ["TRADESMART_CLIENT_ID"] = "PRODID1",
        ["TRADESMART_ACCESS_TOKEN"] = "production-token-1",
        ["TRADESMART_SANDBOX_CLIENT_ID"] = "SANDID1",
        ["TRADESMART_SANDBOX_ACCESS_TOKEN"] = "sandbox-token-1",
    };

    private static readonly DateTimeOffset Now = new(2026, 11, 10, 4, 0, 0, TimeSpan.Zero);

    /// <summary>The sandbox host, derived from the published constant (never written on its own).</summary>
    private static readonly string SandboxHost = new Uri(ClientConfig.SandboxBaseUrl).Host;

    private readonly List<TestEnvironment> _environments = [];
    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (TestEnvironment environment in _environments)
        {
            environment.Dispose();
        }

        foreach (string folder in _folders)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Best effort.
            }
        }
    }

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)Hosts(vector.Input)!;
        object? expected = Hosts(vector.Expected);
        Dictionary<string, object?> got = (string)input["function"]! switch
        {
            "resolve" => Resolve(input),
            "variables" => Variables(input, ref expected),
            "token_file" => TokenFileCase(input),
            "auth_note" => AuthNote(input),
            "server_auth" => ServerAuth(input, generateSession: false),
            "generate_session" => ServerAuth(input, generateSession: true),
            var other => throw new InvalidOperationException("unknown function " + other + " in " + name),
        };

        Assert.True(
            JsonValues.Equal(expected, got),
            "case " + name + ": expected " + Show(expected) + " but got " + Show(got));
    }

    /// <summary>A copy of a vector value with <c>&lt;sandbox-host&gt;</c> and <c>&lt;SANDBOX-HOST&gt;</c> replaced.</summary>
    private static object? Hosts(object? value)
    {
        switch (value)
        {
            case string text:
                return text.Replace("<sandbox-host>", SandboxHost, StringComparison.Ordinal)
                    .Replace("<SANDBOX-HOST>", SandboxHost.ToUpperInvariant(), StringComparison.Ordinal);
            case OrderedMap map:
                var copy = new OrderedMap();
                foreach (KeyValuePair<string, object?> pair in map)
                {
                    copy.Set(pair.Key, Hosts(pair.Value));
                }

                return copy;
            case IReadOnlyList<object?> list:
                return list.Select(Hosts).ToList();
            default:
                return value;
        }
    }

    // ---- resolve -----------------------------------------------------------------------------------

    private TestEnvironment Env(IEnumerable<KeyValuePair<string, string?>> extra)
    {
        var env = TestEnvironment.Create(new Dictionary<string, string?>(extra));
        _environments.Add(env);
        return env;
    }

    private Dictionary<string, object?> Resolve(OrderedMap input)
    {
        string? variable = input["variable"] as string;
        bool fromEnv = input["from_env"] is true;
        bool stream = input["stream"] is true;
        var extra = new Dictionary<string, string?>(SyntheticCredentials);
        if (variable is not null)
        {
            // The constructor never reads it, even a bad one: it is in the injected environment too.
            extra[Environments.Variable] = variable;
        }

        TestEnvironment env = Env(extra);
        var logs = new InMemoryLoggerProvider();
        using ILoggerFactory factory = logs.CreateFactory();
        var got = new Dictionary<string, object?>();
        try
        {
            ClientConfig config = ClientConfig.FromDictionary((OrderedMap)input["config"]!) with { LoggerFactory = factory };
            ClientConfig resolved;
            TradeSmartEnvironment environment;
            if (stream)
            {
                var options = new TradeSmartStreamOptions { Config = config };
                using TradeSmartStream built = fromEnv
                    ? TradeSmartStream.FromEnv(options, env, new FakeClock(Now))
                    : new TradeSmartStream("X", "synthetic-token", options);
                resolved = built.Config;
                environment = built.Environment;
            }
            else
            {
                var options = new TradeSmartOptions { Config = config };
                using TradeSmart client = fromEnv
                    ? TradeSmart.FromEnv(config, null, env, new FakeClock(Now), null)
                    : new TradeSmart("X", options, null, env, new FakeClock(Now), null);
                resolved = client.Config;
                environment = client.Environment;
            }

            got["base_url"] = resolved.BaseUrl;
            got["ws_url"] = resolved.WsUrl;
            got["authorize_url"] = resolved.AuthorizeUrl;
            got["script_master_base_url"] = resolved.ScriptMasterBaseUrl;
            got["environment"] = Environments.Wire(environment);
            got["warnings"] = logs.Lines
                .Where(line => line.Category == SdkLog.RootName && line.Level >= LogLevel.Warning)
                .Select(line => (object?)line.Message)
                .ToList();
        }
        catch (ConfigurationException e)
        {
            got.Clear();
            got["error"] = "ConfigurationError";
            got["message"] = e.Message;
        }

        return got;
    }

    // ---- variables ---------------------------------------------------------------------------------

    private Dictionary<string, object?> Variables(OrderedMap input, ref object? expected)
    {
        // The per-user config home: the default token folder is <it>/tradesmart, whatever the platform.
        string configHome = Path.Combine(Path.GetTempPath(), "tradesmart-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configHome);
        _folders.Add(configHome);
        var extra = new Dictionary<string, string?>
        {
            ["TRADESMART_TOKEN_FILE"] = null,
            ["XDG_CONFIG_HOME"] = configHome,
            ["APPDATA"] = configHome,
        };
        TestEnvironment probe = Env(extra);
        string tokenFolder = Path.GetDirectoryName(TokenFile.ResolvePath(probe, TradeSmartEnvironment.Production))!;
        foreach (KeyValuePair<string, object?> pair in (OrderedMap)input["set"]!)
        {
            extra[pair.Key] = ((string?)pair.Value)?.Replace("<token-folder>", tokenFolder, StringComparison.Ordinal);
        }

        if (input["variable"] is string variable)
        {
            extra[Environments.Variable] = variable;
        }

        if (input.TryGetValue("saved", out object? saved) && saved is OrderedMap files)
        {
            foreach (KeyValuePair<string, object?> file in files)
            {
                TokenFiles.WriteText(
                    Path.Join(tokenFolder, file.Key),
                    file.Value is "not_json" ? "{not json" : LoginContent((OrderedMap)file.Value!, longPast: true));
            }
        }

        // The pointer of a production error names the default sandbox token file.
        string sandboxDefault = Path.Join(tokenFolder, TokenFile.SandboxFileName);
        if (expected is OrderedMap map && map.TryGetValue("ends_with", out object? end) && end is string text)
        {
            map.Set("ends_with", text.Replace("<path>", sandboxDefault, StringComparison.Ordinal));
        }

        TestEnvironment env = Env(extra);
        var clock = new FakeClock(Now);
        var got = new Dictionary<string, object?>();
        var config = ClientConfig.FromDictionary(
            input.TryGetValue("config", out object? given) && given is OrderedMap c ? c : new OrderedMap());
        try
        {
            if (input["stream"] is true)
            {
                using var stream = TradeSmartStream.FromEnv(new TradeSmartStreamOptions { Config = config }, env, clock);
                got["environment"] = Environments.Wire(stream.Environment);
                got["client_id"] = stream.Credentials.ClientId;
                got["access_token"] = stream.Credentials.Token.Reveal();
            }
            else
            {
                using var client = TradeSmart.FromEnv(config, null, env, clock, null);
                TradeSmartEnvironment environment = client.Environment;
                ResolvedCredentials resolved =
                    EnvResolver.Resolve(env, clock, EnvResolver.Kind.Client, true, environment);
                got["environment"] = Environments.Wire(environment);
                got["client_id"] = client.ClientId;
                got["access_token"] = Bearer(client);
                got["app_key"] = resolved.AppKey?.Reveal();
                got["secret_key"] = resolved.SecretKey?.Reveal();
            }
        }
        catch (Exception e) when (e is ConfigurationException or AuthenticationException)
        {
            got.Clear();
            got["error"] = e is AuthenticationException ? "AuthenticationError" : "ConfigurationError";
            foreach (KeyValuePair<string, object?> pair in Named(e.Message))
            {
                got[pair.Key] = pair.Value;
            }
        }

        return got;
    }

    private static string? Bearer(TradeSmart client)
    {
        try
        {
            return client.HeldCredentials.Bearer("Test");
        }
        catch (AuthenticationException)
        {
            return null; // an App Key without a token builds a client; its first call names the reason
        }
    }

    /// <summary>
    /// The names of the variables, the environment of the login command, how often that command appears and the pinned
    /// note a message ends with.
    /// </summary>
    private static Dictionary<string, object?> Named(string message)
    {
        List<string> names = [Environments.Variable];
        foreach (TradeSmartEnvironment environment in (TradeSmartEnvironment[])[TradeSmartEnvironment.Production, TradeSmartEnvironment.Sandbox])
        {
            Environments.EnvironmentVariables v = Environments.VariablesFor(environment);
            names.AddRange([v.ClientId, v.AccessToken, v.AppKey, v.SecretKey, v.TokenFile]);
        }

        string sandboxCommand = Environments.LoginCommand(TradeSmartEnvironment.Sandbox);
        string productionCommand = Environments.LoginCommand(TradeSmartEnvironment.Production);
        int sandboxCount = Count(message, sandboxCommand);
        int productionCount = Count(message, productionCommand) - sandboxCount;
        string? login = sandboxCount > 0 ? "sandbox" : productionCount > 0 ? "production" : null;

        string? endsWith = null;
        int pointer = message.LastIndexOf(" (a sandbox login exists at ", StringComparison.Ordinal);
        if (message.EndsWith(" " + Environments.VariableNote, StringComparison.Ordinal))
        {
            endsWith = " " + Environments.VariableNote;
        }
        else if (pointer >= 0)
        {
            endsWith = message[pointer..];
        }

        return new Dictionary<string, object?>
        {
            ["names"] = names.Where(n => message.Contains(n, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).Cast<object?>().ToList(),
            ["login_for"] = login,
            ["login_count"] = new JsonNumber((login == "sandbox" ? sandboxCount : productionCount)
                .ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ["ends_with"] = endsWith,
        };
    }

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // ---- token_file --------------------------------------------------------------------------------

    private static string InPythonWords(string text) =>
        text.Replace(Cli.Prog + " ", "python -m tradesmart ", StringComparison.Ordinal);

    private Dictionary<string, object?> TokenFileCase(OrderedMap input)
    {
        string operation = (string)input["operation"]!;
        TradeSmartEnvironment environment = (string?)input["environment"] == "sandbox"
            ? TradeSmartEnvironment.Sandbox
            : TradeSmartEnvironment.Production;
        var got = new Dictionary<string, object?>();
        if (operation == "default_path")
        {
            var extra = new Dictionary<string, string?> { ["TRADESMART_TOKEN_FILE"] = null, ["TRADESMART_SANDBOX_TOKEN_FILE"] = null };
            foreach (KeyValuePair<string, object?> pair in (OrderedMap)input["set"]!)
            {
                extra[pair.Key] = (string?)pair.Value;
            }

            TestEnvironment env = Env(extra);
            string file = TokenFile.ResolvePath(env, environment);
            // The default lies in the production default's folder; a variable names its own file.
            string defaultFolder = Path.GetDirectoryName(
                TokenFile.ResolvePath(new HidingTokenFiles(env), TradeSmartEnvironment.Production))!;
            got["name"] = Path.GetFileName(file);
            got["from"] = Path.GetDirectoryName(file) == defaultFolder ? "default" : "variable";
            return got;
        }

        TestEnvironment home = Env(new Dictionary<string, string?>());
        string tokenFile = Path.Combine(home.Root, "vectors", "token-file.json");
        if (operation == "keys_file_name")
        {
            got["name"] = Path.GetFileName(KeyFile.PathFor(tokenFile, environment));
            return got;
        }

        string placeholder = tokenFile;
        if (operation == "write")
        {
            var issued = DateTimeOffset.Parse("2026-11-10T09:15:30+05:30", System.Globalization.CultureInfo.InvariantCulture);
            TokenFile.Write(
                tokenFile,
                new StoredLogin("TEST123", new Secret("synthetic-token"), issued, Expiry.Next(issued)),
                home.Platform,
                environment: environment);
            var data = (OrderedMap)JsonReader.Parse(System.IO.File.ReadAllBytes(tokenFile))!;
            got["keys"] = data.Keys.Cast<object?>().ToList();
            got["environment"] = data.TryGetValue("environment", out object? value) ? value : null;
            return got;
        }

        if (input["existing"] is { } existing)
        {
            TokenFiles.WriteText(
                tokenFile,
                existing is "not_json" ? "{not json" : LoginContent((OrderedMap)existing, longPast: false));
        }

        switch (operation)
        {
            case "read":
                try
                {
                    got["client_id"] = TokenFile.Read(tokenFile, new FakeClock(Now), home.Platform, environment)!.ClientId;
                }
                catch (ConfigurationException e)
                {
                    got["error"] = "invalid";
                    got["message"] = InPythonWords(e.Message.Replace(placeholder, "<path>", StringComparison.Ordinal));
                }

                break;
            case "save" or "logout":
                // The suffix depends only on the variable being set (not blank), never on --sandbox.
                bool variableSet = input.TryGetValue("variable", out object? named)
                    && named is string variable && !string.IsNullOrWhiteSpace(variable);
                string pathArg = Login.PathArg(tokenFile, home.Platform);
                string? problem = operation == "save"
                    ? TokenFile.RefuseSave(tokenFile, environment, home.Platform, pathArg, variableSet)
                    : TokenFile.RefuseLogout(tokenFile, environment, home.Platform, pathArg, variableSet);
                if (problem is null)
                {
                    got["allowed"] = true;
                }
                else
                {
                    got["error"] = "refused";
                    got["message"] = InPythonWords(
                        problem.Replace(pathArg, "<path-arg>", StringComparison.Ordinal)
                            .Replace(placeholder, "<path>", StringComparison.Ordinal));
                }

                break;
            default:
                Assert.Fail("unknown operation " + operation);
                break;
        }

        return got;
    }

    private static string LoginContent(OrderedMap extra, bool longPast)
    {
        var content = new JsonObject
        {
            ["client_id"] = "TEST123",
            ["access_token"] = "synthetic-token",
            ["issued_at"] = longPast ? "2020-01-01T09:15:30+05:30" : "2026-11-10T09:15:30+05:30",
            ["expires_at"] = longPast ? "2020-01-02T06:00:00+05:30" : "2026-11-11T06:00:00+05:30",
        };
        foreach (KeyValuePair<string, object?> pair in extra)
        {
            content[pair.Key] = pair.Value switch
            {
                null => null,
                string text => JsonValue.Create(text),
                bool flag => JsonValue.Create(flag),
                JsonNumber number => JsonNode.Parse(number.Text),
                _ => throw new InvalidOperationException("unsupported value in an 'existing' object"),
            };
        }

        return content.ToJsonString();
    }

    // ---- auth_note, server_auth, generate_session ----------------------------------------------------

    private static Dictionary<string, object?> AuthNote(OrderedMap input)
    {
        var config = ClientConfig.FromDictionary((OrderedMap)input["config"]!);
        bool stream = (string)input["side"]! == "stream";
        string note;
        if (stream)
        {
            using var built = new TradeSmartStream("X", "synthetic-token", new TradeSmartStreamOptions { Config = config });
            note = Environments.AuthNote(built.Config, stream: true);
        }
        else
        {
            using var client = new TradeSmart("X", new TradeSmartOptions { Config = config });
            note = Environments.AuthNote(client.Config, stream: false);
        }

        return new Dictionary<string, object?> { ["note"] = note };
    }

    private Dictionary<string, object?> ServerAuth(OrderedMap input, bool generateSession)
    {
        var config = ClientConfig.FromDictionary((OrderedMap)input["config"]!);
        int status = int.Parse(((JsonNumber)input["status"]!).Text, System.Globalization.CultureInfo.InvariantCulture);
        var transport = new InMemoryTransport();
        transport.Reply(ScriptedReply.Of(status, (string)input["body"]!), 10);
        var clock = new FakeClock(Now);
        TestEnvironment env = Env(new Dictionary<string, string?>());
        var options = generateSession
            ? new TradeSmartOptions { AppKey = "synthetic-app-key", SecretKey = "synthetic-secret-key", Config = config }
            : new TradeSmartOptions { AccessToken = "synthetic-token", Config = config };
        using var client = new TradeSmart("SYNTH01", options, transport, env, clock, new AdvancingSleeper(clock));
        var got = new Dictionary<string, object?>();
        try
        {
            if (generateSession)
            {
                client.GenerateSession("synthetic-code");
            }
            else
            {
                client.Margins();
            }

            got["error"] = null;
        }
        catch (ApiException e)
        {
            got["error"] = e.GetType() == typeof(AuthenticationException) ? "AuthenticationError"
                : e.GetType() == typeof(ApiException) ? "APIError"
                : e.GetType().Name;
            got["message"] = e.Message;
        }

        return got;
    }

    private static string Show(object? value) => value switch
    {
        null => "null",
        string text => "\"" + text + "\"",
        JsonNumber number => number.Text,
        IReadOnlyDictionary<string, object?> map => "{" + string.Join(", ", map.Select(p => p.Key + ": " + Show(p.Value))) + "}",
        IReadOnlyList<object?> list => "[" + string.Join(", ", list.Select(Show)) + "]",
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>An environment without the two token file variables: where the default token file lives.</summary>
    private sealed class HidingTokenFiles(IEnvironment inner) : IEnvironment
    {
        public string HomeFolder => inner.HomeFolder;

        public Platform Platform => inner.Platform;

        public string CurrentDirectory => inner.CurrentDirectory;

        public string? Get(string name) =>
            name is "TRADESMART_TOKEN_FILE" or "TRADESMART_SANDBOX_TOKEN_FILE" ? null : inner.Get(name);
    }
}

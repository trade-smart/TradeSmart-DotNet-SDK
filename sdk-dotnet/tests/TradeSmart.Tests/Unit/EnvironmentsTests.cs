using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Cli;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The environment switch (contract §6.8): resolution of the addresses, the selector variable, each environment's own
/// variables and saved login, and the streams. Every environment is an injected <see cref="IEnvironment"/>; the sandbox
/// host is always derived from the published constants, never typed.
/// </summary>
public sealed class EnvironmentsTests : IDisposable
{
    private const string ProductionId = "PRODID1";
    private const string SandboxId = "SANDID1";
    private const string ProductionToken = "production-token-1";
    private const string SandboxToken = "sandbox-token-1";
    private const string ProductionHost = "v2api.tradesmartonline.in";

    private static readonly DateTimeOffset Now = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Issued = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);

    private static readonly string SandboxHost = new Uri(ClientConfig.SandboxBaseUrl).Host;

    private readonly List<TestEnvironment> _environments = [];
    private readonly FakeClock _clock = new(Now);

    public void Dispose()
    {
        foreach (TestEnvironment environment in _environments)
        {
            environment.Dispose();
        }
    }

    private TestEnvironment Env(params (string Name, string? Value)[] variables)
    {
        var environment = TestEnvironment.Create(variables.ToDictionary(v => v.Name, v => v.Value));
        _environments.Add(environment);
        return environment;
    }

    private static ClientConfig Sandbox => new() { Environment = TradeSmartEnvironment.Sandbox };

    private TradeSmart FromEnv(TestEnvironment env, ClientConfig? config = null) =>
        TradeSmart.FromEnv(config, null, env, _clock, null);

    private static TradeSmart Build(ClientConfig config) => new("X", new TradeSmartOptions { Config = config });

    private static string DefaultFolder(TestEnvironment env) =>
        Path.GetDirectoryName(TokenFile.ResolvePath(new HidingTokenFiles(env), TradeSmartEnvironment.Production))!;

    private static StoredLogin Login(string clientId, string token) =>
        new(clientId, new Secret(token), Issued, Expiry.Next(Issued));

    private static string? Bearer(TradeSmart client)
    {
        try
        {
            return client.HeldCredentials.Bearer("Test");
        }
        catch (AuthenticationException)
        {
            return null;
        }
    }

    private static string Message(Action action) => Assert.Throws<ConfigurationException>(action).Message;

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // ---- the published addresses -----------------------------------------------------------------------

    [Fact]
    public void TheConstantsAreTheSandboxAddresses()
    {
        Assert.Equal(ClientConfig.SandboxBaseUrl, "https://" + SandboxHost + "/NorenWClientAPIV2");
        Assert.Equal(ClientConfig.SandboxWsUrl, "wss://" + SandboxHost + "/NorenWSAPIExtra/");
        Assert.Equal(ClientConfig.SandboxAuthorizeUrl, "https://" + SandboxHost + "/OAuthlogin/authorize/oauth");
        Assert.Equal(ClientConfig.SandboxScriptMasterBaseUrl, ClientConfig.Default.ScriptMasterBaseUrl);
        Assert.NotEqual(ProductionHost, SandboxHost);
        Assert.Equal(SandboxHost, new Uri(ClientConfig.SandboxWsUrl).Host);
        Assert.Equal(SandboxHost, new Uri(ClientConfig.SandboxAuthorizeUrl).Host);
    }

    // ---- resolution ------------------------------------------------------------------------------------

    [Fact]
    public void NotSetIsProductionAndKeepsTheDefaults()
    {
        using TradeSmart client = Build(ClientConfig.Default);

        Assert.Equal(TradeSmartEnvironment.Production, client.Environment);
        Assert.Equal(ClientConfig.Default.BaseUrl, client.Config.BaseUrl);
        Assert.Equal(ClientConfig.Default.WsUrl, client.Config.WsUrl);
        Assert.Equal(TradeSmartEnvironment.Production, client.Config.Environment);
    }

    [Fact]
    public void TheDefaultConfigLeavesTheEnvironmentUnset()
    {
        Assert.Null(ClientConfig.Default.Environment);
        Assert.Null(new ClientConfig().Environment);
    }

    [Fact]
    public void SandboxReplacesEveryAddressLeftAtItsDefault()
    {
        using TradeSmart client = Build(Sandbox);

        Assert.Equal(TradeSmartEnvironment.Sandbox, client.Environment);
        Assert.Equal(ClientConfig.SandboxBaseUrl, client.Config.BaseUrl);
        Assert.Equal(ClientConfig.SandboxWsUrl, client.Config.WsUrl);
        Assert.Equal(ClientConfig.SandboxAuthorizeUrl, client.Config.AuthorizeUrl);
        Assert.Equal(ClientConfig.SandboxScriptMasterBaseUrl, client.Config.ScriptMasterBaseUrl);
    }

    [Fact]
    public void ADefaultBaseUrlWithATrailingSlashIsStillTheDefault()
    {
        using TradeSmart client = Build(Sandbox with { BaseUrl = ClientConfig.Default.BaseUrl + "/" });

        Assert.Equal(ClientConfig.SandboxBaseUrl, client.Config.BaseUrl);
    }

    [Fact]
    public void AHandSetAddressIsKept()
    {
        using TradeSmart client = Build(Sandbox with { BaseUrl = "https://proxy.example/api", WsUrl = "ws://127.0.0.1:8765/" });

        Assert.Equal("https://proxy.example/api", client.Config.BaseUrl);
        Assert.Equal("ws://127.0.0.1:8765/", client.Config.WsUrl);
        Assert.Equal(ClientConfig.SandboxAuthorizeUrl, client.Config.AuthorizeUrl);
    }

    [Fact]
    public void ASandboxAddressSetByHandDoesNotMakeTheClientASandboxOne()
    {
        using TradeSmart client = Build(new ClientConfig { BaseUrl = ClientConfig.SandboxBaseUrl, WsUrl = ClientConfig.SandboxWsUrl });

        Assert.Equal(TradeSmartEnvironment.Production, client.Environment);
        Assert.Equal(ClientConfig.SandboxBaseUrl, client.Config.BaseUrl);
    }

    [Fact]
    public void TheScriptMasterMayNameTheProductionHostInTheSandbox()
    {
        using TradeSmart client = Build(Sandbox with { ScriptMasterBaseUrl = "https://" + ProductionHost });

        Assert.Equal(TradeSmartEnvironment.Sandbox, client.Environment);
        Assert.Equal("https://" + ProductionHost, client.Config.ScriptMasterBaseUrl);
    }

    public static TheoryData<string, string> ProductionHostForms() => new()
    {
        { "base_url", "https://" + ProductionHost + "/api" },
        { "base_url", "https://V2API.TRADESMARTONLINE.IN/api" },
        { "base_url", "https://" + ProductionHost + ":443/api" },
        { "base_url", "https://" + ProductionHost + "./api" },
        { "base_url", "https://user@" + ProductionHost + "/api" },
        { "ws_url", "wss://" + ProductionHost + "/other/" },
        { "ws_url", "wss://V2API.TradeSmartOnline.IN:8443/x" },
        { "authorize_url", "https://" + ProductionHost + "/login" },
        { "authorize_url", "https://" + ProductionHost + "./login" },
    };

    private static ClientConfig WithField(ClientConfig config, string field, string url) => field switch
    {
        "base_url" => config with { BaseUrl = url },
        "ws_url" => config with { WsUrl = url },
        _ => config with { AuthorizeUrl = url },
    };

    [Theory]
    [MemberData(nameof(ProductionHostForms))]
    public void TheSandboxRefusesTheProductionHostInTheThreeAddresses(string field, string url)
    {
        ClientConfig config = WithField(Sandbox, field, url);

        Assert.Equal(
            "environment 'sandbox' cannot use the production host in " + field,
            Message(() => Build(config).Dispose()));
    }

    [Fact]
    public void TheProductionHostInTheScriptMasterOrOnlyInThePathIsNotJudged()
    {
        using TradeSmart client = Build(Sandbox with { BaseUrl = "https://proxy.example/" + ProductionHost });

        Assert.Equal("https://proxy.example/" + ProductionHost, client.Config.BaseUrl);
    }

    public static TheoryData<string, string> LookAlikeFullStops() => new()
    {
        { "base_url", "https://proxy。example/api" },
        { "base_url", "https://proxy．example/api" },
        { "ws_url", "wss://proxy｡example/" },
        { "authorize_url", "https://proxy。example/login" },
        { "base_url", "https://proxy／example/api" },
    };

    [Theory]
    [MemberData(nameof(LookAlikeFullStops))]
    public void TheSandboxRefusesANonAsciiHostInTheThreeAddresses(string field, string url)
    {
        ClientConfig config = WithField(Sandbox, field, url);

        Assert.Equal(
            "environment 'sandbox' cannot use a non-ASCII host in " + field,
            Message(() => Build(config).Dispose()));
        Assert.Equal(
            "environment 'sandbox' cannot use a non-ASCII host in " + field,
            Message(() => new TradeSmartStream("CLIENT9", "token", new TradeSmartStreamOptions { Config = config }).Dispose()));
    }

    [Theory]
    [InlineData("base_url", "https://proKy.example/api")]
    [InlineData("ws_url", "wss://proKy.example/")]
    [InlineData("authorize_url", "https://proKy.example/login")]
    public void TheSandboxRefusesAKelvinSignHost(string field, string url)
    {
        Assert.Equal(
            "environment 'sandbox' cannot use a non-ASCII host in " + field,
            Message(() => Build(WithField(Sandbox, field, url)).Dispose()));
    }

    public static TheoryData<string, string> EncodedHosts()
    {
        var data = new TheoryData<string, string>();
        foreach (string field in new[] { "base_url", "ws_url", "authorize_url" })
        {
            string scheme = field == "ws_url" ? "wss" : "https";
            data.Add(field, scheme + "://v2api%2Etradesmartonline.in/x");
            data.Add(field, scheme + "://v2api.tradesmartonline.in\\@x.example/x");
            data.Add(field, scheme + "://proxy%2Dsandbox.example/x");
            data.Add(field, scheme + "://user%40@proxy.example/x");
            data.Add(field, scheme + "://proxy.example\\x/y");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EncodedHosts))]
    public void TheSandboxRefusesAnEncodedHostInTheThreeAddresses(string field, string url)
    {
        ClientConfig config = WithField(Sandbox, field, url);

        Assert.Equal(
            "environment 'sandbox' cannot use an encoded host in " + field,
            Message(() => Build(config).Dispose()));
        Assert.Equal(
            "environment 'sandbox' cannot use an encoded host in " + field,
            Message(() => new TradeSmartStream("CLIENT9", "token", new TradeSmartStreamOptions { Config = config }).Dispose()));
    }

    [Fact]
    public void TheEncodedHostTestComesBetweenTheNonAsciiAndProductionHostTests()
    {
        ClientConfig encodedAfterProduction = Sandbox with
        {
            BaseUrl = "https://" + ProductionHost + "/api",
            AuthorizeUrl = "https://proxy%2Eexample/login",
        };
        ClientConfig nonAsciiAfterEncoded = Sandbox with
        {
            BaseUrl = "https://proxy%2Eexample/api",
            AuthorizeUrl = "https://proxy。example/login",
        };

        Assert.Equal(
            "environment 'sandbox' cannot use an encoded host in authorize_url",
            Message(() => Build(encodedAfterProduction).Dispose()));
        Assert.Equal(
            "environment 'sandbox' cannot use a non-ASCII host in authorize_url",
            Message(() => Build(nonAsciiAfterEncoded).Dispose()));
    }

    [Fact]
    public void APercentOrBackslashOutsideTheAuthorityIsNotJudged()
    {
        using TradeSmart client = Build(Sandbox with { BaseUrl = "https://proxy.example/a%2Fb\\c?q=%41#%42" });
        using TradeSmart production = Build(new ClientConfig { BaseUrl = "https://proxy%2Eexample/api" });

        Assert.Equal("https://proxy.example/a%2Fb\\c?q=%41#%42", client.Config.BaseUrl);
        Assert.Equal(TradeSmartEnvironment.Production, production.Environment);
    }

    [Fact]
    public void ANonAsciiHostIsReportedBeforeAProductionHostInAnotherField()
    {
        ClientConfig config = Sandbox with
        {
            BaseUrl = "https://" + ProductionHost + "/api",
            AuthorizeUrl = "https://proxy。example/login",
        };

        Assert.Equal(
            "environment 'sandbox' cannot use a non-ASCII host in authorize_url",
            Message(() => Build(config).Dispose()));
    }

    [Fact]
    public void ANonAsciiHostIsFineInProductionAndOutsideTheHost()
    {
        using TradeSmart production = Build(new ClientConfig { BaseUrl = "https://proxy。example/api" });
        using TradeSmart outside = Build(Sandbox with { BaseUrl = "https://proxy.example/。path" });

        Assert.Equal(TradeSmartEnvironment.Production, production.Environment);
        Assert.Equal("https://proxy.example/。path", outside.Config.BaseUrl);
    }

    [Fact]
    public void AnAsciiAddressTheParserRefusesIsNotJudged()
    {
        using TradeSmart client = Build(Sandbox with { BaseUrl = "https://[::1/api" });

        Assert.Equal("https://[::1/api", client.Config.BaseUrl);
    }

    // ---- the config value ----------------------------------------------------------------------------

    [Theory]
    [InlineData("uat")]
    [InlineData("Sandbox")]
    [InlineData(" sandbox")]
    [InlineData("prod")]
    [InlineData("")]
    [InlineData("SANDBOX")]
    public void AnyOtherConfigTextIsRefused(string text)
    {
        var values = new Dictionary<string, object?> { ["environment"] = text };

        Assert.Equal(
            "environment must be 'production' or 'sandbox'",
            Message(() => ClientConfig.FromDictionary(values)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(1)]
    public void ANonTextConfigValueIsRefused(object value)
    {
        var values = new Dictionary<string, object?> { ["environment"] = value };

        Assert.Equal(
            "environment must be 'production' or 'sandbox'",
            Message(() => ClientConfig.FromDictionary(values)));
    }

    [Fact]
    public void TheExactWordsAreAcceptedAndNullMeansNotSet()
    {
        Assert.Equal(
            TradeSmartEnvironment.Sandbox,
            ClientConfig.FromDictionary(new Dictionary<string, object?> { ["environment"] = "sandbox" }).Environment);
        Assert.Equal(
            TradeSmartEnvironment.Production,
            ClientConfig.FromDictionary(new Dictionary<string, object?> { ["environment"] = "production" }).Environment);
        Assert.Null(ClientConfig.FromDictionary(new Dictionary<string, object?> { ["environment"] = null }).Environment);
        Assert.Equal(
            TradeSmartEnvironment.Sandbox,
            ClientConfig.FromDictionary(
                new Dictionary<string, object?> { ["environment"] = TradeSmartEnvironment.Sandbox }).Environment);
    }

    [Fact]
    public void AnUndefinedEnumValueIsRefused()
    {
        ClientConfig config = new() { Environment = (TradeSmartEnvironment)7 };

        Assert.Equal("environment must be 'production' or 'sandbox'", Message(() => config.Validate()));
        Assert.Equal("environment must be 'production' or 'sandbox'", Message(() => Build(config).Dispose()));
    }

    [Fact]
    public void TheEnvironmentSurvivesWithEqualityAndToString()
    {
        ClientConfig config = Sandbox;

        Assert.Equal(TradeSmartEnvironment.Sandbox, (config with { ReadTimeout = 20 }).Environment);
        Assert.Equal(config, config with { });
        Assert.NotEqual(config, config with { Environment = TradeSmartEnvironment.Production });
        Assert.Contains("Environment = sandbox", config.ToString(), StringComparison.Ordinal);
        Assert.Contains("Environment = null", ClientConfig.Default.ToString(), StringComparison.Ordinal);
    }

    // ---- the selector variable -----------------------------------------------------------------------

    [Fact]
    public void TheConstructorIgnoresTheVariableEvenABadOne()
    {
        TestEnvironment bad = Env(("TRADESMART_ENVIRONMENT", "uat"));
        using var client = new TradeSmart(
            "X", new TradeSmartOptions { Config = ClientConfig.Default }, null, bad, _clock, null);

        Assert.Equal(TradeSmartEnvironment.Production, client.Environment);
        Assert.Null(Environments.SelectedByVariable(Env(("TRADESMART_ENVIRONMENT", "  ")))); // blank is unset
        Assert.Equal(TradeSmartEnvironment.Sandbox, Environments.SelectedByVariable(Env(("TRADESMART_ENVIRONMENT", "\tSANDBOX\n"))));
    }

    [Fact]
    public void FromEnvTheVariableSelectsTheSandbox()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", " Sandbox "),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken));

        using TradeSmart client = FromEnv(env);

        Assert.Equal(TradeSmartEnvironment.Sandbox, client.Environment);
        Assert.Equal(ClientConfig.SandboxBaseUrl, client.Config.BaseUrl);
        Assert.Equal(SandboxId, client.ClientId);
    }

    [Theory]
    [InlineData("uat")]
    [InlineData("sandbox1")]
    [InlineData("prod")]
    [InlineData("ſandbox")]
    [InlineData("productioın")]
    [InlineData("sand​box")]
    public void ABadVariableIsRefusedNeverFallingBackToProduction(string value)
    {
        TestEnvironment env = Env(("TRADESMART_ENVIRONMENT", value), ("TRADESMART_CLIENT_ID", ProductionId), ("TRADESMART_ACCESS_TOKEN", ProductionToken));

        Assert.Equal("TRADESMART_ENVIRONMENT must be 'production' or 'sandbox'", Message(() => FromEnv(env).Dispose()));
        Assert.Equal(
            "TRADESMART_ENVIRONMENT must be 'production' or 'sandbox'",
            Message(() => FromEnv(env, Sandbox).Dispose()));
        Assert.Equal(
            "TRADESMART_ENVIRONMENT must be 'production' or 'sandbox'",
            Message(() => TradeSmartStream.FromEnv(null, env, _clock).Dispose()));
    }

    [Fact]
    public void AVariableNamingTheOtherEnvironmentThanTheConfigIsAConflict()
    {
        TestEnvironment env = Env(("TRADESMART_ENVIRONMENT", " Production "));

        Assert.Equal(
            "TRADESMART_ENVIRONMENT=production conflicts with the config's environment 'sandbox'; remove one",
            Message(() => FromEnv(env, Sandbox).Dispose()));
    }

    [Fact]
    public void AMatchingVariableIsFine()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken));

        using TradeSmart client = FromEnv(env, Sandbox);

        Assert.Equal(TradeSmartEnvironment.Sandbox, client.Environment);
    }

    [Fact]
    public void AReusedProductionConfigConflictsWithTheSandboxVariable()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", ProductionId), ("TRADESMART_ACCESS_TOKEN", ProductionToken));
        using TradeSmart first = FromEnv(env);
        TestEnvironment sandboxEnv = Env(("TRADESMART_ENVIRONMENT", "sandbox"));

        Assert.Equal(
            "TRADESMART_ENVIRONMENT=sandbox conflicts with the config's environment 'production'; remove one",
            Message(() => FromEnv(sandboxEnv, first.Config).Dispose()));
    }

    // ---- each environment reads only its own variables and files ------------------------------------------

    [Fact]
    public void SandboxIgnoresProductionVariables()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_CLIENT_ID", ProductionId),
            ("TRADESMART_ACCESS_TOKEN", ProductionToken),
            ("TRADESMART_APP_KEY", "production-app-key"),
            ("TRADESMART_SECRET_KEY", "production-secret-key"),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken),
            ("TRADESMART_SANDBOX_APP_KEY", "sandbox-app-key"),
            ("TRADESMART_SANDBOX_SECRET_KEY", "sandbox-secret-key"));
        string productionFile = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFile.Write(productionFile, Login(ProductionId, "saved-production-token"), env.Platform);

        using (TradeSmart client = FromEnv(env))
        {
            Assert.Equal(TradeSmartEnvironment.Sandbox, client.Environment);
            Assert.Equal(SandboxId, client.ClientId);
            Assert.Equal(SandboxToken, Bearer(client));
            Assert.Equal(("sandbox-app-key", "sandbox-secret-key"), client.HeldCredentials.RequireKeys());
            Assert.Equal(ClientConfig.SandboxBaseUrl, client.Config.BaseUrl);
        }

        // Without the sandbox values the error names the sandbox variables and command, never the production ones.
        TestEnvironment bare = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_CLIENT_ID", ProductionId),
            ("TRADESMART_ACCESS_TOKEN", ProductionToken),
            ("TRADESMART_APP_KEY", "production-app-key"),
            ("TRADESMART_SECRET_KEY", "production-secret-key"));
        TokenFile.Write(bare.Get("TRADESMART_TOKEN_FILE")!, Login(ProductionId, "saved-production-token"), bare.Platform);

        string message = Message(() => FromEnv(bare).Dispose());

        Assert.Contains("TRADESMART_SANDBOX_CLIENT_ID", message, StringComparison.Ordinal);
        Assert.Contains(Environments.LoginCommand(TradeSmartEnvironment.Sandbox), message, StringComparison.Ordinal);
        Assert.DoesNotContain("TRADESMART_CLIENT_ID", message, StringComparison.Ordinal);
        Assert.DoesNotContain("TRADESMART_ACCESS_TOKEN", message, StringComparison.Ordinal);
        Assert.DoesNotContain("TRADESMART_TOKEN_FILE", message, StringComparison.Ordinal);
        Assert.DoesNotContain("token.json", message.Replace("sandbox-token.json", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain(ProductionId, message, StringComparison.Ordinal);
        Assert.DoesNotContain(ProductionToken, message, StringComparison.Ordinal);
        Assert.DoesNotContain("production-app-key", message, StringComparison.Ordinal);
        Assert.DoesNotContain("production-secret-key", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionIgnoresTheSandboxVariablesAndFile()
    {
        TestEnvironment env = Env(
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken),
            ("TRADESMART_SANDBOX_TOKEN_FILE", Path.Combine(Path.GetTempPath(), "ignored-sandbox-file.json")));

        string message = Message(() => FromEnv(env).Dispose());

        Assert.Contains("TRADESMART_CLIENT_ID", message, StringComparison.Ordinal);
        Assert.DoesNotContain("SANDBOX", message, StringComparison.Ordinal);
        Assert.DoesNotContain("--sandbox", message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSandboxUsesItsOwnSavedLogin()
    {
        TestEnvironment env = Env(("TRADESMART_ENVIRONMENT", "sandbox"));
        string file = TokenFile.ResolvePath(env, TradeSmartEnvironment.Sandbox);
        TokenFile.Write(file, Login(SandboxId, "saved-sandbox-token"), env.Platform, environment: TradeSmartEnvironment.Sandbox);

        using TradeSmart client = FromEnv(env);

        Assert.Equal(SandboxId, client.ClientId);
        Assert.Equal("saved-sandbox-token", Bearer(client));
        Assert.Equal(TradeSmartEnvironment.Sandbox, client.Environment);
    }

    [Fact]
    public void ASandboxTokenNeedsTheSandboxClientId()
    {
        TestEnvironment env = Env(("TRADESMART_ENVIRONMENT", "sandbox"), ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken));

        string message = Message(() => FromEnv(env).Dispose());

        Assert.Contains("TRADESMART_SANDBOX_ACCESS_TOKEN", message, StringComparison.Ordinal);
        Assert.Contains("TRADESMART_SANDBOX_CLIENT_ID", message, StringComparison.Ordinal);
    }

    [Fact]
    public void CopiedProductionFileRefusedInSandbox()
    {
        TestEnvironment env = Env(("TRADESMART_ENVIRONMENT", "sandbox"));
        // A production login copied to the sandbox's default file, inside the test environment's folder.
        string copied = TokenFile.ResolvePath(env, TradeSmartEnvironment.Sandbox);
        Assert.StartsWith(env.Root, copied, StringComparison.Ordinal);
        TokenFile.Write(copied, Login(ProductionId, "saved-production-token"), env.Platform);

        string message = Message(() => FromEnv(env).Dispose());

        Assert.Contains(
            "the saved login at " + copied + " is for production; log in with: "
                + Environments.LoginCommand(TradeSmartEnvironment.Sandbox),
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("saved-production-token", message, StringComparison.Ordinal);
        // The refusal already names the login command: no second login hint; the variable chose the sandbox: its note.
        Assert.Equal(1, Count(message, Environments.LoginCommand(TradeSmartEnvironment.Sandbox)));
        Assert.EndsWith(" " + Environments.VariableNote, message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASandboxFileIsRefusedInProduction()
    {
        TestEnvironment env = Env();
        string file = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFile.Write(file, Login(SandboxId, "saved-sandbox-token"), env.Platform, environment: TradeSmartEnvironment.Sandbox);

        Assert.Contains(
            "the saved login at " + file + " is for the sandbox; log in with: "
                + Environments.LoginCommand(TradeSmartEnvironment.Production),
            Message(() => FromEnv(env).Dispose()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ASandboxAppKeyWithoutATokenBuildsAClientWhoseFirstCallNamesTheSandboxLogin()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_APP_KEY", "sandbox-app-key"));
        using TradeSmart client = FromEnv(env);

        AuthenticationException thrown = Assert.Throws<AuthenticationException>(() => client.HeldCredentials.Bearer("Test"));

        Assert.Contains(Environments.LoginCommand(TradeSmartEnvironment.Sandbox), thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("TRADESMART_ACCESS_TOKEN", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("TRADESMART_CLIENT_ID", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClientWithoutATokenNamesHowToBuildOneForItsEnvironment()
    {
        using var sandbox = new TradeSmart(
            "X", new TradeSmartOptions { Config = Sandbox }, null, Env(), _clock, null);
        using var production = new TradeSmart(
            "X", new TradeSmartOptions { Config = ClientConfig.Default }, null, Env(), _clock, null);

        string inSandbox = Assert.Throws<AuthenticationException>(() => sandbox.HeldCredentials.Bearer("Test")).Message;
        string inProduction = Assert.Throws<AuthenticationException>(() => production.HeldCredentials.Bearer("Test")).Message;

        Assert.EndsWith(
            " and build the client with FromEnv() and ClientConfig.Environment = TradeSmartEnvironment.Sandbox (or "
                + "TRADESMART_ENVIRONMENT=sandbox)",
            inSandbox,
            StringComparison.Ordinal);
        Assert.EndsWith(" and build the client with FromEnv()", inProduction, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDelayedErrorEndsWithTheNoteAndNamesTheLoginCommandOnce()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_APP_KEY", "sandbox-app-key"));
        using TradeSmart client = FromEnv(env);

        string message = Assert.Throws<AuthenticationException>(() => client.HeldCredentials.Bearer("Test")).Message;

        Assert.StartsWith("No access token set: ", message, StringComparison.Ordinal);
        Assert.EndsWith(" or call GenerateSession() " + Environments.VariableNote, message, StringComparison.Ordinal);
        Assert.Equal(1, Count(message, Environments.LoginCommand(TradeSmartEnvironment.Sandbox)));

        // Chosen by the config, not the variable: no note.
        TestEnvironment configured = Env(
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId), ("TRADESMART_SANDBOX_APP_KEY", "sandbox-app-key"));
        using TradeSmart byConfig = FromEnv(configured, Sandbox);
        string plain = Assert.Throws<AuthenticationException>(() => byConfig.HeldCredentials.Bearer("Test")).Message;
        Assert.EndsWith(" or call GenerateSession()", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInvalidSandboxTokenFileVariableIsNamedThroughFromEnv()
    {
        TestEnvironment env = Env(("TRADESMART_ENVIRONMENT", "sandbox"), ("TRADESMART_SANDBOX_TOKEN_FILE", "bad\0name"));

        string message = Message(() => FromEnv(env).Dispose());

        Assert.StartsWith(
            "TRADESMART_SANDBOX_TOKEN_FILE is not a valid path; set it to the token file's path without quotes",
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("TRADESMART_TOKEN_FILE", message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDefaultSandboxFileSitsBesideTheProductionOneAndIgnoresItsVariable()
    {
        TestEnvironment env = Env();

        string sandbox = TokenFile.ResolvePath(env, TradeSmartEnvironment.Sandbox);

        Assert.Equal(Path.Combine(DefaultFolder(env), "sandbox-token.json"), sandbox);
        Assert.NotEqual(env.Get("TRADESMART_TOKEN_FILE"), sandbox);
        Assert.Equal("sandbox-credentials.json", Path.GetFileName(KeyFile.PathFor(sandbox, TradeSmartEnvironment.Sandbox)));
        Assert.Equal("credentials.json", Path.GetFileName(KeyFile.PathFor(env.Get("TRADESMART_TOKEN_FILE")!, TradeSmartEnvironment.Production)));
    }

    [Fact]
    public void ASandboxTokenFileVariableNamesItsOwnFileAndItsErrorNamesItsOwnVariable()
    {
        TestEnvironment env = Env(("TRADESMART_SANDBOX_TOKEN_FILE", "mine.json"));

        Assert.Equal(Path.Combine(env.CurrentDirectory, "mine.json"), TokenFile.ResolvePath(env, TradeSmartEnvironment.Sandbox));

        TestEnvironment bad = Env(("TRADESMART_SANDBOX_TOKEN_FILE", "bad\0name"));
        Assert.Equal(
            "TRADESMART_SANDBOX_TOKEN_FILE is not a valid path; set it to the token file's path without quotes",
            Message(() => TokenFile.ResolvePath(bad, TradeSmartEnvironment.Sandbox)));
    }

    [Fact]
    public void TheVariablesLoginCommandsAndWordsOfEachEnvironment()
    {
        Environments.EnvironmentVariables production = Environments.VariablesFor(TradeSmartEnvironment.Production);
        Environments.EnvironmentVariables sandbox = Environments.VariablesFor(TradeSmartEnvironment.Sandbox);

        Assert.Equal(
            ["TRADESMART_CLIENT_ID", "TRADESMART_ACCESS_TOKEN", "TRADESMART_APP_KEY", "TRADESMART_SECRET_KEY", "TRADESMART_TOKEN_FILE"],
            [production.ClientId, production.AccessToken, production.AppKey, production.SecretKey, production.TokenFile]);
        Assert.Equal(
            [
                "TRADESMART_SANDBOX_CLIENT_ID", "TRADESMART_SANDBOX_ACCESS_TOKEN", "TRADESMART_SANDBOX_APP_KEY",
                "TRADESMART_SANDBOX_SECRET_KEY", "TRADESMART_SANDBOX_TOKEN_FILE",
            ],
            [sandbox.ClientId, sandbox.AccessToken, sandbox.AppKey, sandbox.SecretKey, sandbox.TokenFile]);
        Assert.Equal("dnx TradeSmart.Tool login", Environments.LoginCommand(TradeSmartEnvironment.Production));
        Assert.Equal("dnx TradeSmart.Tool login --sandbox", Environments.LoginCommand(TradeSmartEnvironment.Sandbox));
        Assert.Equal(Cli.Prog + " login", Environments.LoginCommand(TradeSmartEnvironment.Production));
        Assert.Equal("the sandbox", Environments.Describe(TradeSmartEnvironment.Sandbox));
        Assert.Equal("production", Environments.Describe(TradeSmartEnvironment.Production));
        Assert.Contains("`python -m tradesmart login --sandbox`", Environments.LoginHint(TradeSmartEnvironment.Sandbox), StringComparison.Ordinal);
        Assert.Contains("`npx tradesmart login --sandbox`", Environments.LoginHint(TradeSmartEnvironment.Sandbox), StringComparison.Ordinal);
        Assert.DoesNotContain("--sandbox", Environments.LoginHint(TradeSmartEnvironment.Production), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRefusalTexts()
    {
        Assert.Equal(
            "/x/t.json holds a production login; use another --token-file, or remove it with: dnx TradeSmart.Tool logout"
                + " --token-file '/x/t.json'",
            Environments.SaveRefusal("/x/t.json", TradeSmartEnvironment.Production, "'/x/t.json'", variableSet: false));
        Assert.Equal(
            "/x/t.json holds a sandbox login; use another --token-file, or remove it with: dnx TradeSmart.Tool logout"
                + " --sandbox --token-file '/x/t.json' (unset TRADESMART_ENVIRONMENT first)",
            Environments.SaveRefusal("/x/t.json", TradeSmartEnvironment.Sandbox, "'/x/t.json'", variableSet: true));
        Assert.Equal(
            "/x/t.json holds a sandbox login; not removed; remove it with: dnx TradeSmart.Tool logout --sandbox"
                + " --token-file '/x/t.json'",
            Environments.LogoutRefusal("/x/t.json", TradeSmartEnvironment.Sandbox, "'/x/t.json'", variableSet: false));
        Assert.Equal(
            "/x/t.json holds a production login; not removed; remove it with: dnx TradeSmart.Tool logout"
                + " --token-file '/x/t.json' (unset TRADESMART_ENVIRONMENT first)",
            Environments.LogoutRefusal("/x/t.json", TradeSmartEnvironment.Production, "'/x/t.json'", variableSet: true));
    }

    [Fact]
    public void AnInvalidEnvironmentFieldMakesTheSavedLoginUnusable()
    {
        TestEnvironment env = Env();
        string file = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteFields(file, new Dictionary<string, string?>
        {
            ["client_id"] = ProductionId,
            ["access_token"] = "t",
            ["issued_at"] = "2026-11-26T15:30:00+05:30",
            ["expires_at"] = "2026-11-27T06:00:00+05:30",
            ["environment"] = "uat",
        });

        Assert.Equal(
            "the saved login at " + file + " has an invalid 'environment'",
            Message(() => TokenFile.Read(file, _clock, env.Platform)));
        Assert.Null(TokenFile.RefuseSave(file, TradeSmartEnvironment.Sandbox, env.Platform, "x", variableSet: true));
        Assert.Null(TokenFile.RefuseLogout(file, TradeSmartEnvironment.Sandbox, env.Platform, "x", variableSet: true));
        Assert.Null(TokenFile.FileEnvironment(file, env.Platform));
    }

    [Fact]
    public void TheSandboxTokenFileCarriesTheEnvironmentLastAndProductionNone()
    {
        TestEnvironment env = Env();
        string sandbox = Path.Combine(env.Root, "a", "sandbox.json");
        string production = Path.Combine(env.Root, "a", "production.json");

        TokenFile.Write(sandbox, Login(SandboxId, "t"), env.Platform, environment: TradeSmartEnvironment.Sandbox);
        TokenFile.Write(production, Login(ProductionId, "t"), env.Platform);

        string text = File.ReadAllText(sandbox);
        Assert.EndsWith(", \"environment\": \"sandbox\"}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("environment", File.ReadAllText(production), StringComparison.Ordinal);
        Assert.Equal(TradeSmartEnvironment.Sandbox, TokenFile.FileEnvironment(sandbox, env.Platform));
        Assert.Equal(TradeSmartEnvironment.Production, TokenFile.FileEnvironment(production, env.Platform));
    }

    // ---- idempotence and reuse ----------------------------------------------------------------------

    [Fact]
    public void AResolvedConfigResolvesToItself()
    {
        ClientConfig once = Environments.Resolve(Sandbox, null);
        ClientConfig production = Environments.Resolve(ClientConfig.Default, null);

        Assert.Same(once, Environments.Resolve(once, null));
        Assert.Same(production, Environments.Resolve(production, null));
        Assert.Equal(TradeSmartEnvironment.Production, production.Environment);
    }

    [Fact]
    public void ResolvedConfigReusedStaysSandbox()
    {
        using TradeSmart first = Build(Sandbox);

        using TradeSmart second = Build(first.Config with { ReadTimeout = 20 });
        using TradeSmartStream stream = new("CLIENT9", "token", new TradeSmartStreamOptions { Config = second.Config });

        Assert.Equal(TradeSmartEnvironment.Sandbox, second.Environment);
        Assert.Equal(ClientConfig.SandboxBaseUrl, second.Config.BaseUrl);
        Assert.Equal(ClientConfig.SandboxWsUrl, second.Config.WsUrl);
        Assert.Equal(ClientConfig.SandboxAuthorizeUrl, second.Config.AuthorizeUrl);
        Assert.Equal(ClientConfig.SandboxScriptMasterBaseUrl, second.Config.ScriptMasterBaseUrl);
        Assert.Equal(20, second.Config.ReadTimeout);
        Assert.Equal(TradeSmartEnvironment.Sandbox, stream.Environment);

        TestEnvironment env = Env(
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken));
        using TradeSmart viaEnv = FromEnv(env, first.Config with { ReadTimeout = 20 });
        Assert.Equal(TradeSmartEnvironment.Sandbox, viaEnv.Environment);
        Assert.Equal(SandboxId, viaEnv.ClientId);
        Assert.Equal(ClientConfig.SandboxBaseUrl, viaEnv.Config.BaseUrl);
    }

    // ---- clients and streams show the environment ----------------------------------------------------

    [Fact]
    public void ClientsShowTheirEnvironmentInToString()
    {
        using TradeSmart sandbox = Build(Sandbox);
        using TradeSmart production = Build(ClientConfig.Default);

        Assert.Equal("TradeSmart(client_id=X, environment=sandbox)", sandbox.ToString());
        Assert.Equal("TradeSmart(client_id=X, environment=production)", production.ToString());
    }

    [Fact]
    public void StreamsKnowTheirEnvironmentAddressAndToString()
    {
        using var sandbox = new TradeSmartStream("CLIENT9", "token", new TradeSmartStreamOptions { Config = Sandbox });
        using var production = new TradeSmartStream("CLIENT9", "token");

        Assert.Equal(TradeSmartEnvironment.Sandbox, sandbox.Environment);
        Assert.Equal(ClientConfig.SandboxWsUrl, sandbox.Config.WsUrl);
        Assert.Equal("TradeSmartStream(client_id=CLIENT9, environment=sandbox, state=DISCONNECTED)", sandbox.ToString());
        Assert.Equal(TradeSmartEnvironment.Production, production.Environment);
        Assert.Equal("TradeSmartStream(client_id=CLIENT9, environment=production, state=DISCONNECTED)", production.ToString());
    }

    [Fact]
    public void StreamFromSandboxClientUsesSandboxWs()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken),
            ("TRADESMART_CLIENT_ID", ProductionId),
            ("TRADESMART_ACCESS_TOKEN", ProductionToken));
        using TradeSmart client = FromEnv(env);

        using var stream = TradeSmartStream.FromClient(client);

        Assert.Equal(TradeSmartEnvironment.Sandbox, stream.Environment);
        Assert.Equal(ClientConfig.SandboxWsUrl, stream.Config.WsUrl);
        Assert.Equal(SandboxId, stream.Credentials.ClientId);
        Assert.Equal(SandboxToken, stream.Credentials.Token.Reveal());
        Assert.Equal(
            "TradeSmartStream(client_id=" + SandboxId + ", environment=sandbox, state=DISCONNECTED)", stream.ToString());
    }

    [Fact]
    public void AStreamFromAClientWithAPassedConfigResolvesItOrRefusesTheOtherEnvironment()
    {
        using TradeSmart sandboxClient = Build(Sandbox);
        sandboxClient.SetAccessToken("token");
        using TradeSmart productionClient = Build(ClientConfig.Default);
        productionClient.SetAccessToken("token");

        using var taken = TradeSmartStream.FromClient(
            sandboxClient, new TradeSmartStreamOptions { Config = new ClientConfig { ReadTimeout = 20 } });
        Assert.Equal(TradeSmartEnvironment.Sandbox, taken.Environment);
        Assert.Equal(ClientConfig.SandboxWsUrl, taken.Config.WsUrl);
        Assert.Equal(20, taken.Config.ReadTimeout);

        Assert.Equal(
            "the config's environment 'production' differs from the client's 'sandbox'; leave Environment unset in the stream's"
                + " config (or pass no config) and the stream takes the client's",
            Message(() => TradeSmartStream.FromClient(
                sandboxClient,
                new TradeSmartStreamOptions { Config = new ClientConfig { Environment = TradeSmartEnvironment.Production } })
                .Dispose()));
        Assert.Equal(
            "the config's environment 'sandbox' differs from the client's 'production'; leave Environment unset in the stream's"
                + " config (or pass no config) and the stream takes the client's",
            Message(() => TradeSmartStream.FromClient(productionClient, new TradeSmartStreamOptions { Config = Sandbox }).Dispose()));
    }

    [Fact]
    public void AStreamFromAClientRefusesAnInvalidEnvironmentValueBeforeComparingIt()
    {
        using TradeSmart sandboxClient = Build(Sandbox);
        sandboxClient.SetAccessToken("token");

        Assert.Equal(
            "environment must be 'production' or 'sandbox'",
            Message(() => TradeSmartStream.FromClient(
                sandboxClient,
                new TradeSmartStreamOptions { Config = new ClientConfig { Environment = (TradeSmartEnvironment)7 } })
                .Dispose()));
    }

    [Fact]
    public void AStreamFromEnvFollowsTheClientRules()
    {
        TestEnvironment env = Env(
            ("TRADESMART_ENVIRONMENT", "sandbox"),
            ("TRADESMART_SANDBOX_CLIENT_ID", SandboxId),
            ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken));

        using var stream = TradeSmartStream.FromEnv(null, env, _clock);

        Assert.Equal(TradeSmartEnvironment.Sandbox, stream.Environment);
        Assert.Equal(ClientConfig.SandboxWsUrl, stream.Config.WsUrl);
        Assert.Equal(SandboxId, stream.Credentials.ClientId);
        Assert.Equal(SandboxToken, stream.Credentials.Token.Reveal());
        string message = Message(() => TradeSmartStream.FromEnv(null, Env(("TRADESMART_ENVIRONMENT", "sandbox")), _clock).Dispose());
        Assert.Contains("TRADESMART_SANDBOX_CLIENT_ID", message, StringComparison.Ordinal);
        Assert.Contains(Environments.LoginCommand(TradeSmartEnvironment.Sandbox), message, StringComparison.Ordinal);
    }

    [Fact]
    public void AStreamRefusesTheProductionHostInTheSandbox()
    {
        ClientConfig config = Sandbox with { WsUrl = "wss://" + ProductionHost + "/other/" };

        Assert.Equal(
            "environment 'sandbox' cannot use the production host in ws_url",
            Message(() => new TradeSmartStream("CLIENT9", "token", new TradeSmartStreamOptions { Config = config }).Dispose()));
    }

    // ---- the INFO line ---------------------------------------------------------------------------------

    private static IReadOnlyList<LogLine> SandboxLines(InMemoryLoggerProvider logs) =>
        [.. logs.Lines.Where(l => l.Message.StartsWith("sandbox environment", StringComparison.Ordinal))];

    [Fact]
    public void ASandboxClientStreamAndFromEnvLogOneInfoLineEach()
    {
        var logs = new InMemoryLoggerProvider();
        ClientConfig config = Sandbox with { LoggerFactory = logs.CreateFactory() };
        using TradeSmart client = Build(config);
        LogLine line = Assert.Single(SandboxLines(logs));
        Assert.Equal("tradesmart", line.Category);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, line.Level);
        Assert.Equal("sandbox environment: REST host " + SandboxHost, line.Message);

        using var stream = new TradeSmartStream("CLIENT9", "token", new TradeSmartStreamOptions { Config = config });
        Assert.Equal(2, SandboxLines(logs).Count);

        TestEnvironment env = Env(("TRADESMART_SANDBOX_CLIENT_ID", SandboxId), ("TRADESMART_SANDBOX_ACCESS_TOKEN", SandboxToken));
        using TradeSmart viaEnv = FromEnv(env, config);
        Assert.Equal(3, SandboxLines(logs).Count);
    }

    [Fact]
    public void AProductionClientLogsNoEnvironmentLine()
    {
        var logs = new InMemoryLoggerProvider();
        using TradeSmart client = Build(new ClientConfig { LoggerFactory = logs.CreateFactory() });

        Assert.Empty(SandboxLines(logs));
    }

    [Fact]
    public void TheLoggedHostIsLowerCaseWithoutPortOrUser()
    {
        var logs = new InMemoryLoggerProvider();
        using TradeSmart client = Build(Sandbox with
        {
            BaseUrl = "https://User:pw@Proxy.Example:8443/api",
            LoggerFactory = logs.CreateFactory(),
        });

        Assert.Equal("sandbox environment: REST host proxy.example", Assert.Single(SandboxLines(logs)).Message);
    }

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

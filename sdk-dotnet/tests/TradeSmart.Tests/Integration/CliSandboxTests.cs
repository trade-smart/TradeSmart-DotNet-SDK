using System.Net;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Cli;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The login command's sandbox switch (contract §6.6, §6.8): <c>--sandbox</c> and <c>TRADESMART_ENVIRONMENT</c> on
/// <c>login</c>, <c>token-path</c> and <c>logout</c>, in an isolated environment with a loopback API server. Every value
/// is synthetic.
/// </summary>
public sealed class CliSandboxTests
{
    private const string SandboxId = "SANDID1";
    private const string ProductionId = "PRODID1";
    private const string AppKey = "synthetic-sandbox-app-key";
    private const string SecretKey = "synthetic-sandbox-secret-key";
    private const string Token = "synthetic-sandbox-token-0123456789";
    private const string Code = "synthetic-sandbox-code-42";
    private const string Prog = "dnx TradeSmart.Tool";
    private const string FirstLine = "SANDBOX: logging in to the TradeSmart sandbox (UAT), not your live account.";


    private static readonly string Session =
        "{\"stat\":\"Ok\",\"access_token\":\"" + Token + "\",\"uid\":\"" + SandboxId + "\",\"actid\":\"" + SandboxId
        + "\",\"uname\":\"Synthetic User\"}";

    private static Dictionary<string, string?> SandboxVariables => new()
    {
        ["TRADESMART_SANDBOX_CLIENT_ID"] = SandboxId,
        ["TRADESMART_SANDBOX_APP_KEY"] = AppKey,
        ["TRADESMART_SANDBOX_SECRET_KEY"] = SecretKey,
    };

    private static LoopbackHttpServer Api(string body) =>
        new(_ => ServerAction.Respond, responder: _ => RawHttp.Response(200, "OK", body, "application/json"));

    /// <summary>The removal command a refusal names for a login of <paramref name="held"/> at <paramref name="file"/>.</summary>
    private static string Remove(TradeSmartEnvironment held, string file, ScriptedCliIo io) =>
        Environments.LogoutCommand(held) + " --token-file " + Login.PathArg(file, io.Platform);

    private static void Save(string path, string clientId, TradeSmartEnvironment environment, ScriptedCliIo io)
    {
        DateTimeOffset issued = ScriptedCliIo.Start;
        TokenFile.Write(
            path,
            new StoredLogin(clientId, new Secret("saved-token"), issued, Expiry.Next(issued)),
            io.Platform,
            environment: environment);
    }

    // ---- login ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SandboxLoginSavesToTheSandboxFilesAndSaysSo()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(SandboxVariables, api) { RedirectCode = Code };

        int exit = io.Run("login", "--sandbox");
        await api.StopAsync();

        Assert.Equal(0, exit);
        Assert.Equal(
            [
                FirstLine,
                "Your browser shows the TradeSmart login page; log in there.",
                "Waiting up to 120 s for the redirect to http://127.0.0.1:8080/callback ...",
                "Logged in to the SANDBOX as Synthetic User (" + SandboxId + ").",
                "The token is valid until 2026-11-11 06:00 IST (TradeSmart tokens expire daily at 06:00 IST).",
                "Saved to " + io.SandboxTokenFile + "; TradeSmart.FromEnv() uses it when the config sets environment sandbox or"
                    + " TRADESMART_ENVIRONMENT=sandbox.",
                "Remove the saved login with `" + Prog + " logout --sandbox`.",
            ],
            io.OutLines);
        Assert.Empty(io.ErrorText);
        Uri opened = Assert.Single(io.BrowserUrls);
        Assert.Equal(ClientConfig.SandboxAuthorizeUrl + "?client_id=" + AppKey, opened.AbsoluteUri);

        var saved = (OrderedMap)JsonReader.Parse(File.ReadAllBytes(io.SandboxTokenFile))!;
        Assert.Equal(SandboxId, saved["client_id"]);
        Assert.Equal("sandbox", saved["environment"]);
        Assert.Equal("environment", saved.Keys.Last());
        Assert.Equal(
            SandboxId,
            TokenFile.Read(io.SandboxTokenFile, io.Clock, io.Platform, TradeSmartEnvironment.Sandbox)!.ClientId);
        Assert.False(File.Exists(io.TokenFile), "the production login is untouched");
        Assert.False(File.Exists(io.KeysFile));
        Assert.False(File.Exists(io.SandboxKeysFile), "keys from the environment are never saved");
    }

    [Fact]
    public async Task TheVariableSelectsTheSandboxToo()
    {
        await using LoopbackHttpServer api = Api(Session);
        var variables = SandboxVariables;
        variables["TRADESMART_ENVIRONMENT"] = " Sandbox ";
        using var io = new ScriptedCliIo(variables, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.Equal(FirstLine, io.OutLines[0]);
        Assert.True(File.Exists(io.SandboxTokenFile));
        Assert.False(File.Exists(io.TokenFile));
    }

    [Fact]
    public async Task ProductionLoginIsUnchangedAndWritesNoEnvironmentField()
    {
        await using LoopbackHttpServer api = Api(Session.Replace(SandboxId, ProductionId, StringComparison.Ordinal));
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?>
            {
                ["TRADESMART_CLIENT_ID"] = ProductionId,
                ["TRADESMART_APP_KEY"] = AppKey,
                ["TRADESMART_SECRET_KEY"] = SecretKey,
            },
            api)
        { RedirectCode = Code };

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.DoesNotContain(FirstLine, io.OutLines);
        Assert.Contains("Logged in as Synthetic User (" + ProductionId + ").", io.OutLines);
        Assert.Contains("Saved to " + io.TokenFile + "; TradeSmart.FromEnv() uses it.", io.OutLines);
        Assert.Contains("Remove the saved login with `" + Prog + " logout`.", io.OutLines);
        Assert.DoesNotContain("environment", File.ReadAllText(io.TokenFile), StringComparison.Ordinal);
        Assert.Equal(ClientConfig.Default.AuthorizeUrl + "?client_id=" + AppKey, Assert.Single(io.BrowserUrls).AbsoluteUri);
    }

    [Fact]
    public void SandboxIgnoresProductionVariables()
    {
        using var io = new ScriptedCliIo(new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = ProductionId,
            ["TRADESMART_APP_KEY"] = AppKey,
            ["TRADESMART_SECRET_KEY"] = SecretKey,
        });
        io.Answer((string?)null);

        Assert.Equal(2, io.Run("login", "--sandbox"));

        Assert.Equal(
            [
                "TRADESMART_CLIENT_ID is ignored in the sandbox; set TRADESMART_SANDBOX_CLIENT_ID",
                "No client id given: pass --client-id or set TRADESMART_SANDBOX_CLIENT_ID.",
            ],
            io.ErrorLines);
        Assert.Equal([("Sandbox client id: ", true)], io.Prompts);
        Assert.Equal(0, io.ClientsCreated);
    }

    [Theory]
    [InlineData(0, "No client id given: pass --client-id or set TRADESMART_SANDBOX_CLIENT_ID.")]
    [InlineData(1, "No app key given: pass --app-key or set TRADESMART_SANDBOX_APP_KEY.")]
    [InlineData(2, "No secret key given: set TRADESMART_SANDBOX_SECRET_KEY.")]
    public void TheSandboxUsageErrorsNameTheSandboxVariables(int answered, string message)
    {
        using var io = new ScriptedCliIo();
        io.Answer([.. new[] { SandboxId, AppKey, SecretKey }.Take(answered), null]);

        Assert.Equal(2, io.Run("login", "--sandbox"));

        Assert.Equal([message], io.ErrorLines);
    }

    [Fact]
    public void AFirstSandboxLoginPointsToSupportInsteadOfOpeningAnAccount()
    {
        using var io = new ScriptedCliIo();
        io.Answer((string?)null);

        Assert.Equal(2, io.Run("login", "--sandbox"));

        Assert.Equal(
            [FirstLine, "No sandbox access yet? Email support@tradesmartonline.in or call 022 6120 8000."],
            io.OutLines);
        Assert.Equal([("Sandbox client id: ", true)], io.Prompts);
    }

    [Fact]
    public async Task TypedKeysAreSavedInTheSandboxKeysFile()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_SANDBOX_CLIENT_ID"] = SandboxId }, api)
        { RedirectCode = Code };
        io.Answer(AppKey, SecretKey);

        Assert.Equal(0, io.Run("login", "--sandbox"));
        await api.StopAsync();

        Assert.Equal([SandboxId], KeyFile.ClientIds(io.SandboxKeysFile, io.Platform));
        Assert.False(File.Exists(io.KeysFile));
        Assert.Equal(
            [
                "Saved the App Key and Secret key for " + SandboxId + " to " + io.SandboxKeysFile
                    + " (readable only by you, not encrypted); the next login uses them.",
                "Forget them with `" + Prog + " logout --sandbox --forget-keys --client-id " + SandboxId + "`.",
            ],
            io.OutLines[^2..]);
    }

    [Fact]
    public async Task ANonDefaultSandboxTokenFilePrintsTheSandboxVariableHint()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(SandboxVariables, api) { RedirectCode = Code };
        string expected = Path.Join(io.Env.CurrentDirectory, "sub", "tok.json");

        Assert.Equal(0, io.Run("login", "--sandbox", "--token-file", Path.Join("sub", "tok.json")));
        await api.StopAsync();

        string[] lines = io.OutLines;
        int saved = Array.IndexOf(lines, "Saved to " + expected
            + ". For TradeSmart.FromEnv() to use this file when the config sets environment sandbox or TRADESMART_ENVIRONMENT=sandbox,"
            + " set TRADESMART_SANDBOX_TOKEN_FILE in the environment of your scripts:");
        Assert.True(saved > 0, string.Join("\n", lines));
        string[] hints = [.. Login.EnvHints(expected, io.Platform, "TRADESMART_SANDBOX_TOKEN_FILE").Select(hint => "  " + hint)];
        Assert.Equal(hints, lines[(saved + 1)..(saved + 1 + hints.Length)]);
        Assert.Equal(
            "Remove the saved login with `" + Prog + " logout --sandbox --token-file " + Login.CommandArg(expected, io.Platform)
                + "`" + (Login.PowerShellOnly(expected, io.Platform) ? " (PowerShell)" : string.Empty) + ".",
            lines[saved + 1 + hints.Length]);
        Assert.True(File.Exists(Path.Join(io.Env.CurrentDirectory, "sub", "tok.json")));
        Assert.Equal(TradeSmartEnvironment.Sandbox, TokenFile.FileEnvironment(expected, io.Platform));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginSandboxRefusesProductionFile(bool tokenFileOption)
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(SandboxVariables, api) { RedirectCode = Code };
        // Case 1: a production login copied to the sandbox's default file; case 2: named with --token-file.
        string file = tokenFileOption ? Path.Join(io.Env.Root, "copied.json") : io.SandboxTokenFile;
        Save(file, ProductionId, TradeSmartEnvironment.Production, io);
        byte[] before = File.ReadAllBytes(file);

        int exit = tokenFileOption
            ? io.Run("login", "--sandbox", "--token-file", file)
            : io.Run("login", "--sandbox");
        await api.StopAsync();

        Assert.Equal(2, exit);
        Assert.Equal(
            [file + " holds a production login; use another --token-file, or remove it with: "
                + Remove(TradeSmartEnvironment.Production, file, io)],
            io.ErrorLines);
        Assert.Equal([FirstLine], io.OutLines);
        Assert.Empty(io.Prompts);
        Assert.Empty(api.Requests);
        Assert.Equal(0, io.ClientsCreated);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task ProductionLoginRefusesASandboxFileBeforeAnyPromptOrRequest()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_CLIENT_ID"] = ProductionId }, api);
        string file = Path.Join(io.Env.Root, "sb.json");
        Save(file, SandboxId, TradeSmartEnvironment.Sandbox, io);

        Assert.Equal(2, io.Run("login", "--token-file", file));
        await api.StopAsync();

        Assert.Equal(
            [file + " holds a sandbox login; use another --token-file, or remove it with: "
                + Remove(TradeSmartEnvironment.Sandbox, file, io)],
            io.ErrorLines);
        Assert.Empty(io.Prompts);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public void ABadVariableIsAUsageErrorWithOnlyTheMessage()
    {
        foreach (string command in (string[])["login", "token-path", "logout"])
        {
            using var io = new ScriptedCliIo(new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "uat" });

            Assert.Equal(2, io.Run(command));

            Assert.Equal(["TRADESMART_ENVIRONMENT must be 'production' or 'sandbox'"], io.ErrorLines);
            Assert.Empty(io.OutLines);
            Assert.Equal(0, io.ClientsCreated);
        }
    }

    [Fact]
    public void SandboxWithTheProductionVariableConflicts()
    {
        foreach (string command in (string[])["login", "token-path", "logout"])
        {
            using var io = new ScriptedCliIo(new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "production" });

            Assert.Equal(2, io.Run(command, "--sandbox"));

            Assert.Equal(["--sandbox conflicts with TRADESMART_ENVIRONMENT=production; remove one"], io.ErrorLines);
            Assert.Empty(io.OutLines);
            Assert.Equal(0, io.ClientsCreated);
        }
    }

    [Fact]
    public void SandboxRefusesAKeysFileLinkedToTheProductionOne()
    {
        using var io = new ScriptedCliIo();
        KeyFile.Save(io.KeysFile, SandboxId, AppKey, SecretKey, io.Platform);
        try
        {
            File.CreateSymbolicLink(io.SandboxKeysFile, KeyFile.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        Assert.Equal(2, io.Run("login", "--sandbox"));

        string error = Assert.Single(io.ErrorLines);
        Assert.StartsWith("Cannot use the saved keys: ", error, StringComparison.Ordinal);
        Assert.Contains("is a link to another environment's saved keys (credentials.json)", error, StringComparison.Ordinal);
        Assert.Equal(0, io.ClientsCreated);
    }

    // ---- token-path and logout --------------------------------------------------------------------------

    [Fact]
    public void TokenPathNamesTheSandboxFileAndItsVariable()
    {
        using var io = new ScriptedCliIo();
        Assert.Equal(0, io.Run("token-path", "--sandbox"));
        Assert.Equal([io.SandboxTokenFile], io.OutLines);
        Assert.NotEqual(io.TokenFile, io.SandboxTokenFile);

        string custom = Path.Join(io.Env.Root, "sb.json");
        using var withVariable = new ScriptedCliIo(new Dictionary<string, string?>
        {
            ["TRADESMART_SANDBOX_TOKEN_FILE"] = custom,
            ["TRADESMART_ENVIRONMENT"] = "sandbox",
        });
        Assert.Equal(0, withVariable.Run("token-path"));
        Assert.Equal([custom], withVariable.OutLines);
    }

    [Fact]
    public void SandboxLogoutRemovesTheSandboxLoginAndKeysOnly()
    {
        using var io = new ScriptedCliIo();
        Save(io.SandboxTokenFile, SandboxId, TradeSmartEnvironment.Sandbox, io);
        Save(io.TokenFile, ProductionId, TradeSmartEnvironment.Production, io);
        KeyFile.Save(io.SandboxKeysFile, SandboxId, AppKey, SecretKey, io.Platform);
        KeyFile.Save(io.KeysFile, ProductionId, AppKey, SecretKey, io.Platform);

        Assert.Equal(0, io.Run("logout", "--sandbox", "--forget-keys"));

        Assert.False(File.Exists(io.SandboxTokenFile));
        Assert.False(File.Exists(io.SandboxKeysFile));
        Assert.True(File.Exists(io.TokenFile));
        Assert.True(File.Exists(io.KeysFile));
        Assert.Equal(
            [
                "Removed the saved login at " + io.SandboxTokenFile + ".",
                "Forgot the saved keys of every client id (" + SandboxId + "): removed " + io.SandboxKeysFile + ".",
            ],
            io.OutLines);
    }

    [Fact]
    public void LogoutRefusesAnotherEnvironmentsLoginAndRemovesNothing()
    {
        using var io = new ScriptedCliIo();
        string file = Path.Join(io.Env.Root, "login.json");
        Save(file, ProductionId, TradeSmartEnvironment.Production, io);
        string keys = Path.Join(io.Env.Root, "sandbox-credentials.json");
        KeyFile.Save(keys, SandboxId, AppKey, SecretKey, io.Platform);

        Assert.Equal(1, io.Run("logout", "--sandbox", "--forget-keys", "--token-file", file));

        Assert.Equal([file + " holds a production login; not removed; remove it with: " + Remove(TradeSmartEnvironment.Production, file, io)], io.ErrorLines);
        Assert.Empty(io.OutLines);
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(keys), "keys are kept too");
    }

    [Fact]
    public void ProductionLogoutRefusesASandboxLogin()
    {
        using var io = new ScriptedCliIo();
        Save(io.TokenFile, SandboxId, TradeSmartEnvironment.Sandbox, io);

        Assert.Equal(1, io.Run("logout"));

        Assert.Equal([io.TokenFile + " holds a sandbox login; not removed; remove it with: "
                + Remove(TradeSmartEnvironment.Sandbox, io.TokenFile, io)], io.ErrorLines);
        Assert.True(File.Exists(io.TokenFile));
    }

    [Fact]
    public void ProductionLogoutRemovesACopiedProductionLoginAtTheSandboxPath()
    {
        // The way out the sandbox guide gives for a copied token.json.
        using var io = new ScriptedCliIo();
        Save(io.TokenFile, ProductionId, TradeSmartEnvironment.Production, io);
        Save(io.SandboxTokenFile, ProductionId, TradeSmartEnvironment.Production, io);

        Assert.Equal(0, io.Run("logout", "--token-file", io.SandboxTokenFile));

        Assert.False(File.Exists(io.SandboxTokenFile), "the copy was not removed");
        Assert.True(File.Exists(io.TokenFile), "the production login was removed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ALooseModeLoginOfTheOtherEnvironmentIsJudged(bool sandboxCommand)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        await using LoopbackHttpServer api = Api(Session);
        var variables = sandboxCommand
            ? SandboxVariables
            : new Dictionary<string, string?> { ["TRADESMART_CLIENT_ID"] = ProductionId };
        using var io = new ScriptedCliIo(variables, api) { RedirectCode = Code };
        string file = sandboxCommand ? io.SandboxTokenFile : io.TokenFile;
        TradeSmartEnvironment held = sandboxCommand ? TradeSmartEnvironment.Production : TradeSmartEnvironment.Sandbox;
        Save(file, sandboxCommand ? ProductionId : SandboxId, held, io);
        File.SetUnixFileMode(file, (UnixFileMode)0b110_100_100); // 0644
        byte[] before = File.ReadAllBytes(file);
        string[] sandboxFlag = sandboxCommand ? ["--sandbox"] : [];

        int login = io.Run(["login", .. sandboxFlag]);
        await api.StopAsync();

        Assert.Equal(2, login);
        Assert.Equal(
            [file + " holds a " + (sandboxCommand ? "production" : "sandbox") + " login; use another --token-file, or remove it with: "
                + Remove(held, file, io)],
            io.ErrorLines);
        Assert.Empty(api.Requests);
        Assert.Equal(before, File.ReadAllBytes(file));

        using var logout = new ScriptedCliIo(variables);
        string logoutFile = sandboxCommand ? logout.SandboxTokenFile : logout.TokenFile;
        Save(logoutFile, sandboxCommand ? ProductionId : SandboxId, held, logout);
        File.SetUnixFileMode(logoutFile, (UnixFileMode)0b110_100_100);

        Assert.Equal(1, logout.Run(["logout", .. sandboxFlag]));
        Assert.Equal(
            [logoutFile + " holds a " + (sandboxCommand ? "production" : "sandbox") + " login; not removed; remove it with: "
                + Remove(held, logoutFile, logout)],
            logout.ErrorLines);
        Assert.True(File.Exists(logoutFile));
    }

    // ---- what chose the sandbox, the unset hint, the ignored production variables ------------------------

    [Fact]
    public async Task TheVariableNoteFollowsTheFirstLineAndNeverComesWithTheFlag()
    {
        await using LoopbackHttpServer api = Api(Session);
        var variables = SandboxVariables;
        variables["TRADESMART_ENVIRONMENT"] = "sandbox";
        using var io = new ScriptedCliIo(variables, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("login"));
        await api.StopAsync();

        Assert.Equal([FirstLine, Environments.VariableNote], io.OutLines[..2]);
        Assert.Single(io.OutLines, line => line == Environments.VariableNote);

        await using LoopbackHttpServer again = Api(Session);
        using var flagged = new ScriptedCliIo(variables, again) { RedirectCode = Code };
        Assert.Equal(0, flagged.Run("login", "--sandbox"));
        await again.StopAsync();
        Assert.DoesNotContain(Environments.VariableNote, flagged.OutLines);
        Assert.DoesNotContain(Environments.VariableNote, flagged.ErrorLines);
    }

    [Fact]
    public void TokenPathAndLogoutPrintTheNoteFirstOnStderr()
    {
        var variables = new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "sandbox" };

        using var path = new ScriptedCliIo(variables);
        Assert.Equal(0, path.Run("token-path"));
        Assert.Equal([path.SandboxTokenFile], path.OutLines);
        Assert.Equal([Environments.VariableNote], path.ErrorLines);

        using var logout = new ScriptedCliIo(variables);
        Save(logout.SandboxTokenFile, SandboxId, TradeSmartEnvironment.Sandbox, logout);
        Assert.Equal(0, logout.Run("logout"));
        Assert.Equal([Environments.VariableNote], logout.ErrorLines);
        Assert.Equal(["Removed the saved login at " + logout.SandboxTokenFile + "."], logout.OutLines);

        using var flagged = new ScriptedCliIo(variables);
        Assert.Equal(0, flagged.Run("token-path", "--sandbox"));
        Assert.Empty(flagged.ErrorLines);
    }

    [Fact]
    public void TheRefusalsEndWithTheUnsetHintWhenTheVariableIsSet()
    {
        // --sandbox also decided it, but the suggested command cannot run while the variable is set.
        using var login = new ScriptedCliIo(new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "sandbox" });
        Save(login.SandboxTokenFile, ProductionId, TradeSmartEnvironment.Production, login);
        Assert.Equal(2, login.Run("login", "--sandbox"));
        Assert.Equal(
            [
                login.SandboxTokenFile + " holds a production login; use another --token-file, or remove it with: "
                    + Remove(TradeSmartEnvironment.Production, login.SandboxTokenFile, login)
                    + " (unset TRADESMART_ENVIRONMENT first)",
            ],
            login.ErrorLines);

        using var logout = new ScriptedCliIo(new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "production" });
        Save(logout.TokenFile, SandboxId, TradeSmartEnvironment.Sandbox, logout);
        Assert.Equal(1, logout.Run("logout"));
        Assert.Equal(
            [
                logout.TokenFile + " holds a sandbox login; not removed; remove it with: "
                    + Remove(TradeSmartEnvironment.Sandbox, logout.TokenFile, logout) + " (unset TRADESMART_ENVIRONMENT first)",
            ],
            logout.ErrorLines);
    }

    [Fact]
    public void EachKeyPromptNamesTheIgnoredProductionKeyRightBeforeIt()
    {
        using var io = new ScriptedCliIo(new Dictionary<string, string?>
        {
            ["TRADESMART_SANDBOX_CLIENT_ID"] = SandboxId,
            ["TRADESMART_CLIENT_ID"] = ProductionId,
            ["TRADESMART_APP_KEY"] = "production-app-key",
            ["TRADESMART_SECRET_KEY"] = "production-secret-key",
        });
        io.Answer(AppKey, null);

        Assert.Equal(2, io.Run("login", "--sandbox"));

        Assert.Equal(
            [
                "TRADESMART_APP_KEY is ignored in the sandbox; set TRADESMART_SANDBOX_APP_KEY",
                "TRADESMART_SECRET_KEY is ignored in the sandbox; set TRADESMART_SANDBOX_SECRET_KEY",
                "No secret key given: set TRADESMART_SANDBOX_SECRET_KEY.",
            ],
            io.ErrorLines);
        Assert.Equal([("Sandbox app key: ", false), ("Sandbox secret key: ", false)], io.Prompts);
        Assert.DoesNotContain("production-", io.ErrorText + io.OutText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SavedSandboxKeysAskForNothingAndNameNoIgnoredKey()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?>
            {
                ["TRADESMART_SANDBOX_CLIENT_ID"] = SandboxId,
                ["TRADESMART_APP_KEY"] = "production-app-key",
            },
            api)
        { RedirectCode = Code };
        KeyFile.Save(io.SandboxKeysFile, SandboxId, AppKey, SecretKey, io.Platform);

        Assert.Equal(0, io.Run("login", "--sandbox"));
        await api.StopAsync();

        Assert.Empty(io.Prompts);
        Assert.DoesNotContain("is ignored in the sandbox", io.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public void APowerShellOnlyPathIsMarkedInTheRefusalAndTheForgetHints()
    {
        const string path = "C:\\Users\\a$b\\login.json";
        Assert.Equal("'C:\\Users\\a$b\\login.json' (PowerShell)", Login.PathArg(path, Platform.Windows));
        Assert.Equal("\"C:\\Users\\ab\\login.json\"", Login.PathArg("C:\\Users\\ab\\login.json", Platform.Windows));
        Assert.Equal("'/home/a$b/login.json'", Login.PathArg("/home/a$b/login.json", Platform.Posix));

        var command = new PrintedCommand("dnx TradeSmart.Tool logout --token-file 'C:\\a$b.json' --forget-keys", true);
        Assert.Equal(
            "`dnx TradeSmart.Tool logout --token-file 'C:\\a$b.json' --forget-keys --client-id SANDID1` (PowerShell)",
            command.Backticked(SandboxId, Platform.Windows));
        var plain = new PrintedCommand("dnx TradeSmart.Tool logout --forget-keys", false);
        Assert.Equal("`dnx TradeSmart.Tool logout --forget-keys`", plain.Backticked(null, Platform.Windows));
        Assert.Equal(
            "`dnx TradeSmart.Tool logout --forget-keys --client-id 'a$b'` (PowerShell)",
            plain.Backticked("a$b", Platform.Windows));
    }

    /// <summary>A login of <paramref name="environment"/> written as the host writes files (the Windows-rules tests run anywhere).</summary>
    private static void SaveOnHost(string path, string clientId, TradeSmartEnvironment environment)
    {
        DateTimeOffset issued = ScriptedCliIo.Start;
        TokenFile.Write(
            path,
            new StoredLogin(clientId, new Secret("saved-token"), issued, Expiry.Next(issued)),
            ProcessEnvironment.CurrentPlatform,
            environment: environment);
    }

    [Fact]
    public void UnderWindowsRulesTheLogoutRefusalMarksAPowerShellOnlyPathBeforeTheUnsetHint()
    {
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "sandbox" }, platform: Platform.Windows);
        string file = Path.Join(Path.GetDirectoryName(io.TokenFile), "a$b.json");
        SaveOnHost(file, ProductionId, TradeSmartEnvironment.Production);

        Assert.Equal(1, io.Run("logout", "--token-file", file));

        Assert.Equal(
            file + " holds a production login; not removed; remove it with: " + Prog + " logout --token-file '" + file
                + "' (PowerShell) (unset TRADESMART_ENVIRONMENT first)",
            io.ErrorLines[^1]);
        Assert.True(File.Exists(file), "the other environment's login was not removed");
    }

    [Fact]
    public void UnderWindowsRulesTheSaveRefusalMarksAPowerShellOnlyPathBeforeTheUnsetHint()
    {
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_ENVIRONMENT"] = "production" }, platform: Platform.Windows);
        string file = Path.Join(Path.GetDirectoryName(io.TokenFile), "a$b.json");
        SaveOnHost(file, SandboxId, TradeSmartEnvironment.Sandbox);

        Assert.Equal(2, io.Run("login", "--token-file", file));

        Assert.Equal(
            file + " holds a sandbox login; use another --token-file, or remove it with: " + Prog
                + " logout --sandbox --token-file '" + file + "' (PowerShell) (unset TRADESMART_ENVIRONMENT first)",
            io.ErrorLines[^1]);
        Assert.Empty(io.Prompts);
    }

    [Fact]
    public void UnderWindowsRulesTheForgetHintIsPowerShellOnlyOnlyForANamedDollarPath()
    {
        string folder = Path.Combine(Path.GetTempPath(), "tradesmart-tests", Guid.NewGuid().ToString("N"));
        string defaultFile = Path.Join(folder, "d$fault.json");
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_TOKEN_FILE"] = defaultFile }, platform: Platform.Windows);
        string named = Path.Join(folder, "a$b.json");

        PrintedCommand forNamed = Login.ForgetCommand(io, named, TradeSmartEnvironment.Production);
        Assert.True(forNamed.PowerShellOnly);
        Assert.Equal(Prog + " logout --token-file '" + named + "' --forget-keys", forNamed.Text);
        Assert.Equal(
            "`" + Prog + " logout --token-file '" + named + "' --forget-keys` (PowerShell)",
            forNamed.Backticked(null, Platform.Windows));

        // The default file is never named, so its $ does not make the command PowerShell-only.
        PrintedCommand forDefault = Login.ForgetCommand(io, defaultFile, TradeSmartEnvironment.Production);
        Assert.False(forDefault.PowerShellOnly);
        Assert.Equal(Prog + " logout --forget-keys", forDefault.Text);
    }

    [Fact]
    public void HelpListsTheSandboxOption()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, io.Run("--help"));

        string text = io.OutText;
        Assert.Contains("--sandbox", text, StringComparison.Ordinal);
        Assert.Contains("TRADESMART_SANDBOX_TOKEN_FILE", text, StringComparison.Ordinal);
        Assert.Contains("TRADESMART_ENVIRONMENT=sandbox", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSandboxClientTheCommandBuildsIsASandboxClient()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(SandboxVariables, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("login", "--sandbox"));
        await api.StopAsync();

        Assert.Equal(TradeSmartEnvironment.Sandbox, io.LastClientEnvironment);
        Assert.Equal(IPAddress.Loopback, io.BoundHost);
    }
}

using System.Diagnostics;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Cli;
using TradeSmartOnline.Sdk.Tests.Integration;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The command line of the login command (contract §6.6-6.7) parsed without running anything, the usage errors
/// <c>Cli.Run</c> reports with exit code 2, and the pure helpers: the shell hints and quoting, the code in a pasted
/// text or a query, and the browser launcher's command. All values are synthetic.
/// </summary>
public sealed class CliArgsTests
{
    // ---- commands ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(new string[0], "login")]
    [InlineData(new[] { "login" }, "login")]
    [InlineData(new[] { "token-path" }, "token-path")]
    [InlineData(new[] { "logout" }, "logout")]
    [InlineData(new[] { "--client-id", "SYNTH01" }, "login")]
    [InlineData(new[] { "--no-browser" }, "login")]
    public void TheFirstArgumentNamesTheCommandAndLoginIsTheDefault(string[] argv, string command)
    {
        Assert.Equal(command, CliArgs.Parse(argv).Command);
    }

    [Fact]
    public void ToStringNeverShowsTheAppKey()
    {
        var args = CliArgs.Parse(["--app-key", "synth-app-1", "--client-id", "SYNTH01"]);

        string text = args.ToString();

        Assert.DoesNotContain("synth-app-1", text, StringComparison.Ordinal);
        Assert.Contains("AppKey = ***", text, StringComparison.Ordinal);
        Assert.Contains("ClientId = SYNTH01", text, StringComparison.Ordinal);
        Assert.Contains("AppKey = null", CliArgs.Parse([]).ToString(), StringComparison.Ordinal);
        Assert.Equal(args with { }, args); // equality still compares every value
        Assert.NotEqual(args with { AppKey = "other" }, args);
    }

    [Fact]
    public void TheDefaultsAreLoopbackPort8080AndNoFlags()
    {
        var args = CliArgs.Parse([]);

        Assert.Equal(new CliArgs("login", null, null, null, 8080, false, "127.0.0.1", false, false, false), args);
        Assert.Equal(8080, CliArgs.DefaultPort);
        Assert.Equal("127.0.0.1", CliArgs.Loopback);
    }

    [Fact]
    public void EveryLoginOptionIsReadInBothForms()
    {
        var args = CliArgs.Parse(
        [
            "login", "--token-file", "t.json", "--client-id=SYNTH01", "--app-key", "app-1", "--port=9090",
            "--listen-host", "0.0.0.0", "--no-browser", "--no-save-keys",
        ]);

        Assert.Equal(
            new CliArgs("login", "t.json", "SYNTH01", "app-1", 9090, true, "0.0.0.0", true, false, false), args);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("token-path")]
    [InlineData("logout")]
    public void SandboxIsAFlagOfEveryCommand(string command)
    {
        Assert.True(CliArgs.Parse([command, "--sandbox"]).Sandbox);
        Assert.False(CliArgs.Parse([command]).Sandbox);
    }

    [Fact]
    public void SandboxTakesNoValueAndDefaultsToLogin()
    {
        Assert.True(CliArgs.Parse(["--sandbox"]).Sandbox);
        Assert.Equal("login", CliArgs.Parse(["--sandbox"]).Command);
        Assert.Equal(
            "--sandbox takes no value",
            Assert.Throws<CliUsageException>(() => CliArgs.Parse(["--sandbox=yes"])).Message);
    }

    [Fact]
    public void TheLastValueOfAnOptionWins()
    {
        Assert.Equal(9091, CliArgs.Parse(["--port", "9090", "--port", "9091"]).Port);
    }

    [Fact]
    public void LogoutReadsForgetKeysAndClientIdTogether()
    {
        var args = CliArgs.Parse(["logout", "--forget-keys", "--client-id", "SYNTH01", "--token-file", "t.json"]);

        Assert.Equal(new CliArgs("logout", "t.json", "SYNTH01", null, 8080, false, "127.0.0.1", false, true, false), args);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void HelpAnywhereAsksForTheHelpText(string flag)
    {
        Assert.Equal(CliArgs.Help, CliArgs.Parse([flag]).Command);
        Assert.Equal(CliArgs.Help, CliArgs.Parse(["logout", "--forget-keys", flag]).Command);
        Assert.Equal(CliArgs.Help, CliArgs.Parse(["--port", "0", flag]).Command);
    }

    [Fact]
    public void TheHelpTextNamesEveryCommandAndOption()
    {
        string help = CliArgs.HelpText();

        foreach (string word in (string[])
            [
                "Usage: dnx TradeSmart.Tool [login|token-path|logout]", "token-path", "logout", "--token-file PATH",
                "--client-id ID", "--app-key KEY", "--port PORT", "--listen-host IP", "--no-browser",
                "--no-save-keys", "--forget-keys", "--sandbox", "TRADESMART_SANDBOX_TOKEN_FILE", "TRADESMART_SANDBOX_CLIENT_ID",
                "TRADESMART_SANDBOX_SECRET_KEY", "TRADESMART_ENVIRONMENT=sandbox", "http://127.0.0.1:PORT/callback", "TRADESMART_SECRET_KEY",
                "Exit codes: 0 success, 1 login failed or cancelled, 2 usage or configuration error.",
            ])
        {
            Assert.Contains(word, help, StringComparison.Ordinal);
        }
    }

    // ---- usage errors -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(new[] { "login", "extra" }, "unexpected argument: extra")]
    [InlineData(new[] { "frobnicate" }, "unexpected argument: frobnicate")]
    [InlineData(new[] { "--client-id" }, "--client-id needs a value")]
    [InlineData(new[] { "--client-id", "--no-browser" }, "--client-id needs a value")]
    [InlineData(new[] { "--no-browser=yes" }, "--no-browser takes no value")]
    [InlineData(new[] { "--forget-keys" }, "unrecognised option for login: --forget-keys")]
    [InlineData(new[] { "token-path", "--client-id", "X" }, "unrecognised option for token-path: --client-id")]
    [InlineData(new[] { "logout", "--port", "1" }, "unrecognised option for logout: --port")]
    [InlineData(new[] { "logout", "--client-id", "SYNTH01" },
        "--client-id is used only with --forget-keys (logout always removes the token file)")]
    [InlineData(new[] { "logout", "--forget-keys", "--client-id", "  " },
        "--client-id must not be blank; leave it out to forget the keys of every client id")]
    [InlineData(new[] { "logout", "--forget-keys", "--client-id=" },
        "--client-id must not be blank; leave it out to forget the keys of every client id")]
    public void ABadCommandLineIsAUsageError(string[] argv, string message)
    {
        CliUsageException thrown = Assert.Throws<CliUsageException>(() => CliArgs.Parse(argv));

        Assert.Equal(message, thrown.Message);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("65535", 65535)]
    [InlineData(" 8081 ", 8081)]
    [InlineData("+8082", 8082)]
    public void APortIsOneTo65535(string text, int port)
    {
        Assert.Equal(port, CliArgs.Parse(["--port", text]).Port);
    }

    [Theory]
    [InlineData("0", "--port: port must be 1-65535, not 0")]
    [InlineData("65536", "--port: port must be 1-65535, not 65536")]
    [InlineData("99999999999999999999", "--port: port must be 1-65535, not 99999999999999999999")]
    [InlineData("-1", "--port: not a port number: '-1'")]
    [InlineData("abc", "--port: not a port number: 'abc'")]
    [InlineData("80.5", "--port: not a port number: '80.5'")]
    [InlineData("", "--port: not a port number: ''")]
    [InlineData("\u0661\u0662", "--port: not a port number: '\u0661\u0662'")]
    public void APortOutsideTheRangeOrNotANumberIsRefused(string text, string message)
    {
        Assert.Equal(message, Assert.Throws<CliUsageException>(() => CliArgs.Parse(["--port=" + text])).Message);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.1.20")]
    [InlineData("255.255.255.255")]
    [InlineData(" 127.0.0.2 ")]
    public void AListenHostIsAnIpv4Literal(string text)
    {
        Assert.Equal(text.Trim(), CliArgs.Parse(["--listen-host", text]).ListenHost);
    }

    [Theory]
    [InlineData("::1", "an IPv6 address")]
    [InlineData("::", "an IPv6 address")]
    [InlineData("::ffff:127.0.0.1", "an IPv6 address")]
    [InlineData("[::1]", "an IPv6 address")]
    [InlineData("localhost", "not an IPv4 address")]
    [InlineData("127.1", "not an IPv4 address")]
    [InlineData("127.0.0.01", "not an IPv4 address")]
    [InlineData("256.0.0.1", "not an IPv4 address")]
    [InlineData("1.2.3.4.5", "not an IPv4 address")]
    [InlineData("", "not an IPv4 address")]
    public void AnythingButAnIpv4LiteralIsRefused(string text, string kind)
    {
        CliUsageException thrown =
            Assert.Throws<CliUsageException>(() => CliArgs.Parse(["--listen-host=" + text]));

        Assert.Equal(
            "--listen-host: '" + text + "' is " + kind + "; --listen-host accepts IPv4 addresses only", thrown.Message);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.255.0.9", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.0.0.127", false)]
    public void LoopbackIs127Slash8(string address, bool loopback)
    {
        Assert.Equal(loopback, CliArgs.IsLoopback(address));
    }

    [Theory]
    [InlineData(new[] { "--listen-host", "::1" }, "accepts IPv4 addresses only")]
    [InlineData(new[] { "--listen-host", "localhost" }, "accepts IPv4 addresses only")]
    [InlineData(new[] { "--port", "0" }, "port must be 1-65535, not 0")]
    [InlineData(new[] { "logout", "--client-id", "SYNTH01" }, "--client-id is used only with --forget-keys")]
    public void RunReportsAUsageErrorWithExitCode2AndSendsNothing(string[] argv, string message)
    {
        using var io = new ScriptedCliIo();

        int exit = Cli.Run(argv, io);

        Assert.Equal(2, exit);
        string[] lines = io.ErrorLines;
        Assert.StartsWith("dnx TradeSmart.Tool: error: ", lines[0], StringComparison.Ordinal);
        Assert.Contains(message, lines[0], StringComparison.Ordinal);
        Assert.Equal("Run `dnx TradeSmart.Tool --help` for the options.", lines[1]);
        Assert.Empty(io.OutText);
        Assert.Empty(io.Prompts);
        Assert.Null(io.LastServer);
        Assert.Equal(0, io.ClientsCreated);
    }

    [Fact]
    public void RunPrintsTheHelpWithExitCode0()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, Cli.Run(["--help"], io));

        Assert.Equal(CliArgs.HelpText() + "\n", io.OutText);
        Assert.Empty(io.ErrorText);
    }

    [Fact]
    public void TheLoginHintOfFromEnvNamesThisSdksCommandFirst()
    {
        Assert.StartsWith(
            "log in with a TradeSmart SDK's login command (all save the same login): this SDK's `dnx TradeSmart.Tool"
                + " login`, ",
            EnvResolver.LoginHint,
            StringComparison.Ordinal);
        Assert.Contains("`python -m tradesmart login`", EnvResolver.LoginHint, StringComparison.Ordinal);
        Assert.Contains("`npx tradesmart login`", EnvResolver.LoginHint, StringComparison.Ordinal);
        Assert.Contains("`java -jar tradesmart-<version>.jar login`", EnvResolver.LoginHint, StringComparison.Ordinal);
    }

    // ---- shell hints and quoting ----------------------------------------------------------------------------

    [Theory]
    [InlineData("/tmp/tok.json", "'/tmp/tok.json'")]
    [InlineData("/tmp/a b/tok.json", "'/tmp/a b/tok.json'")]
    [InlineData("/tmp/it's/$HOME/`x`", "'/tmp/it'\\''s/$HOME/`x`'")]
    public void PosixHintsQuoteWithSingleQuotes(string path, string quoted)
    {
        Assert.Equal(["export TRADESMART_TOKEN_FILE=" + quoted], Login.EnvHints(path, Platform.Posix));
        Assert.Equal(quoted, Login.CommandArg(path, Platform.Posix));
        Assert.False(Login.PowerShellOnly(path, Platform.Posix));
    }

    [Fact]
    public void WindowsHintsCoverPowerShellAndCmd()
    {
        const string Path = @"C:\Users\me\tok.json";

        Assert.Equal(
            [
                @"PowerShell: $env:TRADESMART_TOKEN_FILE = 'C:\Users\me\tok.json'",
                @"cmd:        set ""TRADESMART_TOKEN_FILE=C:\Users\me\tok.json""",
            ],
            Login.EnvHints(Path, Platform.Windows));
        Assert.Equal("\"" + Path + "\"", Login.CommandArg(Path, Platform.Windows));
        Assert.False(Login.PowerShellOnly(Path, Platform.Windows));
    }

    [Theory]
    [InlineData(@"C:\100%\tok.json", @"'C:\100%\tok.json'")]
    [InlineData("C:\\a\"b\\tok.json", "'C:\\a\"b\\tok.json'")]
    [InlineData(@"C:\it's\tok.json", @"'C:\it''s\tok.json'")]
    [InlineData("C:\\a\u2019b\\tok.json", "'C:\\a\u2019\u2019b\\tok.json'")]
    public void AWindowsPathCmdCannotQuoteIsForPowerShellOnly(string path, string quoted)
    {
        string[] hints = [.. Login.EnvHints(path, Platform.Windows)];

        Assert.Equal("PowerShell: $env:TRADESMART_TOKEN_FILE = " + quoted, hints[0]);
        if (path.Contains('%', StringComparison.Ordinal) || path.Contains('"', StringComparison.Ordinal))
        {
            Assert.Equal("cmd:        (this path cannot be quoted safely for cmd; use PowerShell)", hints[1]);
            Assert.True(Login.PowerShellOnly(path, Platform.Windows));
            Assert.Equal(quoted, Login.CommandArg(path, Platform.Windows));
        }
        else
        {
            Assert.Equal("cmd:        set \"TRADESMART_TOKEN_FILE=" + path + "\"", hints[1]);
        }
    }

    [Theory]
    [InlineData(@"C:\$x\tok.json")]
    [InlineData(@"C:\`x\tok.json")]
    [InlineData("C:\\\u201Cx\\tok.json")]
    public void AWindowsPathPowerShellExpandsInDoubleQuotesIsSingleQuoted(string path)
    {
        Assert.True(Login.PowerShellOnly(path, Platform.Windows));
        Assert.Equal("'" + path + "'", Login.CommandArg(path, Platform.Windows));
    }

    [Theory]
    [InlineData("SYNTH01", "SYNTH01")]
    [InlineData("a-b_c.d", "a-b_c.d")]
    [InlineData("a b", "'a b'")]
    [InlineData("", "''")]
    [InlineData("\u00e9", "'\u00e9'")]
    public void AClientIdIsQuotedOnlyWhenItIsNotPlain(string id, string expected)
    {
        Assert.Equal(expected, Login.QuotedArg(id, Platform.Posix));
    }

    // ---- the code in a pasted text or a query --------------------------------------------------------------

    [Theory]
    [InlineData("abc123", "abc123")]
    [InlineData("  abc123 \n", "abc123")]
    [InlineData("http://127.0.0.1:8080/callback?code=abc123", "abc123")]
    [InlineData("http://127.0.0.1:8080/callback?state=x&code=abc%2B1&x=y", "abc+1")]
    [InlineData("/callback?code=a+b", "a b")]
    [InlineData("?code=abc", "abc")]
    [InlineData("code=abc", "abc")]
    [InlineData("http://127.0.0.1:8080/callback?code=abc#frag", "abc")]
    [InlineData("http://127.0.0.1:8080/callback?code=&code=second", "second")]
    [InlineData("?code=%zz", "%zz")]
    public void ThePastedCodeOrRedirectUrlGivesTheCode(string pasted, string code)
    {
        Assert.Equal(code, CallbackServer.ExtractCode(pasted));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://127.0.0.1:8080/callback")]
    [InlineData("http://127.0.0.1:8080/callback?state=x")]
    [InlineData("?code=")]
    [InlineData("?code=%20%20")]
    public void APasteWithoutACodeGivesNone(string pasted)
    {
        Assert.Null(CallbackServer.ExtractCode(pasted));
    }

    // ---- the browser launcher -------------------------------------------------------------------------------

    [Fact]
    public void OnWindowsTheShellOpensTheUrl()
    {
        var url = new Uri("https://login.example.test/authorize?client_id=app%201&x=1");

        ProcessStartInfo info = Assert.IsType<ProcessStartInfo>(BrowserOpener.StartInfo(url, BrowserOpener.Launcher.Windows));

        Assert.True(info.UseShellExecute);
        Assert.Equal(url.AbsoluteUri, info.FileName);
        Assert.Empty(info.ArgumentList);
        Assert.Equal(string.Empty, info.Arguments);
    }

    [Theory]
    [InlineData("MacOS", "open")]
    [InlineData("Other", "xdg-open")]
    public void ElsewhereTheLauncherGetsTheUrlAsOneArgument(string launcher, string program)
    {
        var url = new Uri("https://login.example.test/authorize?client_id=a;b&x=$(id)");

        ProcessStartInfo info = Assert.IsType<ProcessStartInfo>(BrowserOpener.StartInfo(url, Enum.Parse<BrowserOpener.Launcher>(launcher)));

        Assert.False(info.UseShellExecute);
        Assert.Equal(program, info.FileName);
        Assert.Equal([url.AbsoluteUri], info.ArgumentList);
        Assert.Equal(string.Empty, info.Arguments);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.test/x")]
    [InlineData("javascript:alert(1)")]
    public void OnlyHttpAndHttpsUrlsAreOpened(string text)
    {
        var url = new Uri(text);

        Assert.Null(BrowserOpener.StartInfo(url, BrowserOpener.Launcher.Other));
        Assert.Null(BrowserOpener.StartInfo(url, BrowserOpener.Launcher.Windows));
        Assert.False(BrowserOpener.Open(url));
    }
}

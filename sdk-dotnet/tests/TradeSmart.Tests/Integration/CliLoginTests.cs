using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Cli;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The login command end to end (contract §6.6-6.7): the loopback callback server, the browser and paste paths, the
/// single code exchange against a loopback API server, the account check, the saved token and the printed lines, the
/// saved keys (sources, saving rules, refusals) and <c>token-path</c> / <c>logout</c>. Every case runs in an isolated
/// environment; all values are synthetic.
/// </summary>
public sealed class CliLoginTests
{
    private const string ClientId = "SYNTH01";
    private const string AppKey = "synth-app-1";
    private const string SecretKey = "synth-secret-9";
    private const string Code = "synth-code-42";
    private const string Token = "synth-token-77";
    private const string Prog = "dnx TradeSmart.Tool";

    private static readonly string Session =
        "{\"stat\":\"Ok\",\"access_token\":\"" + Token + "\",\"uid\":\"SYNTH01\",\"actid\":\"SYNTH01\","
        + "\"uname\":\"Synthetic User\"}";

    private static Dictionary<string, string?> AllFromEnvironment => new()
    {
        ["TRADESMART_CLIENT_ID"] = ClientId,
        ["TRADESMART_APP_KEY"] = AppKey,
        ["TRADESMART_SECRET_KEY"] = SecretKey,
    };

    // ---- the callback server -----------------------------------------------------------------------------

    [Fact]
    public async Task TheCallbackAnswers200ForTheFirstCodeAndHandsItOver()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        CallbackReply reply = await RawHttp.GetAsync(server.Port, "/callback?code=" + Code);

        Assert.Equal(200, reply.Status);
        Assert.Equal("Login complete. You can close this window and return to the terminal.", reply.Body);
        Assert.Contains("Content-Type: text/plain; charset=utf-8", reply.Head, StringComparison.Ordinal);
        Assert.Equal(Code, server.WaitForCode(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("/callback")]
    [InlineData("/callback?state=x")]
    [InlineData("/callback?code=")]
    [InlineData("/callback?code=%20+")]
    public async Task ACallbackWithoutACodeIs400(string target)
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        CallbackReply reply = await RawHttp.GetAsync(server.Port, target);

        Assert.Equal(400, reply.Status);
        Assert.Equal("No authorisation code in the redirect.", reply.Body);
        Assert.Null(server.WaitForCode(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/favicon.ico")]
    [InlineData("/callbackx?code=abc")]
    [InlineData("/other/callback?code=abc")]
    public async Task AnyOtherPathIs404(string target)
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        CallbackReply reply = await RawHttp.GetAsync(server.Port, target);

        Assert.Equal(404, reply.Status);
        Assert.Equal("Not found.", reply.Body);
        Assert.Null(server.WaitForCode(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ATrailingSlashOnTheCallbackPathIsAccepted()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        Assert.Equal(200, (await RawHttp.GetAsync(server.Port, "/callback/?code=abc")).Status);
        Assert.Equal("abc", server.WaitForCode(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnotherMethodIs501()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        CallbackReply reply = await RawHttp.SendAsync(server.Port, "POST /callback?code=abc HTTP/1.1\r\nHost: x\r\nContent-Length: 0\r\n\r\n");

        Assert.Equal(501, reply.Status);
        Assert.Null(server.WaitForCode(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ASecondCodeGets409AndTheFirstCodeWins()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        CallbackReply first = await RawHttp.GetAsync(server.Port, "/callback?code=first");
        CallbackReply second = await RawHttp.GetAsync(server.Port, "/callback?code=second");
        CallbackReply third = await RawHttp.GetAsync(server.Port, "/callback?code=first");

        Assert.Equal(200, first.Status);
        Assert.Equal(409, second.Status);
        Assert.Equal("Login already received. You can close this window.", second.Body);
        Assert.Equal(409, third.Status);
        Assert.Equal("first", server.WaitForCode(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnIdleConnectionNeverDelaysTheRealRedirect()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);
        using var idle = new TcpClient();
        await idle.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        using var partial = new TcpClient();
        await partial.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        await partial.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET /callback?co"), TestContext.Current.CancellationToken);
        var watch = Stopwatch.StartNew();

        CallbackReply reply = await RawHttp.GetAsync(server.Port, "/callback?code=" + Code);

        Assert.Equal(200, reply.Status);
        Assert.Equal(Code, server.WaitForCode(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        // Served after the idle connections instead of beside them, the redirect would wait for their 10 s; the bound
        // leaves room for a busy machine.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), "the redirect waited " + watch.Elapsed);
    }

    [Fact]
    public async Task AtMost32ConnectionsStayOpenAndTheOldestMakesRoomForTheRedirect()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);
        var idle = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 40; i++)
            {
                var client = new TcpClient();
                idle.Add(client);
                await client.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
            }

            CallbackReply reply = await RawHttp.GetAsync(server.Port, "/callback?code=" + Code);

            Assert.Equal(200, reply.Status);
            Assert.Equal(Code, server.WaitForCode(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            bool[] closed = await Task.WhenAll(idle.Select(client => ClosedByServerAsync(client, TimeSpan.FromSeconds(3))));
            Assert.All(closed[..8], Assert.True); // the eight oldest made room for the newer ones
            Assert.False(closed[^1], "the newest idle connection was closed");
        }
        finally
        {
            idle.ForEach(client => client.Dispose());
        }
    }

    [Fact]
    public async Task ARedirectWhoseRequestLineArrivedIsNeverTheOneClosedToMakeRoom()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);
        using var redirect = new TcpClient();
        await redirect.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        NetworkStream stream = redirect.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("GET /callback?code=" + Code + " HTTP/1.1\r\n"), TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => server.SpokenCount == 1);
        var idle = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 33; i++) // 31 to fill the server, then 2 more
            {
                var client = new TcpClient();
                idle.Add(client);
                await client.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
            }

            await WaitUntilAsync(() => server.AcceptedCount == 34);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("Host: 127.0.0.1\r\n\r\n"), TestContext.Current.CancellationToken);
            string reply = await new StreamReader(stream, Encoding.ASCII).ReadLineAsync(TestContext.Current.CancellationToken) ?? "";

            Assert.Equal("HTTP/1.1 200 OK", reply);
            Assert.Equal(Code, server.WaitForCode(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            bool[] closed = await Task.WhenAll(idle.Take(2).Select(client => ClosedByServerAsync(client, TimeSpan.FromSeconds(3))));
            Assert.All(closed, Assert.True); // the two oldest idle ones made room instead
        }
        finally
        {
            idle.ForEach(client => client.Dispose());
        }
    }

    [Fact]
    public async Task WhenEveryConnectionHasSentItsRequestLineANewOneIsRefused()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0, maxConnections: 2, connectionTime: TimeSpan.FromSeconds(10));
        var busy = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var client = new TcpClient();
                busy.Add(client);
                await client.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET /favicon.ico HTTP/1.1\r\n"), TestContext.Current.CancellationToken);
            }

            await WaitUntilAsync(() => server.SpokenCount == 2);
            using var late = new TcpClient();
            await late.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);

            Assert.True(await ClosedByServerAsync(late, TimeSpan.FromSeconds(3)), "the new connection was kept");
            Assert.False(await ClosedByServerAsync(busy[0], TimeSpan.FromMilliseconds(300)), "a busy connection was closed");
            Assert.False(await ClosedByServerAsync(busy[1], TimeSpan.FromMilliseconds(300)), "a busy connection was closed");
        }
        finally
        {
            busy.ForEach(client => client.Dispose());
        }
    }

    [Fact]
    public async Task AConnectionIsClosedAfterItsTimeEvenWhileItKeepsSendingSlowly()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0, maxConnections: 32, connectionTime: TimeSpan.FromMilliseconds(500));
        using var silent = new TcpClient();
        await silent.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        using var dripping = new TcpClient();
        await dripping.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        using var stop = new CancellationTokenSource();
        Task drip = DripAsync(dripping.GetStream(), stop.Token);

        bool silentClosed = await ClosedByServerAsync(silent, TimeSpan.FromSeconds(5));
        bool drippingClosed = await ClosedByServerAsync(dripping, TimeSpan.FromSeconds(5));
        await stop.CancelAsync();
        await Record.ExceptionAsync(() => drip);

        Assert.True(silentClosed, "a silent connection stayed open");
        Assert.True(drippingClosed, "a connection sending one byte at a time stayed open");
    }

    [Fact]
    public void WithoutACallbackTheWaitEndsWithNoCode()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);
        var watch = Stopwatch.StartNew();

        Assert.Null(server.WaitForCode(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(150));
    }

    [Fact]
    public void ACancelledWaitThrows()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() => server.WaitForCode(TimeSpan.FromSeconds(5), cancel.Token));
    }

    [Fact]
    public void ABusyPortCannotBeBound()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;

            Assert.Throws<SocketException>(() => CallbackServer.Start(IPAddress.Loopback, port));
        }
        finally
        {
            other.Stop();
        }
    }

    [Fact]
    public async Task TheServerListensOnTheGivenAddressOnlyAndStopsOnDispose()
    {
        var server = CallbackServer.Start(IPAddress.Loopback, 0);
        int port = server.Port;
        Assert.Equal(IPAddress.Loopback, server.Address);

        server.Dispose();
        server.Dispose();

        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(
            async () => await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnOversizedRequestIsRefusedWithoutAWait()
    {
        using var server = CallbackServer.Start(IPAddress.Loopback, 0);

        CallbackReply reply = await RawHttp.SendAsync(
            server.Port, "GET /callback?code=" + new string('a', 20_000) + " HTTP/1.1\r\nHost: x\r\n\r\n");

        Assert.Equal(400, reply.Status);
        Assert.Null(server.WaitForCode(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken));
    }

    // ---- login: browser and callback ------------------------------------------------------------------

    [Fact]
    public async Task ABrowserLoginSavesTheTokenAndPrintsTheSuccessLines()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        int exit = io.Run();
        await api.StopAsync();

        Assert.Equal(0, exit);
        string tokenFile = io.TokenFile;
        Assert.Equal(
            [
                "Your browser shows the TradeSmart login page; log in there.",
                "Waiting up to 120 s for the redirect to http://127.0.0.1:8080/callback ...",
                "Logged in as Synthetic User (SYNTH01).",
                "The token is valid until 2026-11-11 06:00 IST (TradeSmart tokens expire daily at 06:00 IST).",
                "Saved to " + tokenFile + "; TradeSmart.FromEnv() uses it.",
                "Remove the saved login with `" + Prog + " logout`.",
            ],
            io.OutLines);
        Assert.Empty(io.ErrorText);
        Assert.Empty(io.Prompts);
        Assert.Equal(IPAddress.Loopback, io.BoundHost);
        Assert.Equal(8080, io.RequestedPort);
        Uri opened = Assert.Single(io.BrowserUrls);
        Assert.Equal("https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth?client_id=" + AppKey, opened.AbsoluteUri);
        Assert.Equal(200, (await io.RedirectReply!).Status);

        ReceivedRequest request = Assert.Single(api.Requests);
        Assert.Equal("POST /GenAcsTok HTTP/1.1", request.RequestLine);
        Assert.Equal(
            "jData={\"code\":\"" + Code + "\",\"checksum\":\"" + Checksum.Compute(AppKey, SecretKey, Code) + "\"}",
            request.Body);
        Assert.Empty(request.HeaderValues("Authorization"));

        StoredLogin? saved = TokenFile.Read(tokenFile, io.Clock, io.Platform);
        Assert.NotNull(saved);
        Assert.Equal(ClientId, saved.ClientId);
        Assert.Equal(Token, saved.AccessToken.Reveal());
        Assert.Equal(TimeSpan.FromMinutes(330), saved.IssuedAt.Offset);
        string text = File.ReadAllText(tokenFile);
        Assert.Contains("\"issued_at\": \"2026-11-10T09:15:30+05:30\"", text, StringComparison.Ordinal);
        Assert.Contains("\"expires_at\": \"2026-11-11T06:00:00+05:30\"", text, StringComparison.Ordinal);
        Assert.False(File.Exists(io.KeysFile), "keys from the environment are never saved");
    }

    [Fact]
    public async Task WhenNoBrowserOpensTheUrlIsShownAndTheRedirectIsStillAwaited()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code, BrowserOpens = false };

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        string[] lines = io.OutLines;
        Assert.Equal("Open this URL in your browser and log in; this window continues by itself after the redirect.", lines[0]);
        Assert.Equal("https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth?client_id=" + AppKey, lines[1]);
        Assert.StartsWith("Waiting up to 120 s", lines[2], StringComparison.Ordinal);
        Assert.Empty(io.Prompts);
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task NoBrowserPrintsTheUrlAsksForTheCodeAndDoesNotListen()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api);
        io.Answer("http://127.0.0.1:8080/callback?code=" + Code);

        Assert.Equal(0, io.Run("login", "--no-browser"));
        await api.StopAsync();

        Assert.Equal(
            [
                "Open this URL in a browser and log in:",
                "https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth?client_id=" + AppKey,
                "Paste the `code` from the address bar after logging in (or the whole URL) and press Enter.",
            ],
            io.OutLines[..3]);
        Assert.Equal([("code or URL: ", true)], io.Prompts);
        Assert.Null(io.LastServer);
        Assert.Empty(io.BrowserUrls);
        Assert.Contains(Code, Assert.Single(api.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABusyPortFallsBackToPastingTheCode()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            await using LoopbackHttpServer api = Api(Session);
            using var io = new ScriptedCliIo(AllFromEnvironment, api) { BindPort = port };
            io.Answer(Code);

            Assert.Equal(0, io.Run("--port", port.ToString(CultureInfo.InvariantCulture)));
            await api.StopAsync();

            Assert.Equal(
                "Cannot listen on 127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture)
                    + " (address already in use); paste the code instead.",
                io.ErrorLines[0]);
            Assert.Equal("Your browser shows the TradeSmart login page; log in there.", io.OutLines[0]);
            Assert.Equal(
                "Paste the `code` from the address bar after logging in (or the whole URL) and press Enter.",
                io.OutLines[1]);
            Assert.DoesNotContain(io.OutLines, line => line.StartsWith("Waiting", StringComparison.Ordinal));
            Assert.Equal([("code or URL: ", true)], io.Prompts);
            Assert.Single(api.Requests);
        }
        finally
        {
            other.Stop();
        }
    }

    [Fact]
    public async Task ABusyPortWithoutABrowserShowsTheUrlThenAsks()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            await using LoopbackHttpServer api = Api(Session);
            using var io = new ScriptedCliIo(AllFromEnvironment, api) { BindPort = port, BrowserOpens = false };
            io.Answer(Code);

            Assert.Equal(0, io.Run());
            await api.StopAsync();

            Assert.Equal("Open this URL in a browser and log in:", io.OutLines[0]);
        }
        finally
        {
            other.Stop();
        }
    }

    [Fact]
    public async Task ATimeoutFallsBackToPastingTheCode()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { CallbackWait = TimeSpan.FromMilliseconds(100) };
        io.Answer("?code=" + Code);

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.Equal(
            "No redirect received in time. If no browser opened, run `" + Prog + " login --no-browser`.",
            io.ErrorLines[0]);
        Assert.Equal("Waiting up to 0 s for the redirect to http://127.0.0.1:8080/callback ...", io.OutLines[1]);
        Assert.Equal([("code or URL: ", true)], io.Prompts);
        Assert.Contains(Code, Assert.Single(api.Requests).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://127.0.0.1:8080/callback?state=x")]
    [InlineData(null)]
    public async Task NoCodeFailsWithExitCode1AndSendsNothing(string? pasted)
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api);
        io.Answer(pasted);

        Assert.Equal(1, io.Run("--no-browser"));
        await api.StopAsync();

        Assert.Equal(["No authorisation code received; run `" + Prog + " login` again."], io.ErrorLines);
        Assert.Empty(api.Requests);
        Assert.False(File.Exists(io.TokenFile));
    }

    [Fact]
    public async Task AListenHostOtherThanLoopbackWarnsOnceAndKeepsTheLoopbackRedirect()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("--listen-host", "0.0.0.0", "--port", "8181"));
        await api.StopAsync();

        Assert.Equal(
            [
                "Warning: listening on 0.0.0.0:8181. Anyone who can reach that address can deliver a login code; use"
                + " --listen-host only inside a container whose port is published to 127.0.0.1 (for example -p"
                + " 127.0.0.1:8181:8181). The account check still refuses a token issued to another account.",
            ],
            io.ErrorLines);
        Assert.Equal(IPAddress.Any, io.BoundHost);
        Assert.Equal(8181, io.RequestedPort);
        Assert.Contains("Waiting up to 120 s for the redirect to http://127.0.0.1:8181/callback ...", io.OutLines);
    }

    [Fact]
    public async Task AnExplicitDefaultListenHostIsBoundWithoutAWarning()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("--listen-host", "127.0.0.1"));
        await api.StopAsync();

        Assert.Empty(io.ErrorText);
        Assert.Equal(IPAddress.Loopback, io.BoundHost);
    }

    [Fact]
    public async Task AnotherLoopbackListenHostIsBoundWithoutAWarning()
    {
        // Linux routes all of 127.0.0.0/8 to the loopback interface; other systems may have only 127.0.0.1.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux binds every 127.x address");
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("--listen-host", "127.0.0.2"));
        await api.StopAsync();

        Assert.Empty(io.ErrorText);
        Assert.Equal(IPAddress.Parse("127.0.0.2"), io.BoundHost);
        Assert.Equal(200, (await io.RedirectReply!).Status);
        Assert.Contains("Waiting up to 120 s for the redirect to http://127.0.0.1:8080/callback ...", io.OutLines);
    }

    // ---- login: the exchange and the account check -----------------------------------------------------

    [Fact]
    public async Task ARefusedCodeFailsWithExitCode1AndSavesNothing()
    {
        await using LoopbackHttpServer api = Api("{\"stat\":\"Not_Ok\",\"emsg\":\"Invalid code\"}");
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(1, io.Run());
        await api.StopAsync();

        Assert.Equal(["Login failed: GenAcsTok failed: Invalid code" + Note(api)], io.ErrorLines);
        Assert.Single(api.Requests);
        Assert.False(File.Exists(io.TokenFile));
    }

    [Fact]
    public async Task TheCodeIsExchangedOnceAndNeverRetried()
    {
        await using var api = new LoopbackHttpServer(_ => ServerAction.ResetAfterBody);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(1, io.Run());
        await api.StopAsync();

        Assert.Single(api.Requests);
        string error = Assert.Single(io.ErrorLines);
        Assert.StartsWith("Login failed: GenAcsTok outcome unknown", error, StringComparison.Ordinal);
        Assert.False(File.Exists(io.TokenFile));
    }

    [Theory]
    [InlineData("\"uid\":\"OTHER1\",\"actid\":\"SYNTH01\"", "OTHER1")]
    [InlineData("\"uid\":\"SYNTH01\",\"actid\":\"OTHER2\"", "OTHER2")]
    [InlineData("\"actid\":\"OTHER3\"", "OTHER3")]
    public async Task ATokenOfAnotherAccountIsNotSaved(string ids, string account)
    {
        await using LoopbackHttpServer api = Api("{\"stat\":\"Ok\",\"access_token\":\"" + Token + "\"," + ids + "}");
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_CLIENT_ID"] = ClientId }, api)
        { RedirectCode = Code };
        io.Answer(AppKey, SecretKey);

        Assert.Equal(1, io.Run());
        await api.StopAsync();

        Assert.Equal(["This login belongs to account " + account + ", not SYNTH01 - nothing was saved."], io.ErrorLines);
        Assert.False(File.Exists(io.TokenFile));
        Assert.False(File.Exists(io.KeysFile));
    }

    [Fact]
    public async Task AnAccountDifferingOnlyInCaseIsSavedAsTheServerSpellsIt()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(AppKey, SecretKey);

        Assert.Equal(0, io.Run("--client-id", "synth01"));
        await api.StopAsync();

        Assert.Equal(ClientId, TokenFile.Read(io.TokenFile, io.Clock, io.Platform)!.ClientId);
        Assert.Equal([ClientId], KeyFile.ClientIds(io.KeysFile, io.Platform));
        Assert.Contains("Logged in as Synthetic User (SYNTH01).", io.OutLines);
    }

    [Fact]
    public async Task ATokenWithoutAccountIdsIsSavedUnderTheTypedClientId()
    {
        await using LoopbackHttpServer api = Api("{\"stat\":\"Ok\",\"access_token\":\"" + Token + "\"}");
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("--client-id", "Synth01"));
        await api.StopAsync();

        Assert.Equal("Synth01", TokenFile.Read(io.TokenFile, io.Clock, io.Platform)!.ClientId);
        Assert.Contains("Logged in as Synth01 (Synth01).", io.OutLines);
    }

    [Fact]
    public async Task AnUnwritableTokenFileFailsWithExitCode1()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };
        Directory.CreateDirectory(Path.Join(io.TokenFile, "in-the-way"));

        Assert.Equal(1, io.Run());
        await api.StopAsync();

        string error = Assert.Single(io.ErrorLines);
        Assert.StartsWith("Logged in, but the token could not be saved to " + io.TokenFile + " (", error, StringComparison.Ordinal);
        Assert.EndsWith(
            "). Choose another file with --token-file PATH and run `" + Prog
                + " login` again (the login code is single-use).",
            error,
            StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(io.TokenFile)!));
    }

    [Fact]
    public async Task ANonDefaultTokenFilePrintsTheShellHintsAndIsMadeAbsolute()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };
        string expected = Path.Join(io.Env.CurrentDirectory, "sub", "tok.json");

        Assert.Equal(0, io.Run("--token-file", Path.Join("sub", "tok.json")));
        await api.StopAsync();

        Assert.True(File.Exists(expected));
        string[] lines = io.OutLines;
        int saved = Array.IndexOf(lines, "Saved to " + expected
            + ". For TradeSmart.FromEnv() to use this file, set TRADESMART_TOKEN_FILE in the environment of your scripts:");
        Assert.True(saved > 0, string.Join("\n", lines));
        string[] hints = [.. Login.EnvHints(expected, io.Platform).Select(hint => "  " + hint)];
        Assert.Equal(hints, lines[(saved + 1)..(saved + 1 + hints.Length)]);
        string note = Login.PowerShellOnly(expected, io.Platform) ? " (PowerShell)" : string.Empty;
        Assert.Equal(
            "Remove the saved login with `" + Prog + " logout --token-file " + Login.CommandArg(expected, io.Platform)
                + "`" + note + ".",
            lines[saved + 1 + hints.Length]);
    }

    [Fact]
    public void AHomeTokenFileIsExpandedAndMadeAbsolute()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, io.Run("token-path", "--token-file", "~/x/tok.json"));

        Assert.Equal([Path.Join(io.Env.HomeFolder, "x", "tok.json")], io.OutLines);
    }

    // ---- login: settings, prompts and saved keys --------------------------------------------------------

    [Fact]
    public async Task MissingSettingsArePromptedTheKeysWithoutEchoAndTypedKeysAreSavedAfterTheToken()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(" SYNTH01 ", AppKey, SecretKey);

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.Equal([("Client id: ", true), ("App key: ", false), ("Secret key: ", false)], io.Prompts);
        string[] lines = io.OutLines;
        Assert.Equal("No TradeSmart account yet? Open one at " + SignupLink.Url("cli"), lines[0]);
        Assert.Single(lines, line => line.Contains("signup", StringComparison.Ordinal));
        Assert.Contains("utm_source=DotNetSDK", lines[0], StringComparison.Ordinal);
        Assert.Contains("utm_content=cli", lines[0], StringComparison.Ordinal);
        Assert.Equal(
            [
                "Saved the App Key and Secret key for SYNTH01 to " + io.KeysFile
                + " (readable only by you, not encrypted); the next login uses them.",
                "Forget them with `" + Prog + " logout --forget-keys --client-id SYNTH01`.",
            ],
            lines[^2..]);
        SavedKeys? keys = KeyFile.Read(io.KeysFile, ClientId, io.Platform);
        Assert.Equal(AppKey, keys?.AppKey);
        Assert.Equal(SecretKey, keys?.SecretKey?.Reveal());
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task AFolderOthersCanWriteToIsWarnedAboutOnceAndLeftAlone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(ClientId, AppKey, SecretKey);
        string folder = Path.GetDirectoryName(io.TokenFile)!;
        const UnixFileMode Open = (UnixFileMode)0b111_111_111;
        File.SetUnixFileMode(folder, Open);

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.Equal(
            [
                "Warning: group or others can write to the folder 'login': other users of this computer could replace"
                + " the saved files; restrict it with chmod 700.",
            ],
            io.ErrorLines);
        Assert.Equal(Open, File.GetUnixFileMode(folder));
        Assert.True(File.Exists(io.TokenFile));
        Assert.True(File.Exists(io.KeysFile));
    }

    [Fact]
    public async Task TheSignupLinkIsNotShownToAReturningUser()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        TokenFiles.WriteLogin(io.TokenFile, "2026-11-09T09:00:00+05:30", "2026-11-10T06:00:00+05:30");
        io.Answer(ClientId, AppKey, SecretKey);

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.DoesNotContain(io.OutLines, line => line.Contains("signup", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSignupLinkIsShownOnlyWhenTheClientIdIsAskedFor()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.DoesNotContain(io.OutLines, line => line.Contains("signup", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FlagsWinOverTheEnvironmentAndTheAppKeyOptionIsSavedButNotAnEnvironmentSecret()
    {
        await using LoopbackHttpServer api = Api(Session);
        var env = new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = "OTHER9",
            ["TRADESMART_APP_KEY"] = "env-app",
            ["TRADESMART_SECRET_KEY"] = SecretKey,
        };
        using var io = new ScriptedCliIo(env, api) { RedirectCode = Code };

        Assert.Equal(0, io.Run("--client-id", ClientId, "--app-key", AppKey));
        await api.StopAsync();

        Assert.Contains(Checksum.Compute(AppKey, SecretKey, Code), Assert.Single(api.Requests).Body, StringComparison.Ordinal);
        Assert.Contains(
            "Saved the App Key for SYNTH01 to " + io.KeysFile + " (readable only by you, not encrypted); the next login uses them.",
            io.OutLines);
        SavedKeys? keys = KeyFile.Read(io.KeysFile, ClientId, io.Platform);
        Assert.Equal(AppKey, keys?.AppKey);
        Assert.Null(keys?.SecretKey);
    }

    [Fact]
    public async Task NoSaveKeysLogsInWithoutSaving()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(AppKey, SecretKey);

        Assert.Equal(0, io.Run("--client-id", ClientId, "--no-save-keys"));
        await api.StopAsync();

        Assert.True(File.Exists(io.TokenFile));
        Assert.False(File.Exists(io.KeysFile));
        Assert.DoesNotContain(io.OutLines, line => line.StartsWith("Saved the", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SavedKeysAreUsedWithoutPromptingAndNotSavedAgain()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);
        byte[] before = File.ReadAllBytes(io.KeysFile);

        Assert.Equal(0, io.Run("--client-id", "synth01"));
        await api.StopAsync();

        Assert.Empty(io.Prompts);
        Assert.Equal("Using the App Key and Secret key saved for synth01 in " + io.KeysFile + ".", io.OutLines[0]);
        Assert.Contains(Checksum.Compute(AppKey, SecretKey, Code), Assert.Single(api.Requests).Body, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(io.KeysFile));
        Assert.DoesNotContain(io.OutLines, line => line.StartsWith("Saved the", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheEnvironmentWinsOverSavedKeysAndAPartialEntryPromptsForTheMissingKey()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_APP_KEY"] = AppKey }, api)
        { RedirectCode = Code };
        KeyFile.Save(io.KeysFile, ClientId, "saved-app", null, io.Platform);
        KeyFile.Save(io.KeysFile, "OTHER", "o", "p", io.Platform);
        io.Answer(SecretKey);

        Assert.Equal(0, io.Run("--client-id", ClientId));
        await api.StopAsync();

        Assert.Equal([("Secret key: ", false)], io.Prompts);
        Assert.Contains(Checksum.Compute(AppKey, SecretKey, Code), Assert.Single(api.Requests).Body, StringComparison.Ordinal);
        Assert.DoesNotContain(io.OutLines, line => line.StartsWith("Using the", StringComparison.Ordinal));
        SavedKeys? keys = KeyFile.Read(io.KeysFile, ClientId, io.Platform);
        Assert.Equal("saved-app", keys?.AppKey);
        Assert.Equal(SecretKey, keys?.SecretKey?.Reveal());
        Assert.Equal(["OTHER", ClientId], KeyFile.ClientIds(io.KeysFile, io.Platform));
    }

    [Fact]
    public async Task ASavedSecretAloneIsNamedInTheUsingLine()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        KeyFile.Save(io.KeysFile, ClientId, null, SecretKey, io.Platform);
        io.Answer(AppKey);

        Assert.Equal(0, io.Run("--client-id", ClientId));
        await api.StopAsync();

        Assert.Equal([("App key: ", false)], io.Prompts);
        Assert.Equal("Using the Secret key saved for SYNTH01 in " + io.KeysFile + ".", io.OutLines[0]);
        Assert.Contains(
            "Saved the App Key for SYNTH01 to " + io.KeysFile + " (readable only by you, not encrypted); the next login uses them.",
            io.OutLines);
    }

    [Fact]
    public async Task AFailedLoginWithSavedKeysSaysHowToForgetThemAndKeepsTheEntry()
    {
        await using LoopbackHttpServer api = Api("{\"stat\":\"Not_Ok\",\"emsg\":\"Invalid checksum\"}");
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);

        Assert.Equal(1, io.Run("--client-id", ClientId));
        await api.StopAsync();

        Assert.Equal(
            [
                "Login failed: GenAcsTok failed: Invalid checksum" + Note(api),
                "The keys saved for SYNTH01 in " + io.KeysFile + " were used. If they are wrong or were changed on the"
                + " API Dashboard, forget them with `" + Prog + " logout --forget-keys --client-id SYNTH01` and log in"
                + " again.",
            ],
            io.ErrorLines);
        Assert.Single(api.Requests);
        Assert.NotNull(KeyFile.Read(io.KeysFile, ClientId, io.Platform));
    }

    [Fact]
    public async Task NoCodeWithSavedKeysAlsoGivesTheHint()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api);
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);
        io.Answer((string?)null);

        Assert.Equal(1, io.Run("--client-id", ClientId, "--no-browser"));
        await api.StopAsync();

        Assert.Equal(2, io.ErrorLines.Length);
        Assert.StartsWith("The keys saved for SYNTH01 in ", io.ErrorLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedLoginWithTypedKeysHasNoSavedKeysHint()
    {
        await using LoopbackHttpServer api = Api("{\"stat\":\"Not_Ok\",\"emsg\":\"Invalid checksum\"}");
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(AppKey, SecretKey);

        Assert.Equal(1, io.Run("--client-id", ClientId));
        await api.StopAsync();

        Assert.Equal(["Login failed: GenAcsTok failed: Invalid checksum" + Note(api)], io.ErrorLines);
        Assert.False(File.Exists(io.KeysFile));
    }

    [Fact]
    public async Task AnUnusableKeysFileRefusesTheLoginBeforeAnyRequest()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        TokenFiles.WriteText(io.KeysFile, "{not json");

        Assert.Equal(2, io.Run("--client-id", ClientId));
        await api.StopAsync();

        Assert.Equal(
            [
                "Cannot log in with saved keys: the saved keys at " + io.KeysFile + " are not valid JSON. Remove that"
                + " file with `" + Prog + " logout --forget-keys` (it removes every saved key there and the saved"
                + " login), or set TRADESMART_APP_KEY and TRADESMART_SECRET_KEY.",
            ],
            io.ErrorLines);
        Assert.Empty(api.Requests);
        Assert.Equal(0, io.ClientsCreated);
        Assert.Equal("{not json", File.ReadAllText(io.KeysFile));
    }

    [Fact]
    public async Task AnUnusableKeysFileIsNotReadWhenBothKeysComeFromTheEnvironment()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };
        TokenFiles.WriteText(io.KeysFile, "{not json");

        Assert.Equal(0, io.Run());
        await api.StopAsync();

        Assert.Equal("{not json", File.ReadAllText(io.KeysFile));
    }

    [Fact]
    public async Task KeysThatCannotBeSavedOnlyWarn()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(
            new Dictionary<string, string?> { ["TRADESMART_SECRET_KEY"] = SecretKey }, api)
        { RedirectCode = Code };
        Directory.CreateDirectory(io.KeysFile);

        Assert.Equal(0, io.Run("--client-id", ClientId, "--app-key", AppKey));
        await api.StopAsync();

        Assert.True(File.Exists(io.TokenFile));
        string warning = Assert.Single(io.ErrorLines);
        Assert.StartsWith("The keys could not be saved: the saved keys at " + io.KeysFile, warning, StringComparison.Ordinal);
        Assert.EndsWith("; the next login asks for them again.", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeysAreNotSavedWhenTheLoginFails()
    {
        await using LoopbackHttpServer api = Api("{\"stat\":\"Not_Ok\",\"emsg\":\"x\"}");
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(ClientId, AppKey, SecretKey);

        Assert.Equal(1, io.Run());
        await api.StopAsync();

        Assert.False(File.Exists(io.KeysFile));
    }

    [Fact]
    public async Task ACustomTokenFileKeepsTheKeysBesideIt()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        io.Answer(AppKey, SecretKey);
        string custom = Path.Join(io.Env.Root, "custom", "tok.json");

        Assert.Equal(0, io.Run("--client-id", ClientId, "--token-file", custom));
        await api.StopAsync();

        string keys = Path.Join(io.Env.Root, "custom", "credentials.json");
        Assert.NotNull(KeyFile.Read(keys, ClientId, io.Platform));
        Assert.False(File.Exists(io.KeysFile));
        Assert.Contains(
            "Forget them with `" + Prog + " logout --token-file " + Login.CommandArg(custom, io.Platform)
                + " --forget-keys --client-id SYNTH01`.",
            io.OutLines);
    }

    [Theory]
    [InlineData(0, "No client id given: pass --client-id or set TRADESMART_CLIENT_ID.")]
    [InlineData(1, "No app key given: pass --app-key or set TRADESMART_APP_KEY.")]
    [InlineData(2, "No secret key given: set TRADESMART_SECRET_KEY.")]
    public void TheEndOfInputAtAPromptIsAUsageError(int answered, string message)
    {
        using var io = new ScriptedCliIo();
        io.Answer([.. new[] { ClientId, AppKey, SecretKey }.Take(answered), null]);

        Assert.Equal(2, io.Run());

        Assert.Equal([message], io.ErrorLines);
        Assert.Equal(0, io.ClientsCreated);
    }

    [Theory]
    [InlineData(0, "The client id must not be empty.")]
    [InlineData(1, "The app key must not be empty.")]
    [InlineData(2, "The secret key must not be empty.")]
    public void AnEmptyAnswerIsAUsageError(int blank, string message)
    {
        using var io = new ScriptedCliIo();
        string[] answers = [ClientId, AppKey, SecretKey];
        answers[blank] = " \t";
        io.Answer(answers);

        Assert.Equal(2, io.Run());

        Assert.Equal([message], io.ErrorLines);
    }

    [Fact]
    public void AnEmptyClientIdOptionIsAUsageError()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(2, io.Run("--client-id="));

        Assert.Equal(["The client id must not be empty."], io.ErrorLines);
        Assert.Empty(io.Prompts);
    }

    [Fact]
    public void AnInterruptedPromptIsCancelledWithExitCode1()
    {
        using var io = new ScriptedCliIo();
        io.AnswerThrows(new OperationCanceledException());

        Assert.Equal(1, io.Run());

        Assert.Equal(["Cancelled."], io.ErrorLines);
    }

    [Fact]
    public async Task AnInterruptedWaitForTheRedirectIsCancelled()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var cancel = new CancellationTokenSource();
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { CancellationOverride = cancel.Token, OnBrowser = cancel.Cancel };

        Assert.Equal(1, io.Run());
        await api.StopAsync();

        Assert.Equal(["Cancelled."], io.ErrorLines);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public void AnAppKeyThatIsNotValidTextIsAConfigurationError()
    {
        using var io = new ScriptedCliIo(new Dictionary<string, string?> { ["TRADESMART_SECRET_KEY"] = SecretKey });

        Assert.Equal(2, io.Run("--client-id", ClientId, "--app-key", "app\uD800", "--no-browser"));

        Assert.Equal(["app_key must be valid text (a lone surrogate was found)"], io.ErrorLines);
        Assert.Empty(io.Prompts);
    }

    [Fact]
    public async Task ASecretThatIsNotValidTextIsAConfigurationErrorAndSendsNothing()
    {
        await using LoopbackHttpServer api = Api(Session);
        var env = new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = ClientId,
            ["TRADESMART_APP_KEY"] = AppKey,
            ["TRADESMART_SECRET_KEY"] = "secret\uD800",
        };
        using var io = new ScriptedCliIo(env, api);
        io.Answer(Code);

        Assert.Equal(2, io.Run("--no-browser"));
        await api.StopAsync();

        Assert.Equal(
            ["app_key, secret_key and code must be valid text (a lone surrogate was found)"], io.ErrorLines);
        Assert.Empty(api.Requests);
        Assert.False(File.Exists(io.TokenFile));
    }

    [Fact]
    public void AnUnexpectedFailureShowsOnlyItsType()
    {
        using var io = new ScriptedCliIo(AllFromEnvironment) { BrowserFailure = new InvalidOperationException("v=" + Code) };

        Assert.Equal(1, io.Run());

        Assert.Equal(["Unexpected error: InvalidOperationException"], io.ErrorLines);
    }

    [Fact]
    public async Task NoOutputLineEverHoldsTheTokenSecretChecksumOrCode()
    {
        string checksum = Checksum.Compute(AppKey, SecretKey, Code);
        List<string> output = [];

        await using (LoopbackHttpServer api = Api(Session))
        {
            using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
            io.Answer(ClientId, AppKey, SecretKey);
            Assert.Equal(0, io.Run());
            await api.StopAsync();
            output.Add(io.OutText + io.ErrorText);
        }

        await using (LoopbackHttpServer api = Api("{\"stat\":\"Not_Ok\",\"emsg\":\"Invalid code\"}"))
        {
            using var io = new ScriptedCliIo(null, api);
            KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);
            io.Answer("http://127.0.0.1:8080/callback?code=" + Code);
            Assert.Equal(1, io.Run("--client-id", ClientId, "--no-browser"));
            await api.StopAsync();
            output.Add(io.OutText + io.ErrorText);
        }

        await using (LoopbackHttpServer api = Api(
            "{\"stat\":\"Ok\",\"access_token\":\"" + Token + "\",\"uid\":\"OTHER1\"}"))
        {
            using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };
            Assert.Equal(1, io.Run());
            await api.StopAsync();
            output.Add(io.OutText + io.ErrorText);
        }

        foreach (string text in output)
        {
            foreach (string secret in (string[])[Token, SecretKey, checksum, Code])
            {
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            }
        }
    }

    // ---- links to another environment's keys -------------------------------------------------------------

    [Fact]
    public async Task AKeysFileLinkedToAnotherEnvironmentRefusesTheLoginBeforeAnyRequest()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(AllFromEnvironment, api) { RedirectCode = Code };
        string target = Path.Join(io.Env.Root, "uat-credentials.json");
        TokenFiles.WriteText(target, "{\"version\": 1, \"clients\": {}}");
        if (!TryLink(io.KeysFile, target))
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        Assert.Equal(2, io.Run());
        await api.StopAsync();

        Assert.Equal(
            [
                "Cannot use the saved keys: " + io.KeysFile + " is a link to another environment's saved keys"
                + " (uat-credentials.json); remove the link (each environment keeps its own keys).",
            ],
            io.ErrorLines);
        Assert.Empty(api.Requests);
        Assert.Equal(0, io.ClientsCreated);
        Assert.False(File.Exists(io.TokenFile));
    }

    [Fact]
    public void AChainOfLinksEndingInAnotherEnvironmentsKeysIsRefused()
    {
        using var io = new ScriptedCliIo(AllFromEnvironment);
        string target = Path.Join(io.Env.Root, "Paper-Credentials.json");
        string middle = Path.Join(io.Env.Root, "middle.json");
        if (!TryLink(middle, target) || !TryLink(io.KeysFile, middle))
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        Assert.Equal(2, io.Run());

        Assert.Contains("(Paper-Credentials.json)", Assert.Single(io.ErrorLines), StringComparison.Ordinal);
    }

    [Fact]
    public void ARelativeLinkWhoseDotDotCrossesAFolderLinkIsResolvedAsTheSystemDoes()
    {
        // root/view -> root/real/sub (a folder link). root/view/credentials.json (that is, real/sub/credentials.json)
        // -> "../x/credentials.json", which the system opens as real/x/credentials.json, itself a link to
        // real/uat-credentials.json. Joined lexically, "../x" would name root/x (nothing there) and miss the refusal.
        string root = Path.Join(Path.GetTempPath(), "ts-realpath-" + Guid.NewGuid().ToString("N"));
        try
        {
            string real = Path.Join(root, "real");
            Directory.CreateDirectory(Path.Join(real, "sub"));
            Directory.CreateDirectory(Path.Join(real, "x"));
            TokenFiles.WriteText(Path.Join(real, "uat-credentials.json"), "{\"version\": 1, \"clients\": {}}");
            string view = Path.Join(root, "view");
            try
            {
                Directory.CreateSymbolicLink(view, Path.Join(real, "sub"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("symbolic links cannot be created here");
            }

            string keys = Path.Join(view, KeyFile.FileName);
            if (!TryLink(keys, Path.Join("..", "x", KeyFile.FileName))
                || !TryLink(Path.Join(real, "x", KeyFile.FileName), Path.Join("..", "uat-credentials.json")))
            {
                Assert.Skip("symbolic links cannot be created here");
            }

            Assert.Contains("(uat-credentials.json)", Login.OtherEnvironmentKeys(keys), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AKeysFileLinkedToAnotherCredentialsJsonIsUsed()
    {
        await using LoopbackHttpServer api = Api(Session);
        using var io = new ScriptedCliIo(null, api) { RedirectCode = Code };
        string target = Path.Join(io.Env.Root, "shared", "credentials.json");
        KeyFile.Save(target, ClientId, AppKey, SecretKey, io.Platform);
        if (!TryLink(io.KeysFile, target))
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        Assert.Equal(0, io.Run("--client-id", ClientId));
        await api.StopAsync();

        Assert.Empty(io.Prompts);
    }

    [Fact]
    public void ForgettingOneIdThroughALinkToAnotherEnvironmentIsRefused()
    {
        using var io = new ScriptedCliIo();
        string target = Path.Join(io.Env.Root, "uat-credentials.json");
        KeyFile.Save(target, ClientId, AppKey, SecretKey, io.Platform);
        byte[] before = File.ReadAllBytes(target);
        if (!TryLink(io.KeysFile, target))
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        Assert.Equal(1, io.Run("logout", "--forget-keys", "--client-id", ClientId));

        Assert.Equal(
            "Cannot forget the keys of SYNTH01: " + io.KeysFile + " is a link to another environment's saved keys"
                + " (uat-credentials.json); remove the link (each environment keeps its own keys).",
            Assert.Single(io.ErrorLines));
        Assert.Equal(before, File.ReadAllBytes(target));
    }

    // ---- token-path and logout ----------------------------------------------------------------------------

    [Fact]
    public void TokenPathPrintsTheTokenFileInUse()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, io.Run("token-path"));

        Assert.Equal([io.TokenFile], io.OutLines);
        Assert.Empty(io.ErrorText);
    }

    [Fact]
    public void TokenPathMakesARelativeOptionAbsolute()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, io.Run("token-path", "--token-file", "rel.json"));

        Assert.Equal([Path.Join(io.Env.CurrentDirectory, "rel.json")], io.OutLines);
    }

    [Fact]
    public void ATokenFileOptionTheFileSystemRefusesIsAUsageError()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(2, io.Run("token-path", "--token-file", "bad\0name"));

        Assert.Equal(["--token-file is not a valid path; give the token file's path"], io.ErrorLines);
    }

    [Fact]
    public void AnUnknownHomeFolderIsAUsageError()
    {
        using var io = new ScriptedCliIo(new Dictionary<string, string?>
        {
            ["TRADESMART_TOKEN_FILE"] = null,
            ["HOME"] = null,
            ["USERPROFILE"] = null,
            ["XDG_CONFIG_HOME"] = null,
            ["APPDATA"] = null,
        });

        Assert.Equal(2, io.Run("logout"));

        Assert.StartsWith("cannot find the home folder", Assert.Single(io.ErrorLines), StringComparison.Ordinal);
    }

    [Fact]
    public void LogoutRemovesTheTokenAndKeepsTheSavedKeys()
    {
        using var io = new ScriptedCliIo();
        TokenFiles.WriteLogin(io.TokenFile, "2026-11-09T09:00:00+05:30", "2026-11-10T06:00:00+05:30");
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);

        Assert.Equal(0, io.Run("logout"));

        Assert.Equal(["Removed the saved login at " + io.TokenFile + "."], io.OutLines);
        Assert.False(File.Exists(io.TokenFile));
        Assert.True(File.Exists(io.KeysFile));
    }

    [Fact]
    public void LogoutWithoutASavedLoginSaysSo()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, io.Run("logout"));

        Assert.Equal(["No saved login at " + io.TokenFile + "."], io.OutLines);
    }

    [Fact]
    public void LogoutFailsWithExitCode1WhenTheTokenFileIsAFolder()
    {
        using var io = new ScriptedCliIo();
        Directory.CreateDirectory(io.TokenFile);

        Assert.Equal(1, io.Run("logout"));

        Assert.Equal(
            ["Could not remove the saved login at " + io.TokenFile + " (is a folder, not a file)."], io.ErrorLines);
        Assert.True(Directory.Exists(io.TokenFile));
    }

    [Fact]
    public void ForgetKeysForOneClientIdKeepsTheOthers()
    {
        using var io = new ScriptedCliIo();
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);
        KeyFile.Save(io.KeysFile, "OTHER", "o", "p", io.Platform);

        Assert.Equal(0, io.Run("logout", "--forget-keys", "--client-id", " synth01 "));

        Assert.Equal(
            ["No saved login at " + io.TokenFile + ".", "Forgot the saved keys for synth01 in " + io.KeysFile + "."],
            io.OutLines);
        Assert.Equal(["OTHER"], KeyFile.ClientIds(io.KeysFile, io.Platform));
    }

    [Fact]
    public void ForgetKeysForAClientIdWithoutKeysSaysSo()
    {
        using var io = new ScriptedCliIo();
        KeyFile.Save(io.KeysFile, "OTHER", "o", "p", io.Platform);

        Assert.Equal(0, io.Run("logout", "--forget-keys", "--client-id", ClientId));

        Assert.Equal("No saved keys for SYNTH01 in " + io.KeysFile + ".", io.OutLines[1]);
    }

    [Fact]
    public void ForgetKeysWithoutAClientIdRemovesTheWholeFileNamingTheIds()
    {
        using var io = new ScriptedCliIo();
        KeyFile.Save(io.KeysFile, "ZED", "z", null, io.Platform);
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);

        Assert.Equal(0, io.Run("logout", "--forget-keys"));

        Assert.Equal(
            "Forgot the saved keys of every client id (SYNTH01, ZED): removed " + io.KeysFile + ".", io.OutLines[1]);
        Assert.False(File.Exists(io.KeysFile));
    }

    [Fact]
    public void ForgetKeysWithoutSavedKeysSaysSo()
    {
        using var io = new ScriptedCliIo();

        Assert.Equal(0, io.Run("logout", "--forget-keys"));

        Assert.Equal("No saved keys at " + io.KeysFile + ".", io.OutLines[1]);
    }

    [Fact]
    public void ForgetKeysRemovesAnUnusableFileWithoutShowingIt()
    {
        using var io = new ScriptedCliIo();
        TokenFiles.WriteText(io.KeysFile, "{\"secret\": \"" + SecretKey + "\"");

        Assert.Equal(0, io.Run("logout", "--forget-keys"));

        Assert.Equal("Removed the unreadable saved keys file " + io.KeysFile + ".", io.OutLines[1]);
        Assert.DoesNotContain(SecretKey, io.OutText + io.ErrorText, StringComparison.Ordinal);
        Assert.False(File.Exists(io.KeysFile));
    }

    [Fact]
    public void ForgetKeysForOneIdInAnUnusableFileFailsWithExitCode1()
    {
        using var io = new ScriptedCliIo();
        TokenFiles.WriteText(io.KeysFile, "[]");

        Assert.Equal(1, io.Run("logout", "--forget-keys", "--client-id", ClientId));

        Assert.Equal(
            [
                "Cannot forget the keys of SYNTH01: the saved keys at " + io.KeysFile + " are not a saved-keys file of"
                + " this SDK. Run `" + Prog + " logout --forget-keys` (without --client-id) to remove the whole file.",
            ],
            io.ErrorLines);
        Assert.Equal("[]", File.ReadAllText(io.KeysFile));
    }

    [Fact]
    public void ForgetKeysFollowsTheTokenFileOption()
    {
        using var io = new ScriptedCliIo();
        string custom = Path.Join(io.Env.Root, "custom", "tok.json");
        string keys = Path.Join(io.Env.Root, "custom", "credentials.json");
        KeyFile.Save(keys, ClientId, AppKey, SecretKey, io.Platform);
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);

        Assert.Equal(0, io.Run("logout", "--token-file", custom, "--forget-keys"));

        Assert.False(File.Exists(keys));
        Assert.True(File.Exists(io.KeysFile));
    }

    [Fact]
    public void ForgetKeysReportsAFolderInTheWay()
    {
        using var io = new ScriptedCliIo();
        Directory.CreateDirectory(io.KeysFile);

        Assert.Equal(1, io.Run("logout", "--forget-keys"));

        Assert.Equal(
            ["Could not remove the saved keys at " + io.KeysFile + " (is a folder, not a file)."], io.ErrorLines);
    }

    [Fact]
    public void ABlankClientIdIsRefusedAndNothingIsRemoved()
    {
        using var io = new ScriptedCliIo();
        TokenFiles.WriteLogin(io.TokenFile, "2026-11-09T09:00:00+05:30", "2026-11-10T06:00:00+05:30");
        KeyFile.Save(io.KeysFile, ClientId, AppKey, SecretKey, io.Platform);

        Assert.Equal(2, io.Run("logout", "--forget-keys", "--client-id", " "));
        Assert.Equal(2, io.Run("logout", "--client-id", ClientId));

        Assert.True(File.Exists(io.TokenFile));
        Assert.True(File.Exists(io.KeysFile));
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    /// <summary>The environment note a refusal from <paramref name="api"/> ends with (contract §4.2).</summary>
    private static string Note(LoopbackHttpServer api) =>
        " (this client: production, " + api.BaseUri.Host + ":" + api.BaseUri.Port.ToString(CultureInfo.InvariantCulture) + ")";

    private static LoopbackHttpServer Api(string body) =>
        new(_ => ServerAction.Respond, responder: _ => RawHttp.Response(200, "OK", body, "application/json"));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "the condition never held");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Whether the server closes (or resets) <paramref name="client"/> within <paramref name="wait"/>.</summary>
    private static async Task<bool> ClosedByServerAsync(TcpClient client, TimeSpan wait)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timer.CancelAfter(wait);
        byte[] sink = new byte[256];
        try
        {
            while (await client.GetStream().ReadAsync(sink, timer.Token) > 0)
            {
            }

            return true;
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>Sends the start of a request one byte every 100 ms until <paramref name="cancellationToken"/> fires.</summary>
    private static async Task DripAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] text = Encoding.ASCII.GetBytes("GET /callback?code=" + new string('x', 200));
        foreach (byte b in text)
        {
            await stream.WriteAsync(new[] { b }, cancellationToken);
            await Task.Delay(100, cancellationToken);
        }
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>A reply read from the callback server: status, head and body.</summary>
internal sealed record CallbackReply(int Status, string Head, string Body);

/// <summary>Raw HTTP/1.1 over a loopback socket, so a test sees exactly what the callback server writes.</summary>
internal static class RawHttp
{
    public static Task<CallbackReply> GetAsync(int port, string target, IPAddress? host = null) =>
        SendAsync(port, "GET " + target + " HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", host);

    public static async Task<CallbackReply> SendAsync(int port, string request, IPAddress? host = null)
    {
        using var client = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await client.ConnectAsync(host ?? IPAddress.Loopback, port, timeout.Token);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), timeout.Token);
        using var buffer = new MemoryStream();
        try
        {
            await stream.CopyToAsync(buffer, timeout.Token);
        }
        catch (IOException)
        {
            // A reset after the reply (an oversized request the server stopped reading): keep what arrived.
        }

        string text = Encoding.UTF8.GetString(buffer.ToArray());
        int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        string head = split < 0 ? text : text[..split];
        string body = split < 0 ? string.Empty : text[(split + 4)..];
        int status = head.Length >= 12 ? int.Parse(head.AsSpan(9, 3), CultureInfo.InvariantCulture) : 0;
        return new CallbackReply(status, head, body);
    }

    public static string Response(int status, string reason, string body, string type) =>
        "HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture) + " " + reason + "\r\nContent-Type: " + type
        + "\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body).ToString(CultureInfo.InvariantCulture)
        + "\r\n\r\n" + body;
}

/// <summary>
/// The login command's surroundings for a test: an isolated environment, captured output, scripted prompt answers, a
/// browser that can deliver the redirect to the callback server, a fake clock, and clients pointed at a loopback API
/// server. The callback server binds a free port unless <see cref="BindPort"/> names one.
/// </summary>
internal sealed class ScriptedCliIo : CliIo, IDisposable
{
    /// <summary>When every clock starts: 2026-11-10 09:15:30 IST.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 10, 3, 45, 30, TimeSpan.Zero);

    private readonly StringWriter _out = new() { NewLine = "\n" };
    private readonly StringWriter _err = new() { NewLine = "\n" };
    private readonly Queue<Func<string?>> _answers = new();
    private readonly LoopbackHttpServer? _api;

    public ScriptedCliIo(
        IReadOnlyDictionary<string, string?>? variables = null, LoopbackHttpServer? api = null, Platform? platform = null)
    {
        Env = TestEnvironment.Create(variables, platform);
        _api = api;
    }

    public TestEnvironment Env { get; }

    public FakeClock Clock { get; } = new(Start);

    public override IEnvironment Environment => Env;

    public override TextWriter Out => _out;

    public override TextWriter Error => _err;

    public override TimeProvider TimeProvider => Clock;

    public override TimeSpan CallbackTimeout => CallbackWait;

    public override CancellationToken Cancellation => CancellationOverride;

    public TimeSpan CallbackWait { get; init; } = TimeSpan.FromSeconds(120);

    public CancellationToken CancellationOverride { get; init; }

    /// <summary>The token file of the environment (<c>TRADESMART_TOKEN_FILE</c>).</summary>
    public string TokenFile => Env.Get("TRADESMART_TOKEN_FILE")!;

    /// <summary>The saved keys beside <see cref="TokenFile"/>.</summary>
    public string KeysFile => Path.Join(Path.GetDirectoryName(TokenFile), "credentials.json");

    /// <summary>The default sandbox token file: beside the production default file, whatever <c>TRADESMART_TOKEN_FILE</c> says.</summary>
    public string SandboxTokenFile =>
        global::TradeSmartOnline.Sdk.Core.Auth.TokenFile.ResolvePath(Env, TradeSmartEnvironment.Sandbox);

    /// <summary>The saved sandbox keys beside <see cref="SandboxTokenFile"/>.</summary>
    public string SandboxKeysFile => Path.Join(Path.GetDirectoryName(SandboxTokenFile), "sandbox-credentials.json");

    /// <summary>The environment of the configuration of the last client the command built.</summary>
    public TradeSmartEnvironment? LastClientEnvironment { get; private set; }

    public string OutText => _out.ToString();

    public string ErrorText => _err.ToString();

    public string[] OutLines => Lines(OutText);

    public string[] ErrorLines => Lines(ErrorText);

    public List<(string Question, bool Echo)> Prompts { get; } = [];

    /// <summary>Whether the browser opens (<see cref="OpenBrowser"/>'s answer).</summary>
    public bool BrowserOpens { get; init; } = true;

    /// <summary>When set, opening the browser delivers <c>GET /callback?code=</c> this code to the callback server.</summary>
    public string? RedirectCode { get; init; }

    /// <summary>Called when the browser is opened.</summary>
    public Action? OnBrowser { get; init; }

    /// <summary>Thrown when the browser is opened.</summary>
    public Exception? BrowserFailure { get; init; }

    public Task<CallbackReply>? RedirectReply { get; private set; }

    public List<Uri> BrowserUrls { get; } = [];

    public int? BindPort { get; init; }

    public IPAddress? BoundHost { get; private set; }

    public int? RequestedPort { get; private set; }

    public CallbackServer? LastServer { get; private set; }

    public int ClientsCreated { get; private set; }

    public int Run(params string[] argv) => Cli.Run(argv, this);

    public void Answer(params string?[] answers)
    {
        foreach (string? answer in answers)
        {
            _answers.Enqueue(() => answer);
        }
    }

    public void AnswerThrows(Exception error) => _answers.Enqueue(() => throw error);

    public override string? Prompt(string question, bool echo)
    {
        Prompts.Add((question, echo));
        return _answers.Count > 0
            ? _answers.Dequeue()()
            : throw new InvalidOperationException("unexpected prompt: " + question);
    }

    public override bool OpenBrowser(Uri url)
    {
        BrowserUrls.Add(url);
        OnBrowser?.Invoke();
        if (BrowserFailure is not null)
        {
            throw BrowserFailure;
        }

        if (RedirectCode is not null && LastServer is not null)
        {
            int port = LastServer.Port;
            IPAddress host = LastServer.Address.Equals(IPAddress.Any) ? IPAddress.Loopback : LastServer.Address;
            RedirectReply = Task.Run(() => RawHttp.GetAsync(port, "/callback?code=" + RedirectCode, host));
        }

        return BrowserOpens;
    }

    public override CallbackServer StartCallbackServer(IPAddress host, int port)
    {
        BoundHost = host;
        RequestedPort = port;
        LastServer = CallbackServer.Start(host, BindPort ?? 0);
        return LastServer;
    }

    public override TradeSmart CreateClient(string clientId, TradeSmartOptions options)
    {
        ClientsCreated++;
        string baseUrl = _api is null ? "http://127.0.0.1:9" : _api.BaseUri.AbsoluteUri;
        var config = new ClientConfig
        {
            BaseUrl = LoopbackGuard.CheckedUri(baseUrl).AbsoluteUri,
            ConnectTimeout = 5,
            ReadTimeout = 10,
            Environment = options.Config?.Environment,
        };
        TradeSmart client = new(clientId, options with { Config = config }, null, Env, Clock, new AdvancingSleeper(Clock));
        LastClientEnvironment = client.Environment;
        return client;
    }

    public void Dispose()
    {
        LastServer?.Dispose();
        Env.Dispose();
    }

    private static string[] Lines(string text) =>
        text.Length == 0 ? [] : text.TrimEnd('\n').Split('\n');
}

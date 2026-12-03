using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Conformance;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// <c>Instruments</c> and <c>DownloadInstruments</c> (contract §8): the real download transport against a loopback
/// server (one GET on its own connection, no redirect followed, never retried), the cache folder and the sidecar, the
/// folder choices, the error mapping and the parsed rows; the blocking and the async form alike.
/// </summary>
public sealed class InstrumentsTests
{
    private const string SdkToken = "tradesmart-dotnet/2.2.0";
    private const string Content = "Exchange,Token,TradingSymbol,\nNSE,22,ACC-EQ,\nNSE,1594,INFY-EQ,\n";

    /// <summary>The harness clock: 2026-11-30 15:00 IST; the last daily refresh was 07:00 IST (01:30 UTC) today.</summary>
    private static readonly DateTimeOffset Now = ClientHarness.Start;

    public enum Form
    {
        Blocking,
        Async,
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ADownloadWritesTheFileAndTheSidecarIntoTheWindowsCacheFolder(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ => Zip("200 OK", "Last-Modified: Mon, 30 Nov 2026 01:30:00 GMT"));
        using var harness = new ClientHarness(Now, TestEnvironment.Create(null, Platform.Windows));
        string path;
        using (TradeSmart client = Client(harness, server))
        {
            path = await DownloadAsync(client, form, Exchange.NSE);
        }

        await server.StopAsync();
        string folder = Path.Combine(harness.Environment.Get("LOCALAPPDATA")!, "tradesmart", "Cache");
        Assert.Equal(Path.Combine(folder, "NSE_symbols.txt"), path);
        Assert.Equal(Content, File.ReadAllText(path));
        Assert.Equal(new DateTime(2026, 11, 30, 1, 30, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(path));
        Assert.Equal("2026-11-30T09:30:00+00:00", File.ReadAllText(path + ".checked"));
        Assert.Equal(["NSE_symbols.txt", "NSE_symbols.txt.checked"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        ReceivedRequest request = Assert.Single(server.Requests);
        Assert.Equal("GET /NSE_symbols.txt.zip HTTP/1.1", request.RequestLine);
        Assert.Equal([SdkToken], request.HeaderValues("User-Agent"));
        Assert.Empty(request.HeaderValues("Authorization"));
        Assert.Empty(request.HeaderValues("If-Modified-Since"));
        Assert.Equal(1, server.ConnectionCount);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ARedirectIsNotFollowed(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => request.Path == "/NSE_symbols.txt.zip"
                ? "HTTP/1.1 302 Found\r\nLocation: /moved.zip\r\nContent-Length: 0\r\n\r\n"
                : Zip("200 OK"));
        using var harness = new ClientHarness(Now);
        ResponseParseException error;
        using (TradeSmart client = Client(harness, server))
        {
            error = await Assert.ThrowsAsync<ResponseParseException>(() => DownloadAsync(client, form, Exchange.NSE));
        }

        await server.StopAsync();
        Assert.Equal(302, error.HttpStatus);
        Assert.Equal("script_master", error.Endpoint);
        Assert.Contains("redirect", error.Message, StringComparison.Ordinal);
        Assert.Equal(["/NSE_symbols.txt.zip"], server.Requests.Select(r => r.Path));
        Assert.False(File.Exists(Path.Combine(ScriptMasterFreshnessVectorsTests.DefaultFolder(harness.Environment), "NSE_symbols.txt")));
    }

    [Theory]
    [InlineData(Form.Blocking, "503 Service Unavailable", typeof(ServerException))]
    [InlineData(Form.Async, "503 Service Unavailable", typeof(ServerException))]
    [InlineData(Form.Blocking, "429 Too Many Requests", typeof(RateLimitException))]
    [InlineData(Form.Async, "404 Not Found", typeof(NotFoundException))]
    [InlineData(Form.Blocking, "401 Unauthorized", typeof(AuthenticationException))]
    [InlineData(Form.Async, "400 Bad Request", typeof(ApiException))]
    public async Task AFailedDownloadIsOneRequestNotRetried(Form form, string status, Type expected)
    {
        string body = "{\"emsg\":\"no\",\"access_token\":\"synthetic-secret\"}" + new string('x', 900);
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ => Text(status, body));
        using var harness = new ClientHarness(Now);
        Exception error;
        using (TradeSmart client = Client(harness, server))
        {
            error = await Assert.ThrowsAnyAsync<TradeSmartException>(() => DownloadAsync(client, form, Exchange.NSE));
        }

        await server.StopAsync();
        Assert.IsType(expected, error);
        var api = (ApiException)error;
        Assert.Equal("script_master", api.Endpoint);
        string raw = Assert.IsType<string>(api.Raw);
        Assert.True(raw.Length <= 500, $"raw is {raw.Length} characters");
        Assert.DoesNotContain("synthetic-secret", raw, StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking, 304, "script master download returned HTTP 304, not a zip file")]
    [InlineData(Form.Async, 304, "script master download returned HTTP 304, not a zip file")]
    [InlineData(Form.Blocking, 204, "script master download returned HTTP 204, not a zip file")]
    [InlineData(Form.Async, 307, "script master download was redirected (HTTP 307); redirects are never followed")]
    public async Task ANon200AnswerToAFullDownloadIsAParseError(Form form, int status, string message)
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(ScriptedReply.Binary(status, []));
        using TradeSmart client = harness.Create();

        ResponseParseException error =
            await Assert.ThrowsAsync<ResponseParseException>(() => DownloadAsync(client, form, Exchange.NSE));

        Assert.Equal(message, error.Message);
        Assert.Equal(status, error.HttpStatus);
        Assert.Equal(1, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AConnectionResetIsANetworkErrorAfterOneRequest(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.ResetAfterBody);
        using var harness = new ClientHarness(Now);
        using (TradeSmart client = Client(harness, server))
        {
            await Assert.ThrowsAsync<NetworkException>(() => DownloadAsync(client, form, Exchange.NSE));
        }

        await server.StopAsync();
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ASecondCallWithinTheRecheckWindowSendsNothing(Form form)
    {
        // Last-Modified two days ago: the file is older than today's refresh, so only the sidecar keeps it.
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => request.HeaderValues("If-Modified-Since").Count > 0
                ? "HTTP/1.1 304 Not Modified\r\n\r\n"
                : Zip("200 OK", "Last-Modified: Sat, 28 Nov 2026 01:30:00 GMT"));
        using var harness = new ClientHarness(Now);
        using (TradeSmart client = Client(harness, server))
        {
            string first = await DownloadAsync(client, form, Exchange.NSE);
            harness.Clock.Advance(TimeSpan.FromMinutes(14));
            string second = await DownloadAsync(client, form, Exchange.NSE);
            Assert.Equal(first, second);
            Assert.Single(server.Requests);

            harness.Clock.Advance(TimeSpan.FromMinutes(1));
            string third = await DownloadAsync(client, form, Exchange.NSE);
            Assert.Equal(first, third);
            Assert.Equal("2026-11-30T09:45:00+00:00", File.ReadAllText(third + ".checked"));
            Assert.Equal(new DateTime(2026, 11, 28, 1, 30, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(third));
        }

        await server.StopAsync();
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(["Sat, 28 Nov 2026 01:30:00 GMT"], server.Requests[1].HeaderValues("If-Modified-Since"));
        Assert.Equal(2, server.ConnectionCount);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ConcurrentCallersOfAStaleFileShareOneDownload(Form form)
    {
        // The answer waits 500 ms, so every caller finds the file stale while the first download runs.
        string response = Zip("200 OK", "Last-Modified: Mon, 30 Nov 2026 01:30:00 GMT");
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ =>
            {
                Thread.Sleep(500);
                return response;
            });
        using var harness = new ClientHarness(Now);
        string[] paths;
        IReadOnlyList<IReadOnlyDictionary<string, string>>[] rows;
        using (TradeSmart client = Client(harness, server))
        {
            Task<string>[] downloads = [.. Enumerable.Range(0, 4).Select(_ => DownloadAsync(client, form, Exchange.NSE))];
            Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>[] reads =
                [.. Enumerable.Range(0, 4).Select(_ => InstrumentsAsync(client, form, Exchange.NSE))];
            paths = await Task.WhenAll(downloads);
            rows = await Task.WhenAll(reads);
        }

        await server.StopAsync();
        Assert.Single(server.Requests);
        Assert.Single(paths.Distinct());
        Assert.All(rows, list => Assert.Equal(2, list.Count));
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task InstrumentsReturnsTheParsedRowsAndReusesTheFile(Form form)
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, "Mon, 30 Nov 2026 01:30:00 GMT"));
        using TradeSmart client = harness.Create();

        IReadOnlyList<IReadOnlyDictionary<string, string>> rows = await InstrumentsAsync(client, form, Exchange.NSE);
        IReadOnlyList<IReadOnlyDictionary<string, string>> again = await InstrumentsAsync(client, form, "nse");

        Assert.Equal(2, rows.Count);
        Assert.Equal("ACC-EQ", rows[0]["TradingSymbol"]);
        Assert.Equal("", rows[0][""]);
        Assert.Equal(["Exchange", "Token", "TradingSymbol", ""], rows[1].Keys);
        Assert.Equal("1594", rows[1]["Token"]);
        Assert.Same(rows, again); // served from the parsed-row cache, not parsed again
        Assert.Equal(rows[1]["Token"], again[1]["Token"]);
        Assert.Equal(1, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnUnknownExchangeIsAnArgumentErrorAndSendsNothing(Form form)
    {
        using var harness = new ClientHarness(Now);
        using TradeSmart client = harness.Create();

        ArgumentException download = await Assert.ThrowsAsync<ArgumentException>(() => DownloadAsync(client, form, "XYZ"));
        ArgumentException rows = await Assert.ThrowsAsync<ArgumentException>(() => InstrumentsAsync(client, form, default));

        Assert.Contains("NSE, BSE, NFO, BFO, CDS, BCD, MCX", download.Message, StringComparison.Ordinal);
        Assert.Equal("exchange", download.ParamName);
        Assert.Equal("exchange", rows.ParamName);
        Assert.Equal(0, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AClosedClientRefusesAndSendsNothing(Form form)
    {
        using var harness = new ClientHarness(Now);
        TradeSmart client = harness.Create();
        client.Dispose();

        ConfigurationException download =
            await Assert.ThrowsAsync<ConfigurationException>(() => DownloadAsync(client, form, Exchange.NSE));
        await Assert.ThrowsAsync<ConfigurationException>(() => InstrumentsAsync(client, form, Exchange.NSE));

        Assert.Equal("client is closed; create a new client", download.Message);
        Assert.Equal(0, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task TheDestDirAndTheInstrumentsDirChooseTheFolderWithTheHomeExpanded(Form form)
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, null), 3);
        string home = harness.Environment.HomeFolder;
        var options = new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = new ClientConfig { InstrumentsDir = "~/configured" },
        };
        using TradeSmart client = harness.Create(options);

        string configured = await DownloadAsync(client, form, Exchange.NFO);
        string given = await DownloadAsync(client, form, Exchange.NFO, new DownloadInstrumentsParams { DestDir = "~/given" });
        string relative = await DownloadAsync(client, form, Exchange.NFO, new DownloadInstrumentsParams { DestDir = "rel" });

        Assert.Equal(Path.Combine(home, "configured", "NFO_symbols.txt"), configured);
        Assert.Equal(Path.Combine(home, "given", "NFO_symbols.txt"), given);
        Assert.Equal(Path.Combine(harness.Environment.CurrentDirectory, "rel", "NFO_symbols.txt"), relative);
        Assert.All([configured, given, relative], path => Assert.Equal(Content, File.ReadAllText(path)));
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ForceDownloadsAFreshFileAgain(Form form)
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, null), 2);
        using TradeSmart client = harness.Create();

        await DownloadAsync(client, form, Exchange.NSE);
        await DownloadAsync(client, form, Exchange.NSE);
        await DownloadAsync(client, form, Exchange.NSE, new DownloadInstrumentsParams { Force = true });

        Assert.Equal(2, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ALastModifiedInTheFutureStampsTheFileWithNow(Form form)
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, "Tue, 01 Dec 2026 01:30:00 GMT"));
        using TradeSmart client = harness.Create();

        string path = await DownloadAsync(client, form, Exchange.NSE);

        Assert.Equal(Now.UtcDateTime, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void AFileRemovedBeforeItIsReadIsDownloadedOnceMore()
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, null), 2);
        using TradeSmart client = harness.Create();
        int reads = 0;

        string result = client.ScriptMaster.WithFile(
            Exchange.NSE,
            path =>
            {
                if (++reads == 1)
                {
                    File.Delete(path);
                    throw new FileNotFoundException("gone");
                }

                return File.ReadAllText(path);
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(Content, result);
        Assert.Equal(2, reads);
        Assert.Equal(2, harness.Transport.Count);
    }

    [Fact]
    public async Task AFileRemovedTwiceIsAParseError()
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, null), 2);
        using TradeSmart client = harness.Create();

        ResponseParseException error = await Assert.ThrowsAsync<ResponseParseException>(() => client.ScriptMaster.WithFileAsync<string>(
            Exchange.NSE,
            path =>
            {
                File.Delete(path);
                throw new FileNotFoundException("gone");
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "script master file NSE_symbols.txt was removed before it could be read; download the instruments again",
            error.Message);
        Assert.Equal(2, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task TheRowIndexIsParsedOncePerFileVersion(Form form)
    {
        using var harness = new ClientHarness(Now);
        harness.Transport.Reply(Binary(Content, null));
        using TradeSmart client = harness.Create();

        RowCache.Index first = form == Form.Blocking
            ? client.ScriptMaster.Index(Exchange.NSE, TestContext.Current.CancellationToken)
            : await client.ScriptMaster.IndexAsync(Exchange.NSE, TestContext.Current.CancellationToken);
        RowCache.Index second = client.ScriptMaster.Index(Exchange.NSE, TestContext.Current.CancellationToken);

        Assert.Same(first, second);
        Assert.Equal("22", first.InstrumentRow(" acc-eq ")!["Token"]);
        Assert.Equal(1, harness.Transport.Count);
    }

    private static TradeSmart Client(ClientHarness harness, LoopbackHttpServer server) =>
        harness.CreateWithRealTransport(new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = new ClientConfig
            {
                BaseUrl = server.BaseUri.ToString(),
                ScriptMasterBaseUrl = server.BaseUri.ToString(),
                ReadTimeout = 10,
            },
        });

    private static Task<string> DownloadAsync(
        TradeSmart client, Form form, Exchange exchange, DownloadInstrumentsParams? parameters = null) =>
        form == Form.Blocking
            ? Task.Run(() => client.DownloadInstruments(exchange, parameters), TestContext.Current.CancellationToken)
            : client.DownloadInstrumentsAsync(exchange, parameters, TestContext.Current.CancellationToken);

    private static Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> InstrumentsAsync(
        TradeSmart client, Form form, Exchange exchange) =>
        form == Form.Blocking
            ? Task.Run(() => client.Instruments(exchange), TestContext.Current.CancellationToken)
            : client.InstrumentsAsync(exchange, TestContext.Current.CancellationToken);

    private static ScriptedReply Binary(string text, string? lastModified) => ScriptedReply.Binary(
        200,
        ZipFiles.Of(("NSE_symbols.txt", text)),
        lastModified is null ? null : new Dictionary<string, string> { ["Last-Modified"] = lastModified });

    /// <summary>A raw HTTP response carrying a zip of <see cref="Content"/>.</summary>
    private static string Zip(string status, params string[] headers)
    {
        byte[] zip = ZipFiles.Of(("NSE_symbols.txt", Content));
        return Raw(status, zip, headers);
    }

    private static string Text(string status, string body) => Raw(status, Encoding.UTF8.GetBytes(body));

    private static string Raw(string status, byte[] body, params string[] headers)
    {
        var text = new StringBuilder("HTTP/1.1 ").Append(status).Append("\r\n");
        foreach (string header in headers)
        {
            text.Append(header).Append("\r\n");
        }

        text.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n\r\n");
        return text.Append(Encoding.Latin1.GetString(body)).ToString();
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// <see cref="ClientConfig.MaxResponseBytes"/> on the real transport against a loopback server: a body longer than the
/// limit is abandoned while it is read (an announced <c>Content-Length</c> over it before any body byte), a read fails
/// with <see cref="NetworkException"/> and is not retried, a write's outcome is unknown, and a script-master zip over it
/// saves nothing. A body of exactly the limit is accepted. Blocking and async alike.
/// </summary>
public sealed class ResponseLimitTests
{
    private const int Limit = 1024;

    // Under the handler's 2 s drain time (SocketsHttpHandler.MaxResponseDrainTime), which a drain of a held body waits out.
    private static readonly TimeSpan DrainBound = TimeSpan.FromSeconds(1.9);

    public enum Form
    {
        Send,
        SendAsync,
    }

    public static TheoryData<Form, bool, bool> FormsWritesAndModes()
    {
        var data = new TheoryData<Form, bool, bool>();
        foreach (Form form in (Form[])[Form.Send, Form.SendAsync])
        {
            foreach ((bool stateChanging, bool idle) in ((bool, bool)[])[(false, false), (true, false), (false, true)])
            {
                data.Add(form, stateChanging, idle);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FormsWritesAndModes))]
    public async Task AChunkedBodyLongerThanTheLimitIsAbandonedWhileItIsRead(Form form, bool stateChanging, bool idle)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Respond, responder: _ => Chunked(new string('x', Limit + 1)));
        using var transport = new HandlerTransport(Config());

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "Limits"), Options(stateChanging, idle)));
        transport.Dispose();
        await server.StopAsync();

        Assert.True(failure.SendStarted);
        AssertTooLarge(failure, stateChanging);
    }

    [Theory]
    [MemberData(nameof(FormsWritesAndModes))]
    public async Task AnAnnouncedLengthOverTheLimitIsRefusedBeforeTheBodyArrives(Form form, bool stateChanging, bool idle)
    {
        // The headers promise 1 MiB and nothing more comes: without the check the read would wait for the read timeout.
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.RespondAndHold,
            responder: _ => "HTTP/1.1 200 OK\r\nContent-Length: 1048576\r\n\r\n{");
        using var transport = new HandlerTransport(Config() with { ReadTimeout = 30 });
        var clock = Stopwatch.StartNew();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "Limits"), Options(stateChanging, idle)));
        TimeSpan elapsed = clock.Elapsed;
        transport.Dispose();
        await server.StopAsync();

        AssertTooLarge(failure, stateChanging);
        Assert.True(elapsed < TimeSpan.FromSeconds(15), $"took {elapsed}");
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ABodyDroppedPastTheLimitFreesItsConnectionAtOnce(Form form)
    {
        // One connection only. The first reply passes the limit and the server then holds its connection open; the
        // order sent next must get a connection at once rather than wait while the dropped body is drained.
        await using var server = new LoopbackHttpServer(
            request => request.Path == "/Limits" ? ServerAction.RespondAndHold : ServerAction.Answer,
            responder: _ => "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n"
                + (Limit + 100).ToString("x", CultureInfo.InvariantCulture) + "\r\n" + new string('x', Limit + 100));
        using var transport = new HandlerTransport(Config() with { MaxConnections = 1, MaxKeepaliveConnections = 1 });
        // Started before the first call: a drain would begin inside it (when its failure drops the reply), so with the
        // clock already running the order's total covers the whole drain.
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "Limits"), Options(stateChanging: false, idle: false)));
        TimeSpan? sentAfter = null;
        var order = new SendOptions(true, () => sentAfter = clock.Elapsed);

        RawResponse response = await SendAsync(transport, form, Post(server, "PlaceOrder"), order);
        TimeSpan total = clock.Elapsed;
        transport.Dispose();
        await server.StopAsync();

        // A drain of the dropped body holds the only connection for the handler's full drain time (2 s: the server
        // never sends the rest), and the clock started before the drain did, so with a drain the total is at least 2 s.
        // The bound sits just under that, which leaves both calls on loopback (tens of milliseconds) more than 1.8 s of
        // headroom on a busy machine; HandlerFactoryTests pins the drain size at 0.
        Assert.Equal(200, response.Status);
        Assert.NotNull(sentAfter);
        Assert.True(total < DrainBound, $"the dropped reply and the order took {total}");
        Assert.True(total - sentAfter.Value < DrainBound, $"the order waited {total - sentAfter.Value} after it was handed over");
    }

    [Theory]
    [MemberData(nameof(FormsWritesAndModes))]
    public async Task ABodyOfExactlyTheLimitIsAccepted(Form form, bool stateChanging, bool idle)
    {
        string body = "{\"stat\":\"Ok\",\"x\":\"" + new string('y', Limit - 20) + "\"}";
        Assert.Equal(Limit, body.Length);
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => request.Path == "/Chunked" ? Chunked(body) : Sized(body));
        using var transport = new HandlerTransport(Config());

        RawResponse sized = await SendAsync(transport, form, Post(server, "Sized"), Options(stateChanging, idle));
        RawResponse chunked = await SendAsync(transport, form, Post(server, "Chunked"), Options(stateChanging, idle));
        transport.Dispose();
        await server.StopAsync();

        Assert.Equal(body, sized.BodyText);
        Assert.Equal(body, chunked.BodyText);
        Assert.Equal(Limit, chunked.BodyBytes.Length);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AReadOverTheLimitFailsWithANetworkErrorAndIsNotRetried(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Respond, responder: _ => Sized(new string('x', Limit + 1)));
        using var harness = new ClientHarness();
        NetworkException error;
        using (TradeSmart client = Client(harness, server))
        {
            error = await Assert.ThrowsAsync<NetworkException>(() => Call(client, form, "Limits", stateChanging: false));
        }

        await server.StopAsync();
        Assert.Equal("Limits: the response body exceeded max_response_bytes (1024 bytes); not retried", error.Message);
        Assert.Single(server.Requests);
        Assert.Empty(harness.Sleeper!.Waits);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AWriteOverTheLimitHasAnUnknownOutcome(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Respond, responder: _ => Sized(new string('x', Limit + 1)));
        using var harness = new ClientHarness();
        OrderStatusUnknownException error;
        using (TradeSmart client = Client(harness, server))
        {
            error = await Assert.ThrowsAsync<OrderStatusUnknownException>(
                () => Call(client, form, "PlaceOrder", stateChanging: true));
        }

        await server.StopAsync();
        Assert.StartsWith(
            "PlaceOrder: order status unknown: the response body exceeded max_response_bytes (1024 bytes) after the"
                + " request may have been sent; check ",
            error.Message,
            StringComparison.Ordinal);
        Assert.Single(server.Requests);
        Assert.Single(harness.OutcomeWarnings);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AScriptMasterZipOverTheLimitSavesNothing(Form form)
    {
        byte[] zip = ZipFiles.Of(("NSE_symbols.txt", "Exchange,Token,TradingSymbol\n" + new string('9', 4 * Limit) + "\n"));
        Assert.True(zip.Length > 64);
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ => "HTTP/1.1 200 OK\r\nContent-Length: " + zip.Length.ToString(CultureInfo.InvariantCulture)
                + "\r\n\r\n" + Encoding.Latin1.GetString(zip));
        using var harness = new ClientHarness();
        string folder = Path.Combine(Path.GetTempPath(), "ts-limit-" + Guid.NewGuid().ToString("N"));
        NetworkException error;
        try
        {
            using (TradeSmart client = Client(harness, server, maxResponseBytes: 64))
            {
                var parameters = new DownloadInstrumentsParams { DestDir = folder };
                error = await Assert.ThrowsAsync<NetworkException>(() => form == Form.Send
                    ? Task.Run(() => client.DownloadInstruments(Exchange.NSE, parameters), TestContext.Current.CancellationToken)
                    : client.DownloadInstrumentsAsync(Exchange.NSE, parameters, TestContext.Current.CancellationToken));
            }

            await server.StopAsync();
            Assert.Equal("script_master: the response body exceeded max_response_bytes (64 bytes); not retried", error.Message);
            Assert.Single(server.Requests);
            Assert.True(!Directory.Exists(folder) || Directory.GetFiles(folder).Length == 0);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static void AssertTooLarge(TransportFailure failure, bool stateChanging)
    {
        TradeSmartException error = failure.ToException(stateChanging, "Limits");
        if (stateChanging)
        {
            Assert.IsType<OrderStatusUnknownException>(error);
            Assert.Contains("the response body exceeded max_response_bytes (1024 bytes)", error.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.IsType<NetworkException>(error);
            Assert.Equal("Limits: the response body exceeded max_response_bytes (1024 bytes); not retried", error.Message);
        }
    }

    private static ClientConfig Config() =>
        new ClientConfig { ConnectTimeout = 5, ReadTimeout = 10, MaxResponseBytes = Limit }.Validate();

    private static TradeSmart Client(ClientHarness harness, LoopbackHttpServer server, int maxResponseBytes = Limit) =>
        harness.CreateWithRealTransport(new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = new ClientConfig
            {
                BaseUrl = server.BaseUri.ToString(),
                ScriptMasterBaseUrl = server.BaseUri.ToString(),
                ReadTimeout = 10,
                MaxResponseBytes = maxResponseBytes,
            },
        });

    private static Task<object?> Call(TradeSmart client, Form form, string endpoint, bool stateChanging)
    {
        var parameters = new RequestParams { StateChanging = stateChanging };
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        return form == Form.Send
            ? Task.Run(() => client.Request(endpoint, payload, parameters), TestContext.Current.CancellationToken)
            : client.RequestAsync(endpoint, payload, parameters, TestContext.Current.CancellationToken);
    }

    private static SendOptions Options(bool stateChanging, bool idle) => new(stateChanging, () => { }, IdleBodyTimeout: idle);

    private static PreparedRequest Post(LoopbackHttpServer server, string endpoint) =>
        new(
            server.UriFor("/" + endpoint),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = "Bearer synthetic-token-0001" },
            Encoding.UTF8.GetBytes("jData={\"uid\":\"TEST1\"}"));

    private static Task<RawResponse> SendAsync(HandlerTransport transport, Form form, PreparedRequest request, SendOptions options) =>
        form == Form.Send
            ? Task.Run(() => transport.Send(request, options, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)
            : transport.SendAsync(request, options, TestContext.Current.CancellationToken);

    private static string Sized(string body) =>
        "HTTP/1.1 200 OK\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + body;

    /// <summary>The body in chunks of at most 100 bytes, so no length is announced.</summary>
    private static string Chunked(string body)
    {
        var text = new StringBuilder("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n");
        for (int start = 0; start < body.Length; start += 100)
        {
            string part = body.Substring(start, Math.Min(100, body.Length - start));
            text.Append(part.Length.ToString("x", CultureInfo.InvariantCulture)).Append("\r\n").Append(part).Append("\r\n");
        }

        return text.Append("0\r\n\r\n").ToString();
    }
}

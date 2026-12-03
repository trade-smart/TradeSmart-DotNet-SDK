using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The real transport against a scripted loopback server (contract §3.1, §3.3, §5.2): no redirects, the
/// connection permits and their pool wait, the <c>User-Agent</c>, the read deadline, the failure phases and kinds, and
/// The hidden re-send scenarios of the at-most-once proof through <see cref="HandlerTransport"/>. Every case runs through
/// <see cref="ITransport.Send"/> and <see cref="ITransport.SendAsync"/>.
/// </summary>
public sealed class HandlerTransportTests
{
    private const string Token = "Bearer synthetic-token-0001";
    private const string SdkToken = "tradesmart-dotnet/2.2.0";

    /// <summary>Allowed early wake-up of a timer measured with a stopwatch.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(50);

    public enum Form
    {
        Send,
        SendAsync,
    }

    [Theory]
    [InlineData(Form.Send, true)]
    [InlineData(Form.Send, false)]
    [InlineData(Form.SendAsync, true)]
    [InlineData(Form.SendAsync, false)]
    public async Task AResponseComesBackAsReceived(Form form, bool stateChanging)
    {
        const string Body = "{\"stat\":\"Ok\",\"x\":\"é\"}";
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ => Reply("200 OK", Body, "X-Trace: a", "x-trace: b"));
        using var transport = new HandlerTransport(Config());
        var sent = new Counter();

        RawResponse response = await SendAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging, sent));
        transport.Dispose(); // closes the kept-alive connection, so the server can stop
        await server.StopAsync();

        Assert.Equal(200, response.Status);
        Assert.Equal(Body, response.BodyText);
        Assert.Equal(["a", "b"], response.Headers["X-TRACE"]);
        Assert.Equal(["a", "b"], response.Header("x-trace"));
        Assert.Empty(response.Header("Retry-After"));
        Assert.Equal(Encoding.UTF8.GetBytes(Body), response.BodyBytes.ToArray());
        Assert.Equal(1, sent.Value);
        ReceivedRequest request = Assert.Single(server.Requests);
        Assert.Equal("POST /PlaceOrder HTTP/1.1", request.RequestLine);
        Assert.Equal("jData={\"uid\":\"TEST1\"}", request.Body);
        Assert.Equal([Token], request.HeaderValues("Authorization"));
        Assert.Equal(["21"], request.HeaderValues("Content-Length"));
        Assert.Empty(request.HeaderValues("Expect"));
        Assert.Empty(request.HeaderValues("Content-Type"));
        Assert.Empty(request.HeaderValues("Transfer-Encoding"));
    }

    [Theory]
    [InlineData(Form.Send, null, SdkToken)]
    [InlineData(Form.SendAsync, null, SdkToken)]
    [InlineData(Form.Send, "MyApp/1.0", "MyApp/1.0 " + SdkToken)]
    [InlineData(Form.SendAsync, "MyApp/1.0", "MyApp/1.0 " + SdkToken)]
    [InlineData(Form.Send, "MyApp/1.0 " + SdkToken + " (desk 4)", "MyApp/1.0 " + SdkToken + " (desk 4)")]
    [InlineData(Form.SendAsync, "MyApp/1.0 " + SdkToken + " (desk 4)", "MyApp/1.0 " + SdkToken + " (desk 4)")]
    public async Task TheUserAgentCarriesTheSdkToken(Form form, string? configured, string expected)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Answer);
        ClientConfig config = configured is null ? Config() : Config() with { UserAgent = configured };
        using var transport = new HandlerTransport(config.Validate());
        PreparedRequest request = Post(server, "Limits", ("User-Agent", "spoofed/0.0"));

        await SendAsync(transport, form, request, Options(stateChanging: false, new Counter()));
        transport.Dispose();
        await server.StopAsync();

        Assert.Equal([expected], Assert.Single(server.Requests).HeaderValues("User-Agent"));
    }

    [Theory]
    [InlineData(Form.Send, true)]
    [InlineData(Form.Send, false)]
    [InlineData(Form.SendAsync, true)]
    [InlineData(Form.SendAsync, false)]
    public async Task ARedirectToAnotherHostComesBackAndIsNeverFollowed(Form form, bool stateChanging)
    {
        await using var other = new LoopbackHttpServer(_ => ServerAction.Answer);
        Uri target = other.UriFor("/PlaceOrder");
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ => Reply("307 Temporary Redirect", "", "Location: " + target.AbsoluteUri));
        using var transport = new HandlerTransport(Config());

        RawResponse response = await SendAsync(
            transport, form, Post(server, "PlaceOrder"), Options(stateChanging, new Counter()));
        transport.Dispose();
        await server.StopAsync();
        await other.StopAsync();

        Assert.Equal(307, response.Status);
        Assert.Equal([target.AbsoluteUri], response.Headers["Location"]);
        Assert.Single(server.Requests);
        Assert.Empty(other.Requests);
        Assert.Equal(0, other.ConnectionCount);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AWriteThatGetsNoConnectionPermitFailsAfterTheConnectTimeoutAndSendsNothing(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        using var transport = new HandlerTransport(
            Config() with { MaxConnections = 1, MaxKeepaliveConnections = 1, ConnectTimeout = 0.5, ReadTimeout = 20 });
        Task<RawResponse> held = transport.SendAsync(
            Post(server, "Limits"), Options(stateChanging: false, new Counter()), TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => server.Requests.Count == 1);
        var sent = new Counter();
        var clock = Stopwatch.StartNew();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent)));
        TimeSpan waited = clock.Elapsed;
        await server.StopAsync();
        await Assert.ThrowsAsync<TransportFailure>(() => held);

        Assert.Equal(FailureKind.PoolTimeout, failure.Kind);
        Assert.False(failure.SendStarted);
        Assert.True(waited >= TimeSpan.FromSeconds(0.5) - Slack, $"failed after {waited}");
        Assert.True(waited < TimeSpan.FromSeconds(10), $"failed after {waited}");
        Assert.Equal(0, sent.Value);
        Assert.Single(server.Requests);
        Assert.IsType<RequestTimeoutException>(failure.ToException(stateChanging: true, "PlaceOrder"));
    }

    [Fact]
    public void ThePoolWaitIsTheConnectTimeoutForWritesAndTheReadTimeoutForReads()
    {
        using var transport = new HandlerTransport(Config() with { ConnectTimeout = 3, ReadTimeout = 7 });

        Assert.Equal(TimeSpan.FromSeconds(3), transport.PoolWait(stateChanging: true));
        Assert.Equal(TimeSpan.FromSeconds(7), transport.PoolWait(stateChanging: false));
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AResetAfterTheBodyIsASentFailure(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.ResetAfterBody);
        using var transport = new HandlerTransport(Config());
        var sent = new Counter();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent)));
        await server.StopAsync();

        Assert.Equal(FailureKind.ConnectionReset, failure.Kind);
        Assert.True(failure.SendStarted);
        Assert.Equal(1, sent.Value);
        Assert.Single(server.Requests);
        Assert.IsType<OrderStatusUnknownException>(failure.ToException(stateChanging: true, "PlaceOrder"));
        Assert.IsType<NetworkException>(failure.ToException(stateChanging: false, "Limits"));
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ARefusedPortIsAConnectFailure(Form form)
    {
        Uri refused = RefusedUri();
        using var transport = new HandlerTransport(Config());
        var sent = new Counter();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(refused), Options(stateChanging: true, sent)));

        Assert.Equal(FailureKind.ConnectError, failure.Kind);
        Assert.False(failure.SendStarted);
        Assert.Equal(1, sent.Value);
        Assert.IsType<NetworkException>(failure.ToException(stateChanging: true, "PlaceOrder"));
    }

    /// <summary>
    /// A listener whose accept queue is full drops the next connection attempt (Linux, as in the Docker test run), so
    /// the handler's own connect timeout fires. Windows and macOS answer such an attempt with a reset (a connect error),
    /// so the case is skipped there.
    /// </summary>
    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AConnectionThatIsNeverAcceptedIsAConnectTimeout(Form form)
    {
        Assert.SkipUnless(
            OperatingSystem.IsLinux(),
            "needs Linux, which silently drops a connection attempt on a full accept queue (others reset it)");
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(0);
        var endPoint = (IPEndPoint)listener.LocalEndPoint!;
        List<Socket> fillers = FillAcceptQueue(endPoint);
        try
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            using var transport = new HandlerTransport(Config() with { ConnectTimeout = 0.3, ReadTimeout = 10 });
            Uri uri = LoopbackGuard.CheckedUri(
                $"http://127.0.0.1:{endPoint.Port.ToString(CultureInfo.InvariantCulture)}/PlaceOrder");
            var clock = Stopwatch.StartNew();

            TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
                () => SendAsync(transport, form, Post(uri), Options(stateChanging: true, new Counter())));

            Assert.Equal(FailureKind.ConnectTimeout, failure.Kind);
            Assert.False(failure.SendStarted);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"failed after {clock.Elapsed}");
            Assert.IsType<RequestTimeoutException>(failure.ToException(stateChanging: true, "PlaceOrder"));
        }
        finally
        {
            fillers.ForEach(socket => socket.Dispose());
        }
    }

    [Theory]
    [InlineData(Form.Send, true)]
    [InlineData(Form.Send, false)]
    [InlineData(Form.SendAsync, true)]
    [InlineData(Form.SendAsync, false)]
    public async Task AServerThatNeverAnswersIsAReadTimeoutAfterTheReadTimeout(Form form, bool stateChanging)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        using var transport = new HandlerTransport(Config() with { ReadTimeout = 0.5 });
        var clock = Stopwatch.StartNew();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging, new Counter())));
        TimeSpan waited = clock.Elapsed;
        await server.StopAsync();

        Assert.Equal(FailureKind.ReadTimeout, failure.Kind);
        Assert.True(failure.SendStarted);
        Assert.True(waited >= TimeSpan.FromSeconds(0.5) - Slack, $"failed after {waited}");
        Assert.True(waited < TimeSpan.FromSeconds(5), $"failed after {waited}");
        TradeSmartException error = failure.ToException(stateChanging, "PlaceOrder");
        Assert.IsType(stateChanging ? typeof(OrderStatusUnknownException) : typeof(RequestTimeoutException), error);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ABodyThatStopsArrivingIsAReadTimeout(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.RespondAndHold,
            responder: _ => "HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n{\"stat\"");
        using var transport = new HandlerTransport(Config() with { ReadTimeout = 0.5 });
        var clock = Stopwatch.StartNew();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, Post(server, "Limits"), Options(stateChanging: false, new Counter())));
        TimeSpan waited = clock.Elapsed;
        await server.StopAsync();

        // Promptly on the shared handler too: the abort closes the connection instead of draining the body first (with
        // the handler's default drain of up to 2 s the blocking form took 2.5 s). The bound leaves 1.5 s for a busy
        // machine; HandlerFactoryTests pins the drain size at 0.
        Assert.Equal(FailureKind.ReadTimeout, failure.Kind);
        Assert.True(waited >= TimeSpan.FromSeconds(0.5) - Slack, $"failed after {waited}");
        Assert.True(waited < TimeSpan.FromSeconds(2.0), $"failed after {waited}");
    }

    [Theory]
    [InlineData(Form.Send, true)]
    [InlineData(Form.SendAsync, true)]
    [InlineData(Form.Send, false)]
    [InlineData(Form.SendAsync, false)]
    public async Task AnIdleTimedBodyMayTakeLongerThanTheReadTimeoutWhileItKeepsArriving(Form form, bool idle)
    {
        // 21 one-byte parts 0.1 s apart: at least 2 s in all (a delay never ends early), so the whole body always takes
        // longer than the 1.5 s read timeout, while a gap stays far below it: only a stall of 1.4 s between two parts
        // (a busy machine) could look idle. Gaps close to the timeout made this test fail under load.
        string body = "0123456789ABCDEFGHIJK";
        string text = "HTTP/1.1 200 OK\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n"
            + string.Join(LoopbackHttpServer.PartBreak, body.ToCharArray());
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.RespondInParts, responder: _ => text, partGap: TimeSpan.FromSeconds(0.1));
        using var transport = HandlerTransport.ForSingleDownload(Config() with { ReadTimeout = 1.5 });
        var request = new PreparedRequest(server.UriFor("/NSE_symbols.txt.zip"), new Dictionary<string, string>(), null);
        var options = new SendOptions(false, () => { }, IdleBodyTimeout: idle);

        if (idle)
        {
            RawResponse response = await SendAsync(transport, form, request, options);
            Assert.Equal(Encoding.ASCII.GetBytes(body), response.BodyBytes.ToArray());
        }
        else
        {
            TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(() => SendAsync(transport, form, request, options));
            Assert.Equal(FailureKind.ReadTimeout, failure.Kind);
        }

        await server.StopAsync();
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AnIdleTimedBodyThatStopsArrivingIsAReadTimeoutAfterTheReadTimeout(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.RespondAndHold,
            responder: _ => "HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nPK");
        using var transport = HandlerTransport.ForSingleDownload(Config() with { ReadTimeout = 0.5 });
        var request = new PreparedRequest(server.UriFor("/NSE_symbols.txt.zip"), new Dictionary<string, string>(), null);
        var clock = Stopwatch.StartNew();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, request, new SendOptions(false, () => { }, IdleBodyTimeout: true)));
        TimeSpan waited = clock.Elapsed;
        await server.StopAsync();

        // Promptly: the abort closes the connection instead of draining the rest of the body first (a drain
        // takes up to 2 s more). The bound leaves 1.5 s for a busy machine.
        Assert.Equal(FailureKind.ReadTimeout, failure.Kind);
        Assert.True(waited >= TimeSpan.FromSeconds(0.5) - Slack, $"failed after {waited}");
        Assert.True(waited < TimeSpan.FromSeconds(2.0), $"failed after {waited}");
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AnIdleTimedBodyStillWaitsAtMostTheReadTimeoutForTheHeaders(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        using var transport = HandlerTransport.ForSingleDownload(Config() with { ReadTimeout = 0.5 });
        var request = new PreparedRequest(server.UriFor("/NSE_symbols.txt.zip"), new Dictionary<string, string>(), null);

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(
            () => SendAsync(transport, form, request, new SendOptions(false, () => { }, IdleBodyTimeout: true)));
        await server.StopAsync();

        Assert.Equal(FailureKind.ReadTimeout, failure.Kind);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task TheCallersCancellationDuringAnIdleTimedBodyPassesThrough(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.RespondAndHold,
            responder: _ => "HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nPK");
        // A read timeout far beyond the test: only the caller's cancellation can end the wait for the next part.
        using var transport = HandlerTransport.ForSingleDownload(Config() with { ReadTimeout = 60 });
        var request = new PreparedRequest(server.UriFor("/NSE_symbols.txt.zip"), new Dictionary<string, string>(), null);
        using var cancel = new CancellationTokenSource();
        int parts = 0;
        // Cancelled once the first part of the body (PK) is read: the call is then waiting for the next part.
        transport.BodyPartRead = () =>
        {
            Interlocked.Increment(ref parts);
            cancel.Cancel();
        };

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SendCancellableAsync(transport, form, request, new SendOptions(false, () => { }, IdleBodyTimeout: true), cancel.Token));
        await server.StopAsync();

        Assert.Equal(1, Volatile.Read(ref parts));
        Assert.Equal(cancel.Token, error.CancellationToken);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task TheCallersCancellationAfterSendingPassesThrough(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        using var transport = new HandlerTransport(Config() with { ReadTimeout = 60 });
        using var cancel = new CancellationTokenSource();
        var sent = new Counter();

        Task<RawResponse> call = SendCancellableAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent), cancel.Token);
        await WaitUntilAsync(() => server.Requests.Count == 1); // handed over and at the server: cancel now
        await cancel.CancelAsync();
        Exception error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await server.StopAsync();

        Assert.Equal(cancel.Token, ((OperationCanceledException)error).CancellationToken);
        Assert.Equal(1, sent.Value);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task TheCallersCancellationWhileWaitingForAPermitSendsNothing(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int waits = 0;
        using var transport = new HandlerTransport(
            Config() with { MaxConnections = 1, MaxKeepaliveConnections = 1, ConnectTimeout = 60, ReadTimeout = 60 })
        {
            PermitWaitStarting = () =>
            {
                if (Interlocked.Increment(ref waits) == 2)
                {
                    waiting.TrySetResult(); // the write waits for the permit the held read has
                }
            },
        };
        Task<RawResponse> held = transport.SendAsync(
            Post(server, "Limits"), Options(stateChanging: false, new Counter()), TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => server.Requests.Count == 1);
        using var cancel = new CancellationTokenSource();
        var sent = new Counter();

        Task<RawResponse> write = SendCancellableAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent), cancel.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
        await server.StopAsync();
        await Assert.ThrowsAsync<TransportFailure>(() => held);

        Assert.Equal(0, sent.Value);
        Assert.Single(server.Requests);
    }

    /// <summary>
    /// The permit race: the permit wait hands a permit to a waiter whose token was cancelled at that moment.
    /// The seam cancels right after the permit is taken; the send must stop there, before the hand-over, and give the
    /// permit back.
    /// </summary>
    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ACancellationThatWinsThePermitRaceSendsNothingAndGivesThePermitBack(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond, responder: _ => Reply("200 OK", "{\"stat\":\"Ok\"}"));
        using var cancel = new CancellationTokenSource();
        using var transport = new HandlerTransport(Config() with { MaxConnections = 1, MaxKeepaliveConnections = 1 })
        {
            PermitTaken = cancel.Cancel,
        };
        var sent = new Counter();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SendCancellableAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent), cancel.Token));
        RawResponse next = await SendAsync(transport, form, Post(server, "Limits"), Options(stateChanging: false, new Counter()));
        transport.Dispose();
        await server.StopAsync();

        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Equal(0, sent.Value);
        Assert.Equal(200, next.Status);
        Assert.Equal("/Limits", Assert.Single(server.Requests).Path);
    }

    /// <summary>The same race through the client: the order ends cancelled, with no outcome line and no request.</summary>
    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AnOrderCancelledAsItWinsAPermitEndsCancelledWithNoOutcomeLogged(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond, responder: _ => Reply("200 OK", "{\"stat\":\"Ok\",\"norenordno\":\"1\"}"));
        using var cancel = new CancellationTokenSource();
        var transport = new HandlerTransport(Config() with { BaseUrl = server.BaseUri.ToString() })
        {
            PermitTaken = cancel.Cancel,
        };
        using var harness = new ClientHarness();
        using TradeSmart client = harness.CreateOver(
            transport,
            new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = Config() with { BaseUrl = server.BaseUri.ToString() } });
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        var write = new RequestParams { StateChanging = true };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => form == Form.Send
                ? Task.Run(() => client.Request("PlaceOrder", payload, write, cancel.Token), TestContext.Current.CancellationToken)
                : client.RequestAsync("PlaceOrder", payload, write, cancel.Token));
        client.Dispose();
        await server.StopAsync();

        Assert.Empty(harness.OutcomeLines);
        Assert.Empty(harness.OutcomeWarnings);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ADisposeWhileAWriteWaitsForAPermitRefusesItAsClosedAndSendsNothing(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int waits = 0;
        var transport = new HandlerTransport(
            Config() with { MaxConnections = 1, MaxKeepaliveConnections = 1, ConnectTimeout = 60, ReadTimeout = 60 })
        {
            PermitWaitStarting = () =>
            {
                if (Interlocked.Increment(ref waits) == 2)
                {
                    waiting.TrySetResult(); // the write passed the first closed check and waits for the permit
                }
            },
        };
        Task<RawResponse> held = transport.SendAsync(
            Post(server, "Limits"), Options(stateChanging: false, new Counter()), TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => server.Requests.Count == 1);
        var sent = new Counter();
        Task<RawResponse> write = SendAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        transport.Dispose();

        var error = await Assert.ThrowsAsync<ConfigurationException>(() => write);
        await Record.ExceptionAsync(() => held);
        await server.StopAsync();
        Assert.Contains("client is closed", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, sent.Value);
        Assert.Single(server.Requests);
    }

    public static TheoryData<Form, bool> FormsAndModes() => new()
    {
        { Form.Send, false },
        { Form.SendAsync, false },
        { Form.Send, true },
        { Form.SendAsync, true },
    };

    /// <summary>Re-send scenario (a): POST 2's body is read, then its connection is reset without an answer.</summary>
    [Theory]
    [MemberData(nameof(FormsAndModes))]
    public async Task HiddenResendResetAfterBodyReachesTheServerAtMostOnce(Form form, bool fresh)
    {
        static ServerAction Script(ReceivedRequest request) =>
            request.GlobalIndex == 2 ? ServerAction.ResetAfterBody : ServerAction.Answer;

        Outcome outcome = await TwoWritesAsync(form, fresh ? WriteMode.FreshConnection : WriteMode.Pooled, Script, idleClose: null, TimeSpan.Zero);

        Assert.Equal(1, outcome.SecondCount);
        Assert.Equal(fresh ? 2 : 1, outcome.SecondConnection);
        TransportFailure failure = Assert.IsType<TransportFailure>(outcome.Error);
        Assert.True(failure.SendStarted);
        Assert.IsType<OrderStatusUnknownException>(failure.ToException(stateChanging: true, "PlaceOrder"));
    }

    /// <summary>Re-send scenario (b): the connection is closed as POST 2's request line arrives.</summary>
    [Theory]
    [MemberData(nameof(FormsAndModes))]
    public async Task HiddenResendIdleCloseRaceReachesTheServerAtMostOnce(Form form, bool fresh)
    {
        static ServerAction Script(ReceivedRequest request) =>
            request.GlobalIndex == 2 ? ServerAction.CloseAfterRequestLine : ServerAction.Answer;

        Outcome outcome = await TwoWritesAsync(form, fresh ? WriteMode.FreshConnection : WriteMode.Pooled, Script, idleClose: null, TimeSpan.Zero);

        Assert.True(outcome.SecondCount <= 1, $"POST 2 reached the server {outcome.SecondCount} times");
        TransportFailure failure = Assert.IsType<TransportFailure>(outcome.Error);
        Assert.IsType<OrderStatusUnknownException>(failure.ToException(stateChanging: true, "PlaceOrder"));
    }

    /// <summary>Re-send scenario (c): the idle pooled connection was closed by the server before POST 2.</summary>
    [Theory]
    [MemberData(nameof(FormsAndModes))]
    public async Task HiddenResendIdleCloseAfterExpirySendsOnceOnANewConnection(Form form, bool fresh)
    {
        static ServerAction Script(ReceivedRequest request) => ServerAction.Answer;

        Outcome outcome = await TwoWritesAsync(form, fresh ? WriteMode.FreshConnection : WriteMode.Pooled, Script, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

        Assert.Null(outcome.Error);
        Assert.Equal(1, outcome.SecondCount);
        Assert.Equal(2, outcome.Connections);
        Assert.Equal(2, outcome.SecondConnection);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AClosedTransportRefusesBeforeSending(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Answer);
        var transport = new HandlerTransport(Config());
        transport.Dispose();
        transport.Dispose();
        var sent = new Counter();

        ConfigurationException error = await Assert.ThrowsAsync<ConfigurationException>(
            () => SendAsync(transport, form, Post(server, "PlaceOrder"), Options(stateChanging: true, sent)));
        await server.StopAsync();

        Assert.Equal("client is closed; create a new client", error.Message);
        Assert.Equal(0, sent.Value);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(Form.Send, "X-Note", "a\r\nInjected: 1")]
    [InlineData(Form.SendAsync, "X-Note", "café")]
    [InlineData(Form.Send, "Bad Name", "v")]
    [InlineData(Form.SendAsync, "Expect", "100-continue")]
    [InlineData(Form.Send, "Content-Length", "1")]
    public async Task AHeaderThatCannotBeSentIsRefusedBeforeSending(Form form, string name, string value)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Answer);
        using var transport = new HandlerTransport(Config());
        var sent = new Counter();

        ConfigurationException error = await Assert.ThrowsAsync<ConfigurationException>(
            () => SendAsync(transport, form, Post(server, "PlaceOrder", (name, value)), Options(stateChanging: true, sent)));
        await server.StopAsync();

        Assert.StartsWith("PlaceOrder: the request could not be built (", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("; nothing was sent", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, sent.Value);
        Assert.Empty(server.Requests);
    }

    /// <summary>
    /// The write path never reads or buffers the request body: the built request holds an untaken
    /// <see cref="WriteOnceContent"/>, and only the handler takes it, once, while sending.
    /// </summary>
    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task TheWriteBodyIsTakenOnlyByTheHandlerWhileSending(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Answer);
        using var transport = new HandlerTransport(Config());
        using HttpRequestMessage message = transport.BuildMessage(
            Post(server, "PlaceOrder"), stateChanging: true, out WriteOnceContent? body);

        Assert.NotNull(body);
        Assert.Same(body, message.Content);
        Assert.False(body.Taken);
        Assert.Equal(21, body.Headers.ContentLength);
        Assert.False(body.Taken);

        using (var client = new HttpClient(HandlerFactory.CreateShared(Config())))
        {
            using HttpResponseMessage response = form == Form.Send
                ? client.Send(message, TestContext.Current.CancellationToken)
                : await client.SendAsync(message, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await server.StopAsync();
        Assert.True(body.Taken);
        Assert.Equal("jData={\"uid\":\"TEST1\"}", Assert.Single(server.Requests).Body);
    }

    [Fact]
    public void AReadBodyIsAPlainReSendableContent()
    {
        using var transport = new HandlerTransport(Config());
        var request = new PreparedRequest(
            new Uri("http://127.0.0.1:1/Limits"), new Dictionary<string, string>(), "jData={}"u8.ToArray());

        using HttpRequestMessage message = transport.BuildMessage(request, stateChanging: false, out WriteOnceContent? body);

        Assert.Null(body);
        Assert.IsType<ByteArrayContent>(message.Content);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task AStateChangingRequestAlwaysHasABody(Form form)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Answer);
        using var transport = new HandlerTransport(Config());
        var request = new PreparedRequest(server.UriFor("/PlaceOrder"), new Dictionary<string, string>(), null);

        await Assert.ThrowsAsync<ArgumentException>(
            () => SendAsync(transport, form, request, Options(stateChanging: true, new Counter())));
        await server.StopAsync();

        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ASingleDownloadIsOneGetOnItsOwnConnectionThenClosed(Form form)
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: _ => Reply("200 OK", "Exchange,Token\nNSE,22\n"));
        using var transport = HandlerTransport.ForSingleDownload(Config());
        var request = new PreparedRequest(server.UriFor("/NSE_symbols.txt.zip"), new Dictionary<string, string>(), null);

        RawResponse response = await SendAsync(transport, form, request, Options(stateChanging: false, new Counter()));
        ConfigurationException again = await Assert.ThrowsAsync<ConfigurationException>(
            () => SendAsync(transport, form, request, Options(stateChanging: false, new Counter())));
        await server.StopAsync();

        Assert.Equal("Exchange,Token\nNSE,22\n"u8.ToArray(), response.BodyBytes.ToArray());
        ReceivedRequest received = Assert.Single(server.Requests);
        Assert.Equal("GET /NSE_symbols.txt.zip HTTP/1.1", received.RequestLine);
        Assert.Equal([SdkToken], received.HeaderValues("User-Agent"));
        Assert.Equal("client is closed; create a new client", again.Message);
    }

    private static async Task<Outcome> TwoWritesAsync(
        Form form,
        WriteMode mode,
        Func<ReceivedRequest, ServerAction> script,
        TimeSpan? idleClose,
        TimeSpan pause)
    {
        Exception? error = null;
        await using var server = new LoopbackHttpServer(script, idleClose);
        using (var transport = new HandlerTransport(Config(), mode))
        {
            RawResponse first = await SendAsync(
                transport, form, Post(server, "Post1"), Options(stateChanging: true, new Counter()));
            Assert.Equal(200, first.Status);
            if (pause > TimeSpan.Zero)
            {
                await Task.Delay(pause, TestContext.Current.CancellationToken);
            }

            try
            {
                await SendAsync(transport, form, Post(server, "Post2"), Options(stateChanging: true, new Counter()));
            }
            catch (TransportFailure caught)
            {
                error = caught;
            }
        }

        await server.StopAsync();
        ReceivedRequest[] second = [.. server.Requests.Where(request => request.Path == "/Post2")];
        return new Outcome(second.Length, second.FirstOrDefault()?.ConnectionId, server.ConnectionCount, error);
    }

    private static ClientConfig Config() => new ClientConfig { ConnectTimeout = 5, ReadTimeout = 10 }.Validate();

    private static SendOptions Options(bool stateChanging, Counter sent) => new(stateChanging, sent.Increment);

    private static PreparedRequest Post(LoopbackHttpServer server, string endpoint, params (string Name, string Value)[] extra) =>
        Post(server.UriFor("/" + endpoint), extra);

    private static PreparedRequest Post(Uri uri, params (string Name, string Value)[] extra)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = Token };
        foreach ((string name, string value) in extra)
        {
            headers[name] = value;
        }

        return new PreparedRequest(uri, headers, Encoding.UTF8.GetBytes("jData={\"uid\":\"TEST1\"}"));
    }

    /// <summary>Sends through <paramref name="form"/>, cancelled only when the test run is.</summary>
    private static Task<RawResponse> SendAsync(
        HandlerTransport transport,
        Form form,
        PreparedRequest request,
        SendOptions options) =>
        SendCancellableAsync(transport, form, request, options, TestContext.Current.CancellationToken);

    /// <summary>Sends through <paramref name="form"/> with the caller's own cancellation.</summary>
    private static Task<RawResponse> SendCancellableAsync(
        HandlerTransport transport,
        Form form,
        PreparedRequest request,
        SendOptions options,
        CancellationToken cancellationToken) =>
        form == Form.Send
            ? Task.Run(() => transport.Send(request, options, cancellationToken), TestContext.Current.CancellationToken)
            : transport.SendAsync(request, options, cancellationToken);

    private static string Reply(string status, string body, params string[] headers)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        var text = new StringBuilder("HTTP/1.1 ").Append(status).Append("\r\n");
        foreach (string header in headers)
        {
            text.Append(header).Append("\r\n");
        }

        text.Append("Content-Length: ").Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n\r\n");
        return text.Append(Encoding.Latin1.GetString(bytes)).ToString();
    }

    private static Uri RefusedUri()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return LoopbackGuard.CheckedUri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/PlaceOrder");
    }

    private static List<Socket> FillAcceptQueue(IPEndPoint endPoint)
    {
        var fillers = new List<Socket>();
        for (int i = 0; i < 4; i++)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { Blocking = false };
            try
            {
                socket.Connect(endPoint);
            }
            catch (SocketException)
            {
                // In progress (non-blocking), or dropped: either way the queue fills.
            }

            fillers.Add(socket);
        }

        return fillers;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "the condition never held");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed record Outcome(int SecondCount, int? SecondConnection, int Connections, Exception? Error);

    private sealed class Counter
    {
        private int _value;

        public int Value => Volatile.Read(ref _value);

        public void Increment() => Interlocked.Increment(ref _value);
    }
}

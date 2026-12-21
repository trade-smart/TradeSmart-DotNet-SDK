using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The stream engine against a loopback WebSocket server (contract §9.1–9.6): connect and the
/// acknowledgement, the auth timeout, the handshake's <c>User-Agent</c>, messages and snapshots, heartbeats and their
/// acknowledgements, liveness, reconnect with back-off and the replay, the 1000-subscription limit, the terminal
/// errors and close. Time is a <see cref="FakeClock"/>: every timer of the engine fires only when a test advances it;
/// the jitter <c>U</c> is 0, so the first back-off is 0.5 s.
/// </summary>
public sealed class StreamConnectionTests
{
    private const string ClientId = "TEST123";
    private const string Token = "synthetic-token-5150";
    private const string ConnectFrame =
        """{"t":"a","uid":"TEST123","actid":"TEST123","source":"API","accesstoken":"synthetic-token-5150"}""";

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(200);

    // --- connect (§9.1)

    [Fact]
    public async Task ConnectsAuthenticatesAndReportsEachStateOnce()
    {
        await using var h = new Harness();

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
        Assert.Equal([StreamState.CONNECTING, StreamState.AUTHENTICATING, StreamState.CONNECTED], h.States);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.Equal(ConnectFrame, peer.NextFrame());
        Assert.Equal(0, h.Engine.ReconnectCount);
        Assert.Equal(0, h.Engine.HeartbeatAcks);
    }

    [Fact]
    public async Task TheHandshakeCarriesTheSdkUserAgent()
    {
        await using var h = new Harness();

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal("tradesmart-dotnet/2.3.0", h.Server.WaitForPeer(0).Headers["User-Agent"]);
    }

    [Fact]
    public async Task AConfiguredUserAgentGetsTheSdkTokenAppended()
    {
        await using var h = new Harness(config: c => c with { UserAgent = "my-app/1.0" });

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal("my-app/1.0 tradesmart-dotnet/2.3.0", h.Server.WaitForPeer(0).Headers["User-Agent"]);
    }

    [Theory]
    [InlineData("Ok")]
    [InlineData("OK")]
    [InlineData(" ok ")]
    public async Task TheAckIsAcceptedInAnyCase(string status)
    {
        await using var h = new Harness();
        h.Server.AckStatus = status;

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
    }

    [Fact]
    public async Task AnAckRejectionIsAuthenticationExceptionAndClosedNeverRetried()
    {
        await using var h = new Harness();
        h.Server.AckStatus = "Not_Ok";

        AuthenticationException e =
            await Assert.ThrowsAsync<AuthenticationException>(() => h.Engine.ConnectAsync(TestContext.Current.CancellationToken));

        Assert.Equal("WebSocket", e.Endpoint);
        Assert.Contains("rejected", e.Message, StringComparison.Ordinal);
        // The reject names the stream's environment and WebSocket host (contract §4.2, §9.1).
        var ws = new Uri(h.Server.Url);
        Assert.Equal(
            "WebSocket authentication rejected (s=Not_Ok) (this stream: production, " + ws.Host + ":"
                + ws.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
            e.Message);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.Equal(
            [StreamState.CONNECTING, StreamState.AUTHENTICATING, StreamState.CLOSED], h.States);
        Assert.IsType<StreamEvent.Ended>(h.Events[^1]);
        Assert.Equal(1000, await h.Server.WaitForPeer(0).ClosedByClient.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.Equal(1, h.Server.Handshakes);
        h.AssertNoSecretLogged();
    }

    [Fact]
    public async Task NoAckWithinTheAuthTimeoutIsRequestTimeoutException()
    {
        await using var h = new Harness();
        h.Server.AckStatus = null;

        Task connect = h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ConnectFrame, h.Server.WaitForPeer(0).NextFrame());
        h.Clock.Advance(TimeSpan.FromSeconds(9.9));
        Assert.False(await CompletesWithin(connect, Quiet));
        h.Clock.Advance(TimeSpan.FromSeconds(0.1));

        RequestTimeoutException e = await Assert.ThrowsAsync<RequestTimeoutException>(() => connect);
        Assert.Equal("No connect acknowledgement within 10.0s", e.Message);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.Equal(1, h.Server.Handshakes);
    }

    [Fact]
    public async Task ARefusedHandshakeIsNetworkExceptionAndNeverRetried()
    {
        await using var h = new Harness();
        h.Server.RefuseHandshake = true;

        NetworkException e =
            await Assert.ThrowsAsync<NetworkException>(() => h.Engine.ConnectAsync(TestContext.Current.CancellationToken));

        Assert.StartsWith("WebSocket connection failed: ", e.Message, StringComparison.Ordinal);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.Equal([StreamState.CONNECTING, StreamState.CLOSED], h.States);
        Assert.Equal(1, h.Server.Handshakes);
    }

    [Fact]
    public async Task AnUnreachableServerIsNetworkException()
    {
        var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        int port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();
        string url = LoopbackGuard.CheckedUri($"ws://127.0.0.1:{port}/").ToString();
        await using var h = new Harness(config: c => c with { WsUrl = url });

        await Assert.ThrowsAsync<NetworkException>(() => h.Engine.ConnectAsync(TestContext.Current.CancellationToken));

        Assert.Equal(StreamState.CLOSED, h.Engine.State);
    }

    [Fact]
    public async Task AnExpiredAccessTokenIsRefusedBeforeAnythingIsOpened()
    {
        var token = AccessToken.Of(Token, Start.AddDays(-2));
        await using var h = new Harness(credentials: StreamCredentials.Of(ClientId, token));

        AuthenticationException e =
            await Assert.ThrowsAsync<AuthenticationException>(() => h.Engine.ConnectAsync(TestContext.Current.CancellationToken));

        Assert.StartsWith("Access token expired at ", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, e.Message, StringComparison.Ordinal);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.Equal(0, h.Server.Handshakes);
    }

    [Fact]
    public async Task CheckTokenExpiryOffLetsAnExpiredAccessTokenConnect()
    {
        var token = AccessToken.Of(Token, Start.AddDays(-2));
        await using var h = new Harness(
            config: c => c with { CheckTokenExpiry = false }, credentials: StreamCredentials.Of(ClientId, token));

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
        Assert.Equal(ConnectFrame, h.Server.WaitForPeer(0).NextFrame());
    }

    [Fact]
    public async Task ConnectMayBeCalledOnce()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        TradeSmartException e =
            await Assert.ThrowsAsync<TradeSmartException>(() => h.Engine.ConnectAsync(TestContext.Current.CancellationToken));

        Assert.Equal("connect() can only be called once per stream", e.Message);
        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
    }

    [Fact]
    public async Task CloseDuringConnectEndsItQuietlyInClosed()
    {
        await using var h = new Harness();
        h.Server.AckStatus = null;
        Task connect = h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ConnectFrame, h.Server.WaitForPeer(0).NextFrame());

        await h.Engine.CloseAsync().WaitAsync(Wait, TestContext.Current.CancellationToken);

        await connect.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.IsType<StreamEvent.Ended>(h.Events[^1]);
    }

    [Fact]
    public async Task ACancelledConnectIsOperationCanceledAndClosed()
    {
        await using var h = new Harness();
        h.Server.AckStatus = null;
        using var cancel = new CancellationTokenSource();
        Task connect = h.Engine.ConnectAsync(cancel.Token);
        Assert.Equal(ConnectFrame, h.Server.WaitForPeer(0).NextFrame());

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
    }

    [Fact]
    public async Task MessagesArrivingBeforeTheAckAreDelivered()
    {
        await using var h = new Harness();
        h.Server.AckStatus = null;
        h.Server.OnText = (peer, text) =>
        {
            if (text == ConnectFrame)
            {
                peer.SendText("""{"t":"om","norenordno":"1"}""");
                peer.SendText("""{"t":"ak","uid":"TEST123","s":"Ok"}""");
            }
        };

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.IsType<OrderUpdate>(Assert.Single(h.Messages));
        int message = h.Events.FindIndex(e => e is StreamEvent.Received);
        int connected = h.Events.FindIndex(e => e is StreamEvent.StateChanged { State: StreamState.CONNECTED });
        Assert.True(message < connected);
    }

    // --- messages, snapshots (§9.2, §9.3)

    [Fact]
    public async Task TheReaderDeliversParsedMessagesConsumesHeartbeatAcksAndKeepsUnknownFrames()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        peer.SendText("""{"t":"tk","e":"NSE","tk":"22","lp":"1156.00","v":"819881"}""");
        peer.SendText("""{"t":"hk","ft":"1730966400"}""");
        peer.SendText("not json");
        peer.SendText("""{"t":"ak","uid":"TEST123","s":"Ok"}""");
        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1156.50"}""");
        peer.SendBinary("""{"t":"pk","uid":"TEST123"}"""u8.ToArray());
        Harness.WaitUntil(() => h.Messages.Count == 4, "four messages");

        Assert.Collection(
            h.Messages,
            m => Assert.IsType<TouchlineAck>(m),
            m => Assert.Equal("not json", Assert.IsType<UnknownMessage>(m).Raw["text"]),
            m => Assert.IsType<TouchlineFeed>(m),
            m => Assert.IsType<PositionAck>(m));
        Assert.Equal(1, h.Engine.HeartbeatAcks);
        IReadOnlyDictionary<string, string> snapshot = h.Engine.Snapshot("nse|22")!;
        Assert.Equal("1156.50", snapshot["lp"]);
        Assert.Equal("819881", snapshot["v"]);
        Assert.False(snapshot.ContainsKey("t"));
        Assert.Equal(snapshot, h.Engine.Snapshot(new ScripKey("NSE", "22")));
        Assert.All(h.ReaderThreads, t => Assert.Equal(("tradesmart-stream", true), t));
    }

    [Fact]
    public async Task ASnapshotIsUpdatedBeforeItsMessageIsDelivered()
    {
        string? seen = null;
        StreamEngine? engine = null;
        await using var h = new Harness(sink: e =>
        {
            if (e is StreamEvent.Received { Message: TouchlineFeed })
            {
                Volatile.Write(ref seen, engine!.Snapshot("NSE|22")?["lp"] ?? "none");
            }
        });
        engine = h.Engine;
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        h.Server.WaitForPeer(0).SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"7.00"}""");
        // The harness records the event before it calls this sink, so wait for the sink itself, not the message count.
        Harness.WaitUntil(() => Volatile.Read(ref seen) is not null, "the sink");

        Assert.Equal("7.00", seen);
        Assert.Single(h.Messages);
    }

    [Fact]
    public async Task ASinkThatThrowsNeverStopsTheReader()
    {
        await using var h = new Harness(sink: e =>
        {
            if (e is StreamEvent.Received)
            {
                throw new InvalidOperationException("sink failure");
            }
        });
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        peer.SendText("""{"t":"tk","e":"NSE","tk":"22","lp":"1.00"}""");
        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"2.00"}""");
        peer.SendText("""{"t":"hk"}""");

        Harness.WaitUntil(() => h.Engine.HeartbeatAcks == 1, "the heartbeat ack");
        Assert.Equal("2.00", h.Engine.Snapshot("NSE|22")!["lp"]);
        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
        Assert.Contains(
            h.Logs.Lines,
            l => l.Level == LogLevel.Error && l.Message == "stream sink raised: InvalidOperationException");
    }

    [Fact]
    public async Task AServerPingIsAnsweredWithAPong()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        peer.SendPing([1, 2, 3]);

        Harness.WaitUntil(() => peer.Pongs.Count == 1, "the pong");
        Assert.Equal([1, 2, 3], peer.Pongs[0]);
    }

    [Fact]
    public async Task AMessageOfExactlyOneMebibyteIsDelivered()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        peer.SendText(Sized(Connection.MaxMessageBytes));
        peer.SendText("""{"t":"om","norenordno":"1"}""");
        Harness.WaitUntil(() => h.Messages.Count == 2, "both messages");

        UnknownMessage big = Assert.IsType<UnknownMessage>(h.Messages[0]);
        Assert.Equal(Connection.MaxMessageBytes - 17, ((string)big.Extra["x"]!).Length);
        Assert.IsType<OrderUpdate>(h.Messages[1]);
        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
        Assert.Single(h.Server.Peers);
    }

    [Fact]
    public async Task AMessageOverOneMebibyteDropsTheConnectionWhichReconnects()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer first = h.Server.WaitForPeer(0);

        first.SendText(Sized(Connection.MaxMessageBytes + 1));
        h.WaitForState(StreamState.RECONNECTING);
        await first.Gone.WaitAsync(Wait, TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer second = h.AdvanceUntilPeer(1);
        h.WaitForState(StreamState.CONNECTED, 2);

        Assert.Equal(ConnectFrame, second.NextFrame());
        Assert.Empty(h.Messages);
        LogLine warning = Assert.Single(
            h.Logs.Lines, l => l.Message.StartsWith("WebSocket message over ", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal("WebSocket message over 1048576 bytes; closing the connection", warning.Message);
        Assert.Equal(1, h.Engine.ReconnectCount);
    }

    /// <summary>A JSON object message of exactly <paramref name="bytes"/> UTF-8 bytes: <c>{"t":"zz","x":"aaa…"}</c>.</summary>
    private static string Sized(int bytes) => "{\"t\":\"zz\",\"x\":\"" + new string('a', bytes - 17) + "\"}";

    // --- subscriptions (§9.4)

    [Fact]
    public async Task SubscribeAndUnsubscribeRequestsAreSentWhileConnected()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.Equal(ConnectFrame, peer.NextFrame());
        CancellationToken ct = TestContext.Current.CancellationToken;

        await h.Engine.SubscribeAsync(SubscriptionKind.Touchline, [new("NSE", "22"), new("NFO", "43650")], ct);
        await h.Engine.SubscribeAsync(SubscriptionKind.Depth, [new("NSE", "22")], ct);
        await h.Engine.SubscribeAsync(SubscriptionKind.Orders, [], ct);
        await h.Engine.SubscribeAsync(SubscriptionKind.Positions, [], ct);
        await h.Engine.UnsubscribeAsync(SubscriptionKind.Touchline, [new("NFO", "43650")], ct);
        await h.Engine.UnsubscribeAsync(SubscriptionKind.Depth, [new("NSE", "22")], ct);
        await h.Engine.UnsubscribeAsync(SubscriptionKind.Orders, [], ct);
        await h.Engine.UnsubscribeAsync(SubscriptionKind.Positions, [], ct);
        h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "22"), new("NSE", "22")]);
        h.Engine.Subscribe(SubscriptionKind.Touchline, []);

        Assert.Equal(
            [
                """{"t":"t","k":"NSE|22#NFO|43650"}""",
                """{"t":"d","k":"NSE|22"}""",
                """{"t":"o","actid":"TEST123"}""",
                """{"t":"p","uid":"TEST123"}""",
                """{"t":"u","k":"NFO|43650"}""",
                """{"t":"ud","k":"NSE|22"}""",
                """{"t":"uo"}""",
                """{"t":"up"}""",
                """{"t":"t","k":"NSE|22"}""",
            ],
            Enumerable.Range(0, 9).Select(_ => peer.NextFrame()));
        Assert.Null(peer.TryNextFrame(Quiet));
    }

    [Fact]
    public async Task SubscribingBeforeConnectOnlyRegistersAndTheReplayIsSortedOnConnect()
    {
        await using var h = new Harness();
        h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "3"), new("NSE", "1"), new("BSE", "2")]);
        h.Engine.Subscribe(SubscriptionKind.Depth, [new("NSE", "9"), new("NSE", "10")]);
        h.Engine.Subscribe(SubscriptionKind.Positions, []);
        h.Engine.Subscribe(SubscriptionKind.Orders, []);
        h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "4")]);
        h.Engine.Unsubscribe(SubscriptionKind.Touchline, [new("NSE", "4")]);

        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.Equal(
            [
                ConnectFrame,
                """{"t":"t","k":"BSE|2#NSE|1#NSE|3"}""",
                """{"t":"d","k":"NSE|10#NSE|9"}""",
                """{"t":"o","actid":"TEST123"}""",
                """{"t":"p","uid":"TEST123"}""",
            ],
            Enumerable.Range(0, 5).Select(_ => peer.NextFrame()));
        Assert.Null(peer.TryNextFrame(Quiet));
    }

    [Fact]
    public async Task The1001stSubscriptionIsRefusedAndNothingIsSent()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.Equal(ConnectFrame, peer.NextFrame());
        ScripKey[] thousand = [.. Enumerable.Range(1, 1000).Select(i => new ScripKey("NSE", i.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
        h.Engine.Subscribe(SubscriptionKind.Touchline, thousand[..999]);
        Assert.StartsWith("""{"t":"t","k":"NSE|1#""", peer.NextFrame(), StringComparison.Ordinal);

        h.Engine.Subscribe(SubscriptionKind.Touchline, [thousand[0], thousand[999]]);
        Assert.Equal("""{"t":"t","k":"NSE|1#NSE|1000"}""", peer.NextFrame());
        SubscriptionLimitException touchline = Assert.Throws<SubscriptionLimitException>(
            () => h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "1001")]));
        SubscriptionLimitException depth = Assert.Throws<SubscriptionLimitException>(
            () => h.Engine.Subscribe(SubscriptionKind.Depth, [thousand[0]]));
        await Assert.ThrowsAsync<SubscriptionLimitException>(
            () => h.Engine.SubscribeAsync(SubscriptionKind.Depth, [new("NSE", "1")], TestContext.Current.CancellationToken));

        Assert.Equal("Subscription limit exceeded: 1001 > 1000 per connection", touchline.Message);
        Assert.Equal("Subscription limit exceeded: 1001 > 1000 per connection", depth.Message);
        h.Engine.Subscribe(SubscriptionKind.Orders, []);
        Assert.Equal("""{"t":"o","actid":"TEST123"}""", peer.NextFrame());
    }

    [Fact]
    public void TheLimitAlsoAppliesBeforeConnectAndAKeyInBothCountsTwice()
    {
        var engine = new StreamEngine(StreamCredentials.Of(ClientId, Token), new ClientConfig(), _ => { });
        ScripKey[] keys = [.. Enumerable.Range(1, 600).Select(i => new ScripKey("NSE", i.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
        engine.Subscribe(SubscriptionKind.Touchline, keys[..500]);
        engine.Subscribe(SubscriptionKind.Depth, keys[..500]);

        Assert.Throws<SubscriptionLimitException>(() => engine.Subscribe(SubscriptionKind.Depth, [keys[500]]));
        engine.Unsubscribe(SubscriptionKind.Depth, [keys[0]]);
        engine.Subscribe(SubscriptionKind.Depth, [keys[500]]);
    }

    [Fact]
    public async Task AfterClosedEverySubscribeAndUnsubscribeRaises()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        await h.Engine.CloseAsync();

        TradeSmartException e = Assert.Throws<TradeSmartException>(
            () => h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "22")]));
        Assert.Equal("stream is closed; create a new stream", e.Message);
        Assert.Throws<TradeSmartException>(() => h.Engine.Unsubscribe(SubscriptionKind.Orders, []));
        await Assert.ThrowsAsync<TradeSmartException>(
            () => h.Engine.SubscribeAsync(SubscriptionKind.Positions, [], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ADefaultScripKeyIsRefused()
    {
        await using var h = new Harness();

        Assert.Throws<RequestValidationException>(() => h.Engine.Subscribe(SubscriptionKind.Touchline, [default]));
        RequestValidationException e = Assert.Throws<RequestValidationException>(
            () => h.Engine.Subscribe(SubscriptionKind.Depth, [new("NSE", "22"), default]));
        Assert.Equal(
            "Invalid request parameters: instruments.1 (expected 'EXCH|TOKEN' or (exchange, token))", e.Message);
    }

    // --- heartbeat, liveness, reconnect (§9.5)

    [Fact]
    public async Task AHeartbeatIsSentEveryIntervalAndItsAckCounted()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.Equal(ConnectFrame, peer.NextFrame());

        h.Clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Null(peer.TryNextFrame(Quiet)); // no heartbeat before the interval
        h.Engine.Subscribe(SubscriptionKind.Orders, []);
        Assert.Equal("""{"t":"o","actid":"TEST123"}""", peer.NextFrame());
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("""{"t":"h"}""", peer.NextFrame());
        Harness.WaitUntil(() => h.Engine.HeartbeatAcks == 1, "the first hk");
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal("""{"t":"h"}""", peer.NextFrame());
        Harness.WaitUntil(() => h.Engine.HeartbeatAcks == 2, "the second hk");

        Assert.Empty(h.Messages);
        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
    }

    [Fact]
    public async Task SilenceForTwoHeartbeatsIsADeadConnectionThatReconnects()
    {
        await using var h = new Harness();
        h.Server.AnswerHeartbeats = false;
        h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "22")]);
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer first = h.Server.WaitForPeer(0);

        h.Clock.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(Quiet, TestContext.Current.CancellationToken); // time for an early liveness check to act
        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
        Assert.Single(h.Server.Peers);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        h.WaitForState(StreamState.RECONNECTING);
        TestWebSocketServer.Peer second = h.AdvanceUntilPeer(1);

        Assert.Equal(ConnectFrame, second.NextFrame());
        Assert.Equal("""{"t":"t","k":"NSE|22"}""", second.NextFrame());
        h.WaitForState(StreamState.CONNECTED, 2);
        Assert.Equal(1, h.Engine.ReconnectCount);
        await first.Gone.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.Contains(
            h.Logs.Lines,
            l => l.Level == LogLevel.Warning && l.Message == "No WebSocket message for 60.0s; reconnecting");
    }

    [Fact]
    public async Task AFrameKeepsTheConnectionAlive()
    {
        await using var h = new Harness();
        h.Server.AnswerHeartbeats = false;
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        h.Clock.Advance(TimeSpan.FromSeconds(50));
        peer.SendText("""{"t":"om","norenordno":"1"}""");
        Harness.WaitUntil(() => h.Messages.Count == 1, "the order update");
        h.Clock.Advance(TimeSpan.FromSeconds(50));
        h.Engine.Subscribe(SubscriptionKind.Positions, []);
        Harness.WaitUntil(() => peer.Frames.Contains("""{"t":"p","uid":"TEST123"}"""), "the position request");

        Assert.Equal(StreamState.CONNECTED, h.Engine.State);
        Assert.Single(h.Server.Peers);
    }

    [Fact]
    public async Task AServerCloseReconnectsAndReplaysTheSubscriptions()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        h.Engine.Subscribe(SubscriptionKind.Touchline, [new("NSE", "22"), new("BSE", "1")]);
        h.Engine.Subscribe(SubscriptionKind.Orders, []);
        TestWebSocketServer.Peer first = h.Server.WaitForPeer(0);
        Assert.Equal(3, Enumerable.Range(0, 3).Select(_ => first.NextFrame()).Count());

        first.SendClose();
        h.WaitForState(StreamState.RECONNECTING);
        Assert.Equal(1000, await first.ClosedByClient.WaitAsync(Wait, TestContext.Current.CancellationToken));
        TestWebSocketServer.Peer second = h.AdvanceUntilPeer(1);
        h.WaitForState(StreamState.CONNECTED, 2);

        Assert.Equal(
            [ConnectFrame, """{"t":"t","k":"BSE|1#NSE|22"}""", """{"t":"o","actid":"TEST123"}"""],
            Enumerable.Range(0, 3).Select(_ => second.NextFrame()));
        Assert.Equal(1, h.Engine.ReconnectCount);
        Assert.Equal(
            [
                StreamState.CONNECTING, StreamState.AUTHENTICATING, StreamState.CONNECTED, StreamState.RECONNECTING,
                StreamState.CONNECTED,
            ],
            h.States);
        Assert.Equal(1, h.ReconnectCountAtSecondConnected);
        h.AssertNoSecretLogged();
    }

    [Fact]
    public async Task AnAbruptDisconnectAlsoReconnects()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        h.Server.WaitForPeer(0).Drop();
        h.WaitForState(StreamState.RECONNECTING);
        TestWebSocketServer.Peer second = h.AdvanceUntilPeer(1);
        h.WaitForState(StreamState.CONNECTED, 2);

        Assert.Equal(ConnectFrame, second.NextFrame());
        Assert.Equal(1, h.Engine.ReconnectCount);
        Assert.Contains(
            h.Logs.Lines, l => l.Level == LogLevel.Warning && l.Message == "WebSocket connection lost; reconnecting");
    }

    [Theory]
    [InlineData(
        1000,
        "WebSocket connection closed by the server (code 1000); reconnecting. "
        + "If this repeats, another stream is probably using this login: "
        + "TradeSmart keeps only the newest stream connection of a login")]
    [InlineData( // .NET reports a close frame without a code as 1000 (docs/deviations.md, "Streams")
        null,
        "WebSocket connection closed by the server (code 1000); reconnecting. "
        + "If this repeats, another stream is probably using this login: "
        + "TradeSmart keeps only the newest stream connection of a login")]
    [InlineData(1001, "WebSocket connection lost; reconnecting")]
    public async Task ANormalCloseByTheServerNamesTheLikelySecondStream(int? code, string expected)
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        h.Server.WaitForPeer(0).SendClose(code);
        h.WaitForState(StreamState.RECONNECTING);
        _ = h.AdvanceUntilPeer(1);
        h.WaitForState(StreamState.CONNECTED, 2);

        string line = Assert.Single(
            h.Logs.Lines.Where(
                l => l.Level == LogLevel.Warning && l.Message.Contains("; reconnecting", StringComparison.Ordinal))
            .Select(l => l.Message));
        Assert.Equal(expected, line);
    }

    [Fact]
    public async Task ASubscriptionMadeWhileReconnectingIsSentExactlyOnce()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        h.Server.WaitForPeer(0).Drop();
        h.WaitForState(StreamState.RECONNECTING);

        h.Engine.Subscribe(SubscriptionKind.Depth, [new("NSE", "22")]);
        TestWebSocketServer.Peer second = h.AdvanceUntilPeer(1);
        h.WaitForState(StreamState.CONNECTED, 2);

        Assert.Equal([ConnectFrame, """{"t":"d","k":"NSE|22"}"""], [second.NextFrame(), second.NextFrame()]);
        Assert.Null(second.TryNextFrame(Quiet));
    }

    [Fact]
    public async Task AfterReconnectMaxAttemptsFailuresTheStreamEndsWithTheTerminalError()
    {
        await using var h = new Harness(config: c => c with { ReconnectMaxAttempts = 2 });
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        h.Server.RefuseHandshake = true;

        h.Server.WaitForPeer(0).Drop();
        h.AdvanceUntil(() => h.Events.Any(e => e is StreamEvent.Ended), "the end of the stream");

        StreamEvent.Ended ended = Assert.IsType<StreamEvent.Ended>(h.Events[^1]);
        NetworkException error = Assert.IsType<NetworkException>(ended.Error);
        Assert.Equal("reconnect attempts exhausted", error.Message);
        Assert.Same(error, h.Engine.TerminalError);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.Equal(3, h.Server.Handshakes);
        Assert.Equal(
            2, h.Logs.Lines.Count(l => l.Level == LogLevel.Warning && l.Message.StartsWith("Reconnect attempt ", StringComparison.Ordinal)));
        Assert.Contains(
            h.Logs.Lines, l => l.Level == LogLevel.Error && l.Message == "Stream stopped: reconnect attempts exhausted");
        await h.Engine.Completion.WaitAsync(Wait, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReconnectMaxAttemptsZeroEndsAtTheFirstLoss()
    {
        await using var h = new Harness(config: c => c with { ReconnectMaxAttempts = 0 });
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        h.Server.WaitForPeer(0).Drop();
        Harness.WaitUntil(() => h.Events.Any(e => e is StreamEvent.Ended), "the end of the stream");

        Assert.Equal("reconnect attempts exhausted", h.Engine.TerminalError?.Message);
        Assert.Equal(1, h.Server.Handshakes);
    }

    [Fact]
    public async Task AnAckRejectionOnReconnectIsTerminal()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        h.Server.AckStatus = "Not_Ok";

        h.Server.WaitForPeer(0).Drop();
        h.AdvanceUntil(() => h.Events.Any(e => e is StreamEvent.Ended), "the end of the stream");

        AuthenticationException error = Assert.IsType<AuthenticationException>(h.Engine.TerminalError);
        Assert.Equal("WebSocket", error.Endpoint);
        Assert.Equal(2, h.Server.Handshakes);
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        h.AssertNoSecretLogged();
    }

    [Fact]
    public async Task AnAckTimeoutOnReconnectIsAFailedAttempt()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        h.Server.AckStatus = null;

        h.Server.WaitForPeer(0).Drop();
        TestWebSocketServer.Peer second = h.AdvanceUntilPeer(1);
        Assert.Equal(ConnectFrame, second.NextFrame());
        h.Server.AckStatus = "Ok";
        h.AdvanceUntilPeer(2);
        h.WaitForState(StreamState.CONNECTED, 2);

        Assert.Equal(1, h.Engine.ReconnectCount);
        Assert.Contains(
            h.Logs.Lines,
            l => l.Level == LogLevel.Warning
                 && l.Message == "Reconnect attempt 1 failed: No connect acknowledgement within 10.0s");
    }

    [Fact]
    public async Task ATokenExpiredByTheTimeOfAReconnectEndsTheStreamWithoutOpeningASocket()
    {
        var token = AccessToken.Of(Token, Start.AddHours(-1), Start.AddMilliseconds(300));
        await using var h = new Harness(credentials: StreamCredentials.Of(ClientId, token));
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        h.Server.WaitForPeer(0).Drop();
        h.WaitForState(StreamState.RECONNECTING);
        h.AdvanceUntil(() => h.Events.Any(e => e is StreamEvent.Ended), "the end of the stream");

        AuthenticationException error = Assert.IsType<AuthenticationException>(h.Engine.TerminalError);
        Assert.StartsWith("Access token expired at ", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, h.Server.Handshakes);
    }

    [Fact]
    public async Task AConnectionThatHeldTwoHeartbeatsRefillsTheBudget()
    {
        await using var h = new Harness(config: c => c with { ReconnectMaxAttempts = 1 });
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        h.Server.WaitForPeer(0).Drop();
        h.AdvanceUntilPeer(1);
        h.WaitForState(StreamState.CONNECTED, 2);
        long acks = h.Engine.HeartbeatAcks;
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Harness.WaitUntil(() => h.Engine.HeartbeatAcks >= acks + 1, "the first heartbeat ack");
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Harness.WaitUntil(() => h.Engine.HeartbeatAcks >= acks + 2, "the second heartbeat ack");
        h.Server.WaitForPeer(1).Drop();
        h.AdvanceUntilPeer(2);
        h.WaitForState(StreamState.CONNECTED, 3);

        Assert.Equal(2, h.Engine.ReconnectCount);
    }

    // --- close

    [Fact]
    public async Task CloseSendsACloseFrameAndEndsClosedOnce()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);

        await h.Engine.CloseAsync().WaitAsync(Wait, TestContext.Current.CancellationToken);
        await h.Engine.CloseAsync().WaitAsync(Wait, TestContext.Current.CancellationToken);

        Assert.Equal(1000, await h.Server.WaitForPeer(0).ClosedByClient.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
        Assert.Single(h.Events, e => e is StreamEvent.Ended);
        StreamEvent.Ended ended = Assert.IsType<StreamEvent.Ended>(h.Events[^1]);
        Assert.Null(ended.Error);
        Assert.Null(h.Engine.TerminalError);
        Assert.Equal(
            [StreamState.CONNECTING, StreamState.AUTHENTICATING, StreamState.CONNECTED, StreamState.CLOSED], h.States);
    }

    [Fact]
    public async Task ClosingAStreamNeverConnectedEndsIt()
    {
        await using var h = new Harness();

        await h.Engine.CloseAsync();

        Assert.Equal([StreamState.CLOSED], h.States);
        await Assert.ThrowsAsync<TradeSmartException>(() => h.Engine.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, h.Server.Handshakes);
    }

    [Fact]
    public async Task APeerThatNeverAnswersTheCloseIsDroppedAfterTheHandshakeTimeout()
    {
        await using var h = new Harness();
        await h.Engine.ConnectAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        peer.SuppressCloseReply = true;

        Task close = h.Engine.CloseAsync(TimeSpan.FromSeconds(2));
        await peer.ClosedByClient.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.False(await CompletesWithin(close, Quiet));
        h.AdvanceUntil(() => close.IsCompleted, "the close");

        await close;
        Assert.Equal(StreamState.CLOSED, h.Engine.State);
    }

    /// <summary>Whether <paramref name="task"/> ends within <paramref name="time"/> (real time); never throws.</summary>
    private static async Task<bool> CompletesWithin(Task task, TimeSpan time) =>
        await Task.WhenAny(task, Task.Delay(time, TestContext.Current.CancellationToken)) == task;

    /// <summary>One engine against one server, with a recording sink, a fake clock and captured logs.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly List<StreamEvent> _events = [];
        private readonly List<(string?, bool)> _readers = [];
        private int _reconnectsAtSecondConnected = -1;
        private int _connected;

        public Harness(
            Func<ClientConfig, ClientConfig>? config = null,
            StreamCredentials? credentials = null,
            Action<StreamEvent>? sink = null)
        {
            var settings = new ClientConfig { WsUrl = Server.Url, LoggerFactory = Logs.CreateFactory() };
            ClientConfig configured = (config ?? (c => c))(settings);
            Engine = new StreamEngine(
                credentials ?? StreamCredentials.Of(ClientId, Token),
                configured,
                e => Record(e, sink),
                new StreamSeams(new SdkLog(configured.LoggerFactory), Clock, () => 0.0));
        }

        public TestWebSocketServer Server { get; } = new();

        public FakeClock Clock { get; } = new(Start);

        public InMemoryLoggerProvider Logs { get; } = new();

        public StreamEngine Engine { get; }

        public List<StreamEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return [.. _events];
                }
            }
        }

        public List<StreamState> States =>
            [.. Events.OfType<StreamEvent.StateChanged>().Select(e => e.State)];

        public List<StreamMessage> Messages => [.. Events.OfType<StreamEvent.Received>().Select(e => e.Message)];

        public List<(string? Name, bool Background)> ReaderThreads
        {
            get
            {
                lock (_gate)
                {
                    return [.. _readers];
                }
            }
        }

        public int ReconnectCountAtSecondConnected => Volatile.Read(ref _reconnectsAtSecondConnected);

        public static void WaitUntil(Func<bool> condition, string what)
        {
            if (!SpinWait.SpinUntil(condition, Wait))
            {
                Assert.Fail("timed out waiting for " + what);
            }
        }

        public void WaitForState(StreamState state, int times = 1) =>
            WaitUntil(() => States.Count(s => s == state) >= times, state + " x" + times);

        /// <summary>Moves the clock on in small steps until <paramref name="condition"/> holds.</summary>
        public void AdvanceUntil(Func<bool> condition, string what)
        {
            for (int i = 0; i < 400; i++)
            {
                if (SpinWait.SpinUntil(condition, TimeSpan.FromMilliseconds(25)))
                {
                    return;
                }

                Clock.Advance(TimeSpan.FromMilliseconds(250));
            }

            Assert.Fail("timed out waiting for " + what);
        }

        public TestWebSocketServer.Peer AdvanceUntilPeer(int index)
        {
            AdvanceUntil(() => Server.Peers.Count > index, "WebSocket connection " + index);
            return Server.Peers[index];
        }

        public void AssertNoSecretLogged() =>
            Assert.DoesNotContain(Logs.Lines, l => l.Message.Contains(Token, StringComparison.Ordinal));

        public async ValueTask DisposeAsync()
        {
            Task close = Engine.CloseAsync(TimeSpan.FromSeconds(2));
            for (int i = 0; i < 100 && !close.IsCompleted; i++)
            {
                await Task.WhenAny(close, Task.Delay(20));
                Clock.Advance(TimeSpan.FromSeconds(1));
            }

            await close.WaitAsync(Wait);
            await Server.DisposeAsync();
            Logs.Dispose();
        }

        private void Record(StreamEvent e, Action<StreamEvent>? sink)
        {
            lock (_gate)
            {
                _events.Add(e);
                if (e is StreamEvent.Received)
                {
                    _readers.Add((Thread.CurrentThread.Name, Thread.CurrentThread.IsBackground));
                }

                if (e is StreamEvent.StateChanged { State: StreamState.CONNECTED } && ++_connected == 2)
                {
                    _reconnectsAtSecondConnected = Engine.ReconnectCount;
                }
            }

            sink?.Invoke(e);
        }
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Testing;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Testing;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The offline broker's stream half and lifecycle (contract §16 "Stream drills", "Stream acks", "Live option chains",
/// "Lifecycle", "Isolation"): real streams talk to the broker's loopback WebSocket server (127.0.0.1, a free port), and
/// raw sockets check its RFC 6455 framing. Nothing leaves the machine.
/// </summary>
/// <remarks>
/// The tests that wait for a pushed message or a reply use <see cref="Steady"/> streams: a 60 s heartbeat, so a loaded
/// machine never triggers the 1 s silence detection of the broker's 0.5 s heartbeat (a reconnect drops whatever the
/// server sends while it happens, as on the real stream). The drill and lifecycle tests use the broker's own setting.
/// </remarks>
public sealed class OfflineBrokerStreamTests : IDisposable
{
    private const string Sbin = "NSE|3045";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private static readonly ClientConfig SteadyConfig = new() { HeartbeatInterval = 60 };

    private readonly List<IDisposable> _open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            _open[i].Dispose();
        }
    }

    // ------------------------------------------------------------------ helpers

    private OfflineBroker Broker()
    {
        var broker = new OfflineBroker();
        _open.Add(broker);
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
        return broker;
    }

    private TradeSmart Client(OfflineBroker broker)
    {
        TradeSmart client = broker.Client();
        _open.Add(client);
        return client;
    }

    /// <summary>A started stream with a 60 s heartbeat (see the class remarks).</summary>
    private TradeSmartStream Steady(OfflineBroker broker, Recorder recorder) =>
        Started(broker.Stream(new TradeSmartStreamOptions { Config = SteadyConfig }), recorder);

    private TradeSmartStream Started(TradeSmartStream stream, Recorder recorder)
    {
        recorder.Attach(stream);
        _open.Add(stream);
        stream.Start();
        Assert.Equal(StreamState.CONNECTED, stream.State);
        return stream;
    }

    private static PlaceOrderParams Buy => new()
    {
        Exchange = "NSE",
        Tradingsymbol = "SBIN-EQ",
        Quantity = 2,
        TransactionType = "B",
        Product = "C",
        OrderType = "LMT",
        Price = "800",
    };

    private static Dictionary<string, object?> Fields(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string key, object? value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static void Until(Func<bool> condition, string what)
    {
        if (!SpinWait.SpinUntil(condition, Wait))
        {
            Assert.Fail("timed out waiting for " + what);
        }
    }

    /// <summary>Runs the GC until <paramref name="done"/> holds, for up to 10 s.</summary>
    private static void UntilCollected(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10))
            {
                Assert.Fail("timed out waiting for " + what + " after GC");
            }

            CollectGarbage();
            Thread.Sleep(50);
        }
    }

    private static void CollectGarbage()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>Records every message and lifecycle event of a stream.</summary>
    private sealed class Recorder
    {
        private readonly Lock _gate = new();
        private readonly List<StreamMessage> _messages = [];
        private readonly List<string> _events = [];

        public IReadOnlyList<StreamMessage> Messages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _messages];
                }
            }
        }

        public IReadOnlyList<string> Events
        {
            get
            {
                lock (_gate)
                {
                    return [.. _events];
                }
            }
        }

        public void Attach(TradeSmartStream stream)
        {
            stream.Message += (_, message) => Add(_messages, message);
            stream.Connected += (_, _) => Add(_events, "connect");
            stream.Disconnected += (_, _) => Add(_events, "disconnect");
            stream.Reconnected += (_, _) => Add(_events, "reconnect");
            stream.Error += (_, error) => Add(_events, "error:" + error.GetType().Name);
        }

        public List<T> Of<T>()
            where T : StreamMessage => [.. Messages.OfType<T>()];

        public int Count(string name) => Events.Count(e => e == name);

        private void Add<T>(List<T> list, T item)
        {
            lock (_gate)
            {
                list.Add(item);
            }
        }
    }

    // ------------------------------------------------------------------ order and position updates

    [Fact]
    public void EveryOrderChangePushesAnOmAndAFillAlsoPushesAPm()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        var recorder = new Recorder();
        TradeSmartStream stream = Steady(broker, recorder);
        stream.SubscribeOrders();
        stream.SubscribePositions();
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");

        string id = client.PlaceOrder(Buy, cancellationToken: Ct);
        Until(() => recorder.Of<OrderUpdate>().Count > 0, "om after place");
        Assert.Equal(id, recorder.Of<OrderUpdate>()[0].OrderId);
        int placed = recorder.Of<OrderUpdate>().Count;

        client.ModifyOrder(
            id,
            new ModifyOrderParams
            {
                Exchange = "NSE",
                Tradingsymbol = "SBIN-EQ",
                Quantity = 2,
                Price = "801",
                OrderType = "LMT",
                Product = "C",
            },
            cancellationToken: Ct);
        Until(() => recorder.Of<OrderUpdate>().Count > placed, "om after modify");
        int modified = recorder.Of<OrderUpdate>().Count;
        Assert.Empty(recorder.Of<PositionUpdate>());

        broker.Fill(id, "801", 1);
        Until(() => recorder.Of<OrderUpdate>().Count > modified, "om after a partial fill");
        Until(() => recorder.Of<PositionUpdate>().Count == 1, "pm after a partial fill");
        broker.Fill(id, "801");
        Until(() => recorder.Of<OrderUpdate>().Any(u => u.Status == OrderStatus.COMPLETE), "om COMPLETE");
        Until(() => recorder.Of<PositionUpdate>().Count == 2, "pm after the last fill");

        string second = client.PlaceOrder(Buy, cancellationToken: Ct);
        broker.Cancel(second);
        Until(() => recorder.Of<OrderUpdate>().Any(u => u.OrderId == second && u.Status == OrderStatus.CANCELED), "om CANCELED");
        Assert.DoesNotContain("disconnect", recorder.Events);
    }

    [Fact]
    public void AnOrderSubscriptionHasNoAcknowledgement()
    {
        OfflineBroker broker = Broker();
        var recorder = new Recorder();
        TradeSmartStream stream = Steady(broker, recorder);
        stream.SubscribeOrders();
        // The server answers in order and handlers run in arrival order: an acknowledgement of the order subscription
        // would be recorded before the pk.
        stream.SubscribePositions();
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");

        Assert.IsType<PositionAck>(Assert.Single(recorder.Messages));
    }

    [Fact]
    public void AStreamThatDidNotSubscribeGetsNoUpdates()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        var quiet = new Recorder();
        TradeSmartStream unsubscribed = Steady(broker, quiet);
        var loud = new Recorder();
        TradeSmartStream subscribed = Steady(broker, loud);
        subscribed.SubscribeOrders();
        subscribed.SubscribePositions();
        Until(() => loud.Of<PositionAck>().Count > 0, "pk");

        string id = client.PlaceOrder(Buy, cancellationToken: Ct);
        broker.Fill(id, "800");
        broker.Tick("NSE", "3045", Fields(("lastPrice", 801)));
        Until(() => loud.Of<PositionUpdate>().Count > 0, "pm");
        // A marker: the server pushes to each connection in order, so an update sent to the quiet stream would come
        // before the acknowledgement of a subscription it makes now.
        unsubscribed.SubscribePositions();
        Until(() => quiet.Of<PositionAck>().Count > 0, "pk on the quiet stream");

        Assert.IsType<PositionAck>(Assert.Single(quiet.Messages));
    }

    [Fact]
    public async Task TheAsyncFormsGetTheUpdatesToo()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        await using TradeSmartStream stream = broker.Stream(new TradeSmartStreamOptions { Config = SteadyConfig });
        var recorder = new Recorder();
        recorder.Attach(stream);

        await stream.StartAsync(Ct);
        await stream.SubscribeOrdersAsync(Ct);
        await stream.SubscribePositionsAsync(Ct);
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");
        string id = await client.PlaceOrderAsync(Buy, cancellationToken: Ct);

        Until(() => recorder.Of<OrderUpdate>().Any(u => u.OrderId == id), "om");
        await stream.StopAsync();
        Assert.Equal(StreamState.CLOSED, stream.State);
    }

    // ------------------------------------------------------------------ ticks

    [Fact]
    public void ASubscriptionIsAcknowledgedWithTheQuoteAndATickReachesSubscribedStreams()
    {
        OfflineBroker broker = Broker();
        broker.SetQuote("NSE", "3045", Fields(("lastPrice", "800.10")));
        var recorder = new Recorder();
        TradeSmartStream stream = Steady(broker, recorder);
        stream.SubscribeTouchline(Sbin);
        stream.SubscribeDepth(Sbin);
        Until(() => recorder.Of<DepthAck>().Count > 0, "dk");

        TouchlineAck tk = recorder.Of<TouchlineAck>()[0];
        Assert.Equal("NSE", tk.Exchange);
        Assert.Equal("3045", tk.Token);
        Assert.Equal("SBIN-EQ", tk.Tradingsymbol);
        Assert.Equal(800.10m, tk.LastPrice);
        Assert.Equal(0.05m, tk.TickSize);

        broker.Tick("NSE", "3045", Fields(("lastPrice", "801.25"), ("volume", 1200)));
        Until(() => recorder.Of<DepthFeed>().Count > 0, "df");
        TouchlineFeed tf = recorder.Of<TouchlineFeed>()[0];
        Assert.Equal("3045", tf.Token);
        Assert.Equal(801.25m, tf.LastPrice);
        Assert.Equal(1200m, tf.Volume);
        Assert.Equal(801.25m, recorder.Of<DepthFeed>()[0].LastPrice);
        Assert.Equal("801.25", stream.Snapshot(Sbin)!["lp"]);

        // A later subscription sees the ticked quote, and a REST quote too.
        var late = new Recorder();
        TradeSmartStream second = Steady(broker, late);
        second.SubscribeTouchline(Sbin);
        Until(() => late.Of<TouchlineAck>().Count > 0, "tk");
        Assert.Equal(801.25m, late.Of<TouchlineAck>()[0].LastPrice);
        Assert.Equal(801.25m, Client(broker).Quote("NSE", "3045", cancellationToken: Ct).LastPrice);
    }

    [Fact]
    public void ATickForAnotherInstrumentOrAfterUnsubscribingIsNotSent()
    {
        OfflineBroker broker = Broker();
        broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
        var recorder = new Recorder();
        TradeSmartStream stream = Steady(broker, recorder);
        stream.SubscribeTouchline(Sbin);
        stream.SubscribeDepth(Sbin);
        Until(() => recorder.Of<DepthAck>().Count > 0, "dk");

        broker.Tick("NSE", "22", Fields(("lastPrice", 2100)));
        stream.UnsubscribeTouchline(Sbin);
        stream.UnsubscribeDepth(Sbin);
        Until(() => recorder.Messages.Any(m => m.T == "udk"), "udk");
        broker.Tick("NSE", "3045", Fields(("lastPrice", 805)));
        stream.SubscribePositions(); // a marker: a tick sent before would arrive before its acknowledgement
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");

        Assert.Contains(recorder.Messages, m => m.T == "uk");
        Assert.Empty(recorder.Of<TouchlineFeed>());
        Assert.Empty(recorder.Of<DepthFeed>());
    }

    [Fact]
    public void ATickRefusesAnUnknownFieldOrANonNumericValueAtOnce()
    {
        OfflineBroker broker = Broker();

        Assert.Contains("lastPrise", Assert.Throws<ArgumentException>(
            () => broker.Tick("NSE", "3045", Fields(("lastPrise", 1)))).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => broker.Tick("NSE", "3045", Fields(("lastPrice", "abc"))));
        Assert.Throws<ArgumentNullException>(() => broker.Tick("NSE", "3045", null!));
        Assert.Null(broker.State.Quote("NSE", "3045")); // nothing changed
    }

    // ------------------------------------------------------------------ stream drills

    [Fact]
    public void ADropMakesTheClientReconnectAndResubscribe()
    {
        OfflineBroker broker = Broker();
        var recorder = new Recorder();
        TradeSmartStream stream = Steady(broker, recorder);
        stream.SubscribeTouchline(Sbin);
        stream.SubscribeOrders();
        stream.SubscribePositions();
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");

        broker.DropStream();

        Until(() => recorder.Count("reconnect") >= 1, "the reconnect");
        Until(() => recorder.Of<TouchlineAck>().Count >= 2, "the touchline resubscription");
        Until(() => recorder.Of<PositionAck>().Count >= 2, "the positions resubscription");
        Assert.True(stream.ReconnectCount >= 1);
        broker.Tick("NSE", "3045", Fields(("lastPrice", 790)));
        Until(() => recorder.Of<TouchlineFeed>().Count > 0, "tf after the reconnect");
        string id = Client(broker).PlaceOrder(Buy, cancellationToken: Ct); // the order subscription was replayed too
        Until(() => recorder.Of<OrderUpdate>().Any(u => u.OrderId == id), "om after the reconnect");
    }

    [Fact]
    public void ARefusedLoginIsAnAuthenticationErrorAndOnlyTheNextLoginIsRefused()
    {
        OfflineBroker broker = Broker();
        broker.RefuseStreamLogin();
        TradeSmartStream refused = broker.Stream();
        _open.Add(refused);

        AuthenticationException error = Assert.Throws<AuthenticationException>(() => refused.Start());

        Assert.Equal("WebSocket", error.Endpoint);
        Assert.Equal(StreamState.CLOSED, refused.State);
        Started(broker.Stream(), new Recorder());
    }

    [Fact]
    public void SilenceIsDetectedAtTheHalfSecondHeartbeatAndResumeAnswersAgain()
    {
        OfflineBroker broker = Broker();
        var recorder = new Recorder();
        TradeSmartStream stream = Started(broker.Stream(), recorder);
        Until(() => stream.HeartbeatAcks >= 1, "a heartbeat ack");

        broker.SilenceStream();
        var silenced = Stopwatch.StartNew();
        Until(() => recorder.Count("disconnect") >= 1, "the silence detection");
        // 2 x 0.5 s of silence, plus at most one heartbeat interval and scheduling slack; at the default 30 s heartbeat
        // it would take a minute.
        Assert.True(silenced.Elapsed < TimeSpan.FromSeconds(10), "detected after " + silenced.Elapsed);

        broker.ResumeStream();
        Until(() => stream.State == StreamState.CONNECTED, "the reconnect");
        long acks = stream.HeartbeatAcks;
        Until(() => stream.HeartbeatAcks >= acks + 2, "heartbeat acks again");
        Assert.True(stream.ReconnectCount >= 1);
    }

    // ------------------------------------------------------------------ live option chain

    [Fact]
    public void ALiveOptionChainOverTheBrokerGetsRowsAndTicksAndSendsNoRestRequest()
    {
        OfflineBroker broker = Broker();
        DateOnly expiry = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        var tokens = new Dictionary<(decimal, string), string>();
        int next = 61000;
        foreach (decimal strike in (decimal[])[24900m, 25000m, 25100m])
        {
            foreach (string side in (string[])["CE", "PE"])
            {
                string token = (next++).ToString(System.Globalization.CultureInfo.InvariantCulture);
                tokens[(strike, side)] = token;
                broker.AddInstrument(new Instrument("NFO", token, "NIFTY" + strike + side)
                {
                    LotSize = 75,
                    InstrumentType = "OPTIDX",
                    Expiry = expiry,
                    Strike = strike,
                    OptionType = side,
                    Underlying = "NIFTY",
                });
                broker.SetQuote("NFO", token, Fields(("lastPrice", strike / 100m), ("oi", 1500)));
            }
        }

        var recorder = new Recorder();
        TradeSmartStream stream = Steady(broker, recorder);
        using LiveOptionChain chain = stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Expiry = expiry, Strike = 25000, Count = 1 });

        Assert.Equal([25000m, 25100m], chain.Strikes);
        Until(() => chain.Rows().Count == 4 && chain.Rows().All(r => r.LastPrice is not null), "the rows");
        Assert.Equal(250m, chain.Rows().Single(r => r is { Strike: 25000m, OptionType: "CE" }).LastPrice);
        Assert.Equal(1500m, chain.Rows()[0].OpenInterest);

        broker.Tick("NFO", tokens[(25000m, "CE")], Fields(("lastPrice", "260.5")));
        Until(() => chain.Rows().Single(r => r is { Strike: 25000m, OptionType: "CE" }).LastPrice == 260.5m, "the tick");

        Assert.Empty(chain.Snapshot().Missing);
        Assert.Empty(broker.Requests); // the script master download is the only HTTP traffic, never a REST call
    }

    /// <summary>Four SENSEX strikes, filed under <c>BSXOPT</c> as on BFO; returns their expiry.</summary>
    private static DateOnly AddSensex(OfflineBroker broker)
    {
        DateOnly expiry = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        string date = expiry.ToString("yyMMM", CultureInfo.InvariantCulture).ToUpperInvariant();
        int next = 62000;
        foreach (decimal strike in (decimal[])[84000m, 84100m, 84200m, 84300m])
        {
            foreach (string side in (string[])["CE", "PE"])
            {
                string token = (next++).ToString(CultureInfo.InvariantCulture);
                broker.AddInstrument(new Instrument("BFO", token, "SENSEX" + date + strike.ToString(CultureInfo.InvariantCulture) + side)
                {
                    LotSize = 20,
                    InstrumentType = "OPTIDX",
                    Expiry = expiry,
                    Strike = strike,
                    OptionType = side,
                    Underlying = "BSXOPT",
                });
            }
        }

        return expiry;
    }

    [Fact]
    public void ABfoLiveChainOpensByItsCommonNameAndRecentres()
    {
        OfflineBroker broker = Broker();
        DateOnly expiry = AddSensex(broker);
        TradeSmartStream stream = Steady(broker, new Recorder());
        using LiveOptionChain chain = stream.OptionChain(
            Exchange.BFO, " sensex ", new OptionChainParams { Expiry = expiry, Strike = 84000, Count = 1 });

        Assert.Equal("sensex", chain.Symbol); // as passed, trimmed: never the code found for it
        Assert.Equal([84000m, 84100m], chain.Strikes);
        Until(() => chain.Rows().Count == 4, "the rows");

        chain.Recenter(84200);

        Assert.Equal([84200m, 84300m], chain.Strikes);
        Assert.Equal("sensex", chain.Snapshot().Tradingsymbol);
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public async Task ABfoLiveChainOpensByItsCommonNameAndRecentresAsync()
    {
        OfflineBroker broker = Broker();
        DateOnly expiry = AddSensex(broker);
        TradeSmartStream stream = Steady(broker, new Recorder());
        await using LiveOptionChain chain = await stream.OptionChainAsync(
            Exchange.BFO, "Sensex", new OptionChainParams { Expiry = expiry, Strike = 84000, Count = 1 }, Ct);

        Assert.Equal([84000m, 84100m], chain.Strikes);

        await chain.RecenterAsync(84200, Ct);

        Assert.Equal([84200m, 84300m], chain.Strikes);
    }

    // ------------------------------------------------------------------ the stream server (RFC 6455, raw sockets)

    /// <summary>The stream server's port, read from a client the test disposes.</summary>
    private int WsPort(OfflineBroker broker) => new Uri(Client(broker).Config.WsUrl).Port;

    [Fact]
    public void TheStreamUrlIsALoopbackWebSocketUrlAndTheStreamUsesThePrivateFolder()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Assert.StartsWith("ws://127.0.0.1:", client.Config.WsUrl, StringComparison.Ordinal);
        Assert.EndsWith("/NorenWSAPI/", client.Config.WsUrl, StringComparison.Ordinal);
        Assert.Equal(broker.InstrumentsDir, client.Config.InstrumentsDir);
        Assert.True(Directory.Exists(broker.InstrumentsDir));
        Assert.Contains("tradesmart-offline-", broker.InstrumentsDir, StringComparison.Ordinal);
        Assert.Throws<ConfigurationException>(
            () => broker.Stream(new TradeSmartStreamOptions { Config = new ClientConfig { WsUrl = "wss://elsewhere.invalid" } }));
    }

    [Fact]
    public void TheHandshakeIsAnsweredWithTheAcceptKeyAndAnythingElseWith400()
    {
        OfflineBroker broker = Broker();
        int port = WsPort(broker);

        using (var peer = RawPeer.Open(port))
        {
            Assert.StartsWith("HTTP/1.1 101 ", peer.Head, StringComparison.Ordinal);
            Assert.Equal(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                + "Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n\r\n",
                peer.Head);
        }

        using (var plain = RawPeer.Open(port, "GET /NorenWSAPI/ HTTP/1.1\r\nHost: x\r\n\r\n"))
        {
            Assert.StartsWith("HTTP/1.1 400 ", plain.Head, StringComparison.Ordinal);
        }

        using (var post = RawPeer.Open(
            port, "POST / HTTP/1.1\r\nUpgrade: websocket\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n"))
        {
            Assert.StartsWith("HTTP/1.1 400 ", post.Head, StringComparison.Ordinal);
        }

        using (var noKey = RawPeer.Open(port, "GET / HTTP/1.1\r\nUpgrade: websocket\r\n\r\n"))
        {
            Assert.StartsWith("HTTP/1.1 400 ", noKey.Head, StringComparison.Ordinal);
        }

        using (var tooLong = new TcpClient())
        {
            tooLong.Connect(IPAddress.Loopback, port);
            tooLong.Client.ReceiveTimeout = (int)Wait.TotalMilliseconds;
            NetworkStream stream = tooLong.GetStream(); // once: GetStream refuses a socket the server already cut
            stream.Write(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nX: " + new string('a', 20_000) + "\r\n\r\n"));
            Assert.Empty(RawPeer.ReadToEnd(stream));
        }

        using (var early = new TcpClient()) // a client that stops mid-handshake
        {
            early.Connect(IPAddress.Loopback, port);
            early.Client.ReceiveTimeout = (int)Wait.TotalMilliseconds;
            NetworkStream stream = early.GetStream();
            stream.Write("GET / HTTP/1.1\r\n"u8);
            early.Client.Shutdown(SocketShutdown.Send);
            Assert.Empty(RawPeer.ReadToEnd(stream));
        }

        using var still = RawPeer.Open(port); // the server goes on
        still.SendText("{\"t\":\"h\"}");
        Assert.Equal("hk", Wire(still.ReadText())["t"]);
    }

    [Fact]
    public void TheServerSpeaksTheDocumentedProtocol()
    {
        OfflineBroker broker = Broker();
        broker.SetQuote("NSE", "3045", Fields(("lastPrice", "800.10")));
        using var peer = RawPeer.Open(WsPort(broker));

        peer.SendText("{\"t\":\"a\",\"uid\":\"OFFLINE01\",\"actid\":\"OFFLINE01\",\"source\":\"API\",\"accesstoken\":\"x\"}");
        Assert.Equal("t=ak,uid=OFFLINE01,s=OK", Shape(peer.ReadText()));

        peer.SendText("{\"t\":\"t\",\"k\":\"NSE|3045#NSE|9\"}");
        Assert.Equal("tk|NSE|3045|SBIN-EQ|800.10|0.05|1|2", Pick(peer.ReadText(), "t", "e", "tk", "ts", "lp", "ti", "ls", "pp"));
        Assert.Equal("tk|9||0.00|0", Pick(peer.ReadText(), "t", "tk", "ts", "lp", "v"));

        broker.Tick("NSE", "3045", Fields(("lastPrice", "801"), ("bid", "800.95")));
        string tf = peer.ReadText();
        Assert.Equal("tf|NSE|3045|801|800.95", Pick(tf, "t", "e", "tk", "lp", "bp1"));
        Assert.Matches("^[0-9]+$", (string)Wire(tf)["ft"]!);

        peer.SendText("{\"t\":\"d\",\"k\":\"NSE|3045\"}");
        Assert.Equal("dk|801|0.00|0", Pick(peer.ReadText(), "t", "lp", "sp5", "bq5"));
        broker.Tick("NSE", "3045", Fields(("lastPrice", "802")));
        Assert.Equal("tf", Pick(peer.ReadText(), "t"));
        Assert.Equal("df", Pick(peer.ReadText(), "t"));

        peer.SendText("{\"t\":\"ud\",\"k\":\"NSE|3045\"}");
        Assert.Equal("t=udk", Shape(peer.ReadText()));
        peer.SendText("{\"t\":\"u\",\"k\":\"NSE|3045#NSE|9\"}");
        Assert.Equal("t=uk,k=NSE|3045#NSE|9", Shape(peer.ReadText()));
        peer.SendText("{\"t\":\"o\",\"actid\":\"OFFLINE01\"}"); // no acknowledgement
        peer.SendText("{\"t\":\"p\",\"uid\":\"OFFLINE01\"}");
        Assert.Equal("t=pk,uid=OFFLINE01", Shape(peer.ReadText()));

        string id = Client(broker).PlaceOrder(Buy, cancellationToken: Ct);
        Assert.Equal("om|" + id + "|NewAck", Pick(peer.ReadText(), "t", "norenordno", "reporttype"));
        Assert.Equal("om|" + id + "|New", Pick(peer.ReadText(), "t", "norenordno", "reporttype"));
        broker.Fill(id, "800");
        Assert.Equal("om", Pick(peer.ReadText(), "t"));
        Assert.Equal("pm", Pick(peer.ReadText(), "t"));

        peer.SendText("{\"t\":\"uo\"}");
        Assert.Equal("t=uok", Shape(peer.ReadText()));
        peer.SendText("{\"t\":\"up\"}");
        Assert.Equal("t=upk", Shape(peer.ReadText()));
        broker.Tick("NSE", "3045", Fields(("lastPrice", "803")));
        Client(broker).PlaceOrder(Buy, cancellationToken: Ct);

        peer.SendText("{\"t\":\"h\"}"); // nothing else was sent since: the heartbeat ack is the next frame
        IReadOnlyDictionary<string, object?> hk = Wire(peer.ReadText());
        Assert.Equal("hk", hk["t"]);
        Assert.Matches("^[0-9]+$", (string)hk["ft"]!);
    }

    [Fact]
    public void TheDrillsRefuseOneLoginAndSilenceHeartbeats()
    {
        OfflineBroker broker = Broker();
        using var peer = RawPeer.Open(WsPort(broker));

        broker.RefuseStreamLogin();
        peer.SendText("{\"t\":\"a\",\"uid\":\"U1\"}");
        Assert.Equal("t=ak,uid=U1,s=Not_Ok", Shape(peer.ReadText()));
        peer.SendText("{\"t\":\"a\",\"uid\":\"U1\"}");
        Assert.Equal("OK", Wire(peer.ReadText())["s"]);

        broker.SilenceStream();
        peer.SendText("{\"t\":\"h\"}");
        peer.SendText("{\"t\":\"p\",\"uid\":\"U1\"}");
        Assert.Equal("pk", Wire(peer.ReadText())["t"]); // the silenced heartbeat got no answer
        broker.ResumeStream();
        peer.SendText("{\"t\":\"h\"}");
        Assert.Equal("hk", Wire(peer.ReadText())["t"]);
    }

    [Fact]
    public void FramesArePingedFragmentedBinaryAndOfEveryLength()
    {
        OfflineBroker broker = Broker();
        using var peer = RawPeer.Open(WsPort(broker));

        peer.Send(RawPeer.Frame(0x9, "hi"u8.ToArray()));
        Assert.Equal((0xA, "hi"), peer.ReadFrameText());
        peer.Send(RawPeer.Frame(0xA, "unasked"u8.ToArray())); // an unasked pong is ignored
        foreach (string ignored in (string[])["not json", "[1]", "{\"t\":\"zz\"}", "{\"x\":1}", "{\"t\":3}"])
        {
            peer.SendText(ignored);
        }

        peer.Send(RawPeer.Frame(0x1, "{\"t\":"u8.ToArray(), fin: false));
        peer.Send(RawPeer.Frame(0x9, "mid"u8.ToArray())); // a control frame between fragments
        peer.Send(RawPeer.Frame(0x0, "\"h\"}"u8.ToArray()));
        Assert.Equal((0xA, "mid"), peer.ReadFrameText());
        Assert.Equal("hk", Wire(peer.ReadText())["t"]);

        peer.Send(RawPeer.Frame(0x2, "{\"t\":\"h\"}"u8.ToArray()));
        Assert.Equal("hk", Wire(peer.ReadText())["t"]);
        foreach (int padding in (int[])[200, 70_000])
        {
            peer.SendText("{\"t\":\"h\",\"pad\":\"" + new string('x', padding) + "\"}");
            Assert.Equal("hk", Wire(peer.ReadText())["t"]);
        }

        peer.SendText("{\"t\":\"t\",\"k\":\"NSE|" + new string('9', 200) + "\"}"); // a reply of 126..65535 bytes
        Assert.Equal("tk", Wire(peer.ReadText())["t"]);

        peer.Send(RawPeer.Frame(0x8, [0x03, 0xE8, (byte)'b', (byte)'y', (byte)'e']));
        (int opcode, byte[] payload) = peer.ReadFrame();
        Assert.Equal((0x8, (byte)0x03, (byte)0xE8), (opcode, payload[0], payload[1]));
        Assert.Empty(RawPeer.ReadToEnd(peer.Stream)); // then the server closes the connection
    }

    [Theory]
    [InlineData("unmasked", 1002)]
    [InlineData("reserved bits", 1002)]
    [InlineData("continuation first", 1002)]
    [InlineData("text inside a message", 1002)]
    [InlineData("long ping", 1002)]
    [InlineData("fragmented ping", 1002)]
    [InlineData("unknown opcode", 1002)]
    [InlineData("frame too large", 1009)]
    [InlineData("message too large", 1009)]
    [InlineData("empty close", 1000)]
    [InlineData("one-byte close", 1002)]
    [InlineData("close 999", 1002)]
    [InlineData("close 1005", 1002)]
    [InlineData("close 1006", 1002)]
    [InlineData("close 1015", 1002)]
    [InlineData("close 2999", 1002)]
    [InlineData("close 5000", 1002)]
    [InlineData("close 1001", 1001)]
    [InlineData("close 1011", 1011)]
    [InlineData("close 3000", 3000)]
    [InlineData("close 4999", 4999)]
    public void AFrameThatBreaksTheRulesClosesTheConnectionWithItsCode(string what, int code)
    {
        OfflineBroker broker = Broker();
        using var peer = RawPeer.Open(WsPort(broker));
        byte[] half = new byte[600 * 1024];

        byte[][] frames = what switch
        {
            "unmasked" => [RawPeer.Frame(0x1, "{}"u8.ToArray(), masked: false)],
            "reserved bits" => [RawPeer.Frame(0x1, "{}"u8.ToArray(), rsv: 0x40)],
            "continuation first" => [RawPeer.Frame(0x0, "{}"u8.ToArray())],
            "text inside a message" => [RawPeer.Frame(0x1, "{"u8.ToArray(), fin: false), RawPeer.Frame(0x1, "}"u8.ToArray())],
            "long ping" => [RawPeer.Frame(0x9, new byte[126])],
            "fragmented ping" => [RawPeer.Frame(0x9, "x"u8.ToArray(), fin: false)],
            "unknown opcode" => [RawPeer.Frame(0x3, "x"u8.ToArray())],
            "frame too large" => [[0x81, 0xFF, 0, 0, 0, 0, 0, 0x20, 0, 0]], // 2 MiB announced, nothing sent
            "message too large" => [RawPeer.Frame(0x1, half, fin: false), RawPeer.Frame(0x0, half)],
            "one-byte close" => [RawPeer.Frame(0x8, [0x03])],
            _ when what.StartsWith("close ", StringComparison.Ordinal) => [CloseWith(int.Parse(what[6..], CultureInfo.InvariantCulture))],
            _ => [RawPeer.Frame(0x8, [])],
        };
        foreach (byte[] frame in frames)
        {
            peer.Send(frame);
        }

        (int opcode, byte[] payload) = peer.ReadFrame();
        Assert.Equal(0x8, opcode);
        Assert.Equal(code, (payload[0] << 8) | payload[1]);
    }

    /// <summary>A close frame with <paramref name="code"/> and a short reason.</summary>
    private static byte[] CloseWith(int code) => RawPeer.Frame(0x8, [(byte)(code >> 8), (byte)code, (byte)'x']);

    /// <summary>Dispose also ends a stream that was built but never started: it can never start afterwards.</summary>
    [Fact]
    public void DisposeAlsoEndsAStreamNeverStarted()
    {
        var broker = new OfflineBroker();
        TradeSmartStream stream = broker.Stream();

        broker.Dispose();

        TradeSmartException error = Assert.Throws<TradeSmartException>(() => stream.Start());
        Assert.Equal("stream already stopped; create a new TradeSmartStream", error.Message);
        stream.Dispose();
    }

    /// <summary><c>Tick</c> and <c>SetQuote</c> refuse a null exchange or token at once, and nothing changes.</summary>
    [Fact]
    public void TickAndSetQuoteRefuseANullExchangeOrToken()
    {
        OfflineBroker broker = Broker();
        Dictionary<string, object?> fields = Fields(("lastPrice", "1"));

        Assert.Equal("exchange", Assert.Throws<ArgumentNullException>(() => broker.Tick(null!, "3045", fields)).ParamName);
        Assert.Equal("token", Assert.Throws<ArgumentNullException>(() => broker.Tick("NSE", null!, fields)).ParamName);
        Assert.Equal("exchange", Assert.Throws<ArgumentNullException>(() => broker.SetQuote(null!, "3045", fields)).ParamName);
        Assert.Equal("token", Assert.Throws<ArgumentNullException>(() => broker.SetQuote("NSE", null!, fields)).ParamName);
    }

    [Fact]
    public void AClientThatNeverSendsItsHandshakeIsDisconnected()
    {
        using var server = new WsServer(new BrokerState("OFFLINE01"), TimeSpan.FromMilliseconds(200));
        using var silent = new TcpClient();
        silent.Connect(IPAddress.Loopback, new Uri(server.Url).Port);
        silent.Client.ReceiveTimeout = (int)Wait.TotalMilliseconds;

        Assert.Empty(RawPeer.ReadToEnd(silent.GetStream()));
    }

    [Fact]
    public void DisposeAndDropCutEveryConnectionAtEveryStep()
    {
        var server = new WsServer(new BrokerState("OFFLINE01"));
        int port = new Uri(server.Url).Port;
        using var dropped = RawPeer.Open(port);

        server.DropAll();
        Assert.Empty(RawPeer.ReadToEnd(dropped.Stream));

        using var connected = RawPeer.Open(port);
        connected.SendText("{\"t\":\"h\"}");
        Assert.Equal("hk", Wire(connected.ReadText())["t"]);
        using var waiting = new TcpClient(); // mid-handshake
        waiting.Connect(IPAddress.Loopback, port);
        waiting.Client.ReceiveTimeout = (int)Wait.TotalMilliseconds;
        NetworkStream waitingStream = waiting.GetStream();
        Until(() => server.ToString().Contains("2 connections", StringComparison.Ordinal), "both connections");

        server.Dispose();
        server.Dispose(); // idempotent

        Assert.Equal("WsServer(closed)", server.ToString());
        Assert.Empty(RawPeer.ReadToEnd(connected.Stream));
        Assert.Empty(RawPeer.ReadToEnd(waitingStream));
        using var refused = new TcpClient();
        Assert.ThrowsAny<SocketException>(() => refused.Connect(IPAddress.Loopback, port));
    }

    // ------------------------------------------------------------------ lifecycle (disposed while connected, or never)

    [Fact]
    public async Task DisposeWithAConnectedStreamEndsItWithinItsTimeoutAndRemovesTheFolder()
    {
        var broker = new OfflineBroker();
        string folder = broker.InstrumentsDir;
        Assert.True(Directory.Exists(folder));
        var recorder = new Recorder();
        TradeSmartStream stream = broker.Stream();
        recorder.Attach(stream);
        stream.Start();
        stream.SubscribeOrders();
        TradeSmartStream steady = broker.Stream(new TradeSmartStreamOptions { Config = SteadyConfig });
        await steady.StartAsync(Ct);
        // The first stream has the broker's 0.5 s heartbeat: a load-induced reconnect before Dispose is not Dispose's
        // doing, so only the events from Dispose on are checked.
        int before = recorder.Events.Count;

        var clock = Stopwatch.StartNew();
        broker.Dispose();

        Assert.True(clock.Elapsed < OfflineBroker.CloseTimeout + TimeSpan.FromSeconds(1), "Dispose took " + clock.Elapsed);
        Assert.Equal(StreamState.CLOSED, stream.State);
        Assert.Equal(StreamState.CLOSED, steady.State);
        Assert.False(Directory.Exists(folder));
        Until(() => recorder.Events.Contains("disconnect"), "the disconnect");
        Assert.DoesNotContain("reconnect", recorder.Events.Skip(before));
        Assert.DoesNotContain(recorder.Events, e => e.StartsWith("error", StringComparison.Ordinal));
        broker.Dispose(); // idempotent
        Assert.Contains("disposed", Assert.Throws<ObjectDisposedException>(() => broker.Stream()).Message, StringComparison.Ordinal);
        broker.Tick("NSE", "3045", Fields(("lastPrice", 1))); // reaches no stream
        broker.DropStream(); // the drills do nothing once disposed
        broker.RefuseStreamLogin();
        broker.SilenceStream();
        broker.ResumeStream();
    }

    [Fact]
    public async Task DisposeAsyncEndsTheStreamsToo()
    {
        var broker = new OfflineBroker();
        TradeSmartStream stream = broker.Stream();
        await stream.StartAsync(Ct);

        await broker.DisposeAsync();

        Assert.Equal(StreamState.CLOSED, stream.State);
        Assert.False(Directory.Exists(broker.InstrumentsDir));
    }

    [Fact]
    public void EveryBrokerThreadIsANamedBackgroundThreadAndNoneOutlivesDispose()
    {
        var broker = new OfflineBroker();
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
        TradeSmart client = broker.Client();
        var recorder = new Recorder();
        TradeSmartStream stream = Started(broker.Stream(new TradeSmartStreamOptions { Config = SteadyConfig }), recorder);
        stream.SubscribeOrders();
        // The order subscription has no acknowledgement of its own; frames are sent and answered in order, so the pk
        // proves the order subscription arrived before the order is placed (else the order's om can go to no subscriber).
        stream.SubscribePositions();
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");
        client.PlaceOrder(Buy, cancellationToken: Ct);
        Until(() => recorder.Of<OrderUpdate>().Count > 0, "om");

        IReadOnlyList<Thread> running = broker.LiveThreads();
        Assert.Contains(running, t => t.Name!.StartsWith("tradesmart-offline-stream", StringComparison.Ordinal));
        Assert.Contains(running, t => t.Name!.StartsWith("tradesmart-offline-broker", StringComparison.Ordinal));
        Assert.All(running, t =>
        {
            Assert.StartsWith("tradesmart-offline-", t.Name, StringComparison.Ordinal);
            try
            {
                Assert.True(t.IsBackground, t.Name + " is a foreground thread");
            }
            catch (ThreadStateException) when (!t.IsAlive)
            {
                // A short-lived thread (one request) can end between the snapshot and this check; an ended thread
                // cannot outlive Dispose, and the source scan below proves every SDK thread starts as a background one.
            }
        });

        broker.Dispose();
        client.Dispose();

        Assert.All(running, t => Assert.True(t.Join(TimeSpan.FromSeconds(5)), t.Name + " still runs"));
        Assert.Empty(broker.LiveThreads());
        Assert.Equal(StreamState.CLOSED, stream.State);
    }

    /// <summary>
    /// .NET cannot list another thread's foreground flag at run time, so the source is the proof that the SDK never
    /// starts a foreground thread: every <c>new Thread(...)</c> in the package sets <c>IsBackground = true</c>.
    /// </summary>
    [Fact]
    public void EveryThreadTheSdkStartsIsABackgroundThread()
    {
        string src = Path.Combine(RepoPaths.SdkRoot, "src");
        var created = new List<string>();
        foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(text, @"new Thread\([^;]*;"))
            {
                created.Add(Path.GetFileName(file));
                Assert.True(match.Value.Contains("IsBackground = true", StringComparison.Ordinal),
                    Path.GetFileName(file) + ": " + match.Value);
            }
        }

        Assert.Contains("WsServer.cs", created);
        Assert.Contains("HttpServer.cs", created);
        Assert.Contains("Connection.cs", created);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TradeSmart ClientOfAnUnreferencedBroker() => new OfflineBroker().Client();

    /// <summary>Uses the client of a broker nothing else refers to (after GC), then drops it; returns the folder.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string UseTheClientOfAnUnreferencedBroker()
    {
        TradeSmart client = ClientOfAnUnreferencedBroker();
        string folder = client.Config.InstrumentsDir!;
        CollectGarbage();
        Assert.True(Directory.Exists(folder));
        Assert.Empty(client.Orders());
        Assert.Empty(client.Instruments("NSE"));
        Assert.True(Directory.Exists(folder));
        client.Dispose();
        return folder;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (TradeSmartStream Stream, string Folder) StreamOfAnUnreferencedBroker()
    {
        var broker = new OfflineBroker();
        return (broker.Stream(), broker.InstrumentsDir);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string UseTheStreamOfAnUnreferencedBroker()
    {
        (TradeSmartStream stream, string folder) = StreamOfAnUnreferencedBroker();
        CollectGarbage();
        Assert.True(Directory.Exists(folder));
        var recorder = new Recorder();
        recorder.Attach(stream);
        stream.Start();
        stream.SubscribePositions();
        Until(() => recorder.Of<PositionAck>().Count > 0, "pk");
        stream.Stop();
        return folder;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string FolderOfADroppedBroker()
    {
        var broker = new OfflineBroker();
        using (TradeSmart client = broker.Client())
        {
            client.Orders();
        }

        Assert.True(Directory.Exists(broker.InstrumentsDir));
        return broker.InstrumentsDir;
    }

    [Fact]
    public void ABrokerKeptOnlyByItsClientStillWorksAndIsCleanedUpOnceTheClientIsGone()
    {
        string folder = UseTheClientOfAnUnreferencedBroker();

        UntilCollected(() => !Directory.Exists(folder), "the folder of a broker whose client is gone");
    }

    [Fact]
    public void ABrokerKeptOnlyByItsStreamStillWorksAndIsCleanedUpOnceTheStreamIsGone()
    {
        string folder = UseTheStreamOfAnUnreferencedBroker();

        UntilCollected(() => !Directory.Exists(folder), "the folder of a broker whose stream is gone");
    }

    [Fact]
    public void ABrokerDroppedWithoutDisposeHasItsFolderRemovedAfterGc()
    {
        string folder = FolderOfADroppedBroker();

        UntilCollected(() => !Directory.Exists(folder), "the folder of an undisposed broker");
    }

    // ------------------------------------------------------------------ raw WebSocket peer

    private static IReadOnlyDictionary<string, object?> Wire(string text) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(JsonReader.Parse(text));

    /// <summary>Every key and value of a JSON message, in order: <c>t=ak,uid=U1,s=OK</c>.</summary>
    private static string Shape(string text) => string.Join(",", Wire(text).Select(e => e.Key + "=" + e.Value));

    /// <summary>The values of <paramref name="keys"/>, <c>|</c>-joined.</summary>
    private static string Pick(string text, params string[] keys)
    {
        IReadOnlyDictionary<string, object?> message = Wire(text);
        return string.Join("|", keys.Select(key => message[key]));
    }

    /// <summary>A hand-written WebSocket client: masked frames out, server frames in, every read bounded by <see cref="Wait"/>.</summary>
    private sealed class RawPeer : IDisposable
    {
        private const string Handshake =
            "GET /NorenWSAPI/ HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
            + "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n";

        private readonly TcpClient _tcp;

        private RawPeer(TcpClient tcp, NetworkStream stream, string head)
        {
            _tcp = tcp;
            Head = head;
            Stream = stream;
        }

        public string Head { get; }

        /// <summary>The connection, taken once (<see cref="TcpClient.GetStream"/> refuses a socket the server cut).</summary>
        public NetworkStream Stream { get; }

        public static RawPeer Open(int port, string request = Handshake)
        {
            var tcp = new TcpClient { NoDelay = true };
            tcp.Connect(IPAddress.Loopback, port);
            tcp.Client.ReceiveTimeout = (int)Wait.TotalMilliseconds;
            NetworkStream stream = tcp.GetStream();
            stream.Write(Encoding.ASCII.GetBytes(request));
            var head = new StringBuilder();
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    break;
                }

                head.Append((char)b);
            }

            return new RawPeer(tcp, stream, head.ToString());
        }

        public static byte[] Frame(int opcode, byte[] payload, bool fin = true, bool masked = true, int rsv = 0)
        {
            var frame = new List<byte> { (byte)((fin ? 0x80 : 0) | rsv | opcode) };
            int mask = masked ? 0x80 : 0;
            if (payload.Length < 126)
            {
                frame.Add((byte)(mask | payload.Length));
            }
            else if (payload.Length < 65536)
            {
                frame.AddRange([(byte)(mask | 126), (byte)(payload.Length >> 8), (byte)payload.Length]);
            }
            else
            {
                frame.Add((byte)(mask | 127));
                for (int shift = 56; shift >= 0; shift -= 8)
                {
                    frame.Add((byte)((long)payload.Length >> shift));
                }
            }

            byte[] key = [0x37, 0xFA, 0x21, 0x3D];
            if (masked)
            {
                frame.AddRange(key);
            }

            for (int i = 0; i < payload.Length; i++)
            {
                frame.Add(masked ? (byte)(payload[i] ^ key[i & 3]) : payload[i]);
            }

            return [.. frame];
        }

        /// <summary>
        /// The bytes until the server ends the connection (a close or a reset); the test fails when it stays open for
        /// the whole read timeout.
        /// </summary>
        public static byte[] ReadToEnd(Stream stream)
        {
            using var all = new MemoryStream();
            byte[] buffer = new byte[4096];
            try
            {
                int read;
                while ((read = stream.Read(buffer)) > 0)
                {
                    all.Write(buffer, 0, read);
                }
            }
            catch (IOException e) when (e.InnerException is not SocketException { SocketErrorCode: SocketError.TimedOut })
            {
                // a reset counts as the end
            }

            return all.ToArray();
        }

        public void Send(byte[] frame) => Stream.Write(frame);

        public void SendText(string text) => Send(Frame(0x1, Encoding.UTF8.GetBytes(text)));

        public (int Opcode, byte[] Payload) ReadFrame()
        {
            byte[] head = Exactly(2);
            Assert.Equal(0x80, head[0] & 0xF0); // FIN, no reserved bits
            Assert.Equal(0, head[1] & 0x80); // a server frame is never masked
            long length = head[1] & 0x7F;
            if (length == 126)
            {
                byte[] more = Exactly(2);
                length = (more[0] << 8) | more[1];
            }
            else if (length == 127)
            {
                length = 0;
                foreach (byte b in Exactly(8))
                {
                    length = (length << 8) | b;
                }
            }

            return (head[0] & 0x0F, Exactly((int)length));
        }

        public (int Opcode, string Text) ReadFrameText()
        {
            (int opcode, byte[] payload) = ReadFrame();
            return (opcode, Encoding.UTF8.GetString(payload));
        }

        public string ReadText()
        {
            (int opcode, string text) = ReadFrameText();
            Assert.Equal(0x1, opcode);
            return text;
        }

        public void Dispose() => _tcp.Dispose();

        private byte[] Exactly(int count)
        {
            byte[] buffer = new byte[count];
            Stream.ReadExactly(buffer);
            return buffer;
        }
    }
}

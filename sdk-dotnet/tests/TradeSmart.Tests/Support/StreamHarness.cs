using System.Globalization;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// A public <see cref="TradeSmartStream"/> against a loopback <see cref="TestWebSocketServer"/>, its engine on a
/// <see cref="FakeClock"/> (heartbeats, liveness and back-off fire only when a test advances it; the jitter is 0, so the
/// first back-off is 0.5 s) and its logs in memory. The stream's own bounded waits (<c>Start</c>, <c>Stop</c>,
/// <c>CLOSE_TIMEOUT</c>) run on real time.
/// </summary>
internal sealed class StreamHarness : IAsyncDisposable
{
    public const string ClientId = "TEST123";
    public const string Token = "synthetic-token-5150";

    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(5.5));

    private int _markers;

    public StreamHarness(Func<ClientConfig, ClientConfig>? config = null)
    {
        var settings = new ClientConfig { WsUrl = Server.Url, LoggerFactory = Logs.CreateFactory() };
        Config = (config ?? (c => c))(settings);
        Stream = new TradeSmartStream(
            StreamCredentials.Of(ClientId, Token),
            Config,
            new StreamSeams(new SdkLog(Config.LoggerFactory), Clock, () => 0.0));
    }

    public TestWebSocketServer Server { get; } = new();

    public FakeClock Clock { get; } = new(Start);

    public InMemoryLoggerProvider Logs { get; } = new();

    public ClientConfig Config { get; }

    public TradeSmartStream Stream { get; }

    public static void WaitUntil(Func<bool> condition, string what)
    {
        if (!SpinWait.SpinUntil(condition, Wait))
        {
            Assert.Fail("timed out waiting for " + what);
        }
    }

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

    /// <summary>Sends <paramref name="frames"/>, then an <c>hk</c>, and waits until it was read (so every frame was).</summary>
    public void SendAndWaitRead(TestWebSocketServer.Peer peer, params string[] frames)
    {
        long acks = Stream.HeartbeatAcks;
        foreach (string frame in frames)
        {
            peer.SendText(frame);
        }

        peer.SendText("""{"t":"hk","ft":"1730966400"}""");
        WaitUntil(() => Stream.HeartbeatAcks > acks, "the frames to be read");
    }

    /// <summary>
    /// Sends an order update as a marker and waits until the stream's handlers ran for it. Handlers run on one callbacks
    /// thread in arrival order, so every message sent before the marker was delivered by then, with every handler it
    /// raised (a chain's <c>Updated</c> included): a negative check can assert at once instead of sleeping.
    /// </summary>
    public void WaitDelivered(TestWebSocketServer.Peer peer)
    {
        string id = "marker-" + Interlocked.Increment(ref _markers).ToString(CultureInfo.InvariantCulture);
        using var seen = new ManualResetEventSlim();
        EventHandler<OrderUpdate> handler = (_, update) =>
        {
            if (update.OrderId == id)
            {
                seen.Set();
            }
        };
        Stream.OrderUpdate += handler;
        try
        {
            peer.SendText("{\"t\":\"om\",\"norenordno\":\"" + id + "\"}");
            if (!seen.Wait(Wait))
            {
                Assert.Fail("timed out waiting for the delivery marker");
            }
        }
        finally
        {
            Stream.OrderUpdate -= handler;
        }
    }

    public List<LogLine> LinesAt(Microsoft.Extensions.Logging.LogLevel level) =>
        [.. Logs.Lines.Where(l => l.Level == level && l.Category == SdkLog.StreamName)];

    public async ValueTask DisposeAsync()
    {
        Task close = Stream.DisposeAsync().AsTask();
        for (int i = 0; i < 100 && !close.IsCompleted; i++)
        {
            await Task.WhenAny(close, Task.Delay(50));
            Clock.Advance(TimeSpan.FromSeconds(1));
        }

        await close.WaitAsync(Wait);
        await Server.DisposeAsync();
        Logs.Dispose();
    }
}

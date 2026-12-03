using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// A <see cref="TradeSmart"/> client wired for tests: the in-memory transport, a fake clock whose waits are instant
/// (<see cref="AdvancingSleeper"/>), an empty temp environment and an in-memory logger, so a test reads the requests
/// sent and the lines logged. Nothing touches the network or the machine's saved login.
/// </summary>
internal sealed partial class ClientHarness : IDisposable
{
    /// <summary>The synthetic client id of every harness client.</summary>
    public const string ClientId = "SYNTH01";

    /// <summary>A synthetic token.</summary>
    public const string Token = "synthetic-token";

    /// <summary>When every harness clock starts: 2026-11-30 09:30 UTC (15:00 IST, a trading day).</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);

    private readonly ILoggerFactory _factory;
    private int _logOffset;

    public ClientHarness(WaitMode sleeper = WaitMode.Advancing)
        : this(Start, null, sleeper)
    {
    }

    /// <summary>A harness whose clock starts at <paramref name="start"/>, in <paramref name="environment"/> (owned).</summary>
    public ClientHarness(DateTimeOffset start, TestEnvironment? environment = null, WaitMode sleeper = WaitMode.Advancing)
    {
        Clock = new FakeClock(start);
        Sleeper = sleeper == WaitMode.Advancing ? new AdvancingSleeper(Clock) : null;
        Logs = new InMemoryLoggerProvider();
        _factory = Logs.CreateFactory();
        Environment = environment ?? TestEnvironment.Create();
    }

    /// <summary>Which sleeper the client waits with.</summary>
    public enum WaitMode
    {
        /// <summary>Instant waits that move the fake clock (rate limits and back-off cost no real time).</summary>
        Advancing,

        /// <summary>The production sleeper on the fake clock: a wait blocks until a test advances the clock.</summary>
        FakeTimers,
    }

    public FakeClock Clock { get; }

    public AdvancingSleeper? Sleeper { get; }

    public InMemoryTransport Transport { get; } = new();

    public InMemoryLoggerProvider Logs { get; }

    public TestEnvironment Environment { get; }

    /// <summary>The INFO lines of <c>tradesmart.orders</c> since the last <see cref="ClearLogs"/>, without their time.</summary>
    public IReadOnlyList<string> OutcomeLines => [.. Lines(LogLevel.Information).Select(line => Elapsed().Replace(line, ""))];

    /// <summary>The WARNING lines of <c>tradesmart.orders</c> since the last <see cref="ClearLogs"/>.</summary>
    public IReadOnlyList<string> OutcomeWarnings => Lines(LogLevel.Warning);

    /// <summary>Every line of every logger since the last <see cref="ClearLogs"/>.</summary>
    public IReadOnlyList<LogLine> AllLines => [.. Logs.Lines.Skip(_logOffset)];

    /// <summary>A client with <paramref name="options"/>; its configuration logs to <see cref="Logs"/>.</summary>
    public TradeSmart Create(TradeSmartOptions? options = null, string clientId = ClientId)
    {
        options ??= new TradeSmartOptions { AccessToken = Token };
        ClientConfig config = (options.Config ?? ClientConfig.Default) with { LoggerFactory = _factory };
        return new TradeSmart(clientId, options with { Config = config }, Transport, Environment, Clock, Sleeper);
    }

    /// <summary>
    /// A client with the production transports (REST and the script-master download) instead of
    /// <see cref="Transport"/>, still on the harness's clock, environment and logs: for a loopback server.
    /// </summary>
    public TradeSmart CreateWithRealTransport(TradeSmartOptions? options = null, string clientId = ClientId)
    {
        options ??= new TradeSmartOptions { AccessToken = Token };
        ClientConfig config = (options.Config ?? ClientConfig.Default) with { LoggerFactory = _factory };
        return new TradeSmart(clientId, options with { Config = config }, null, Environment, Clock, Sleeper);
    }

    /// <summary>
    /// A client over <paramref name="transport"/> (a production transport with a test seam), still on the harness's
    /// clock, environment and logs.
    /// </summary>
    public TradeSmart CreateOver(Core.Transport.ITransport transport, TradeSmartOptions options, string clientId = ClientId)
    {
        ClientConfig config = (options.Config ?? ClientConfig.Default) with { LoggerFactory = _factory };
        return new TradeSmart(clientId, options with { Config = config }, transport, Environment, Clock, Sleeper);
    }

    /// <summary>The WARNING lines of <c>tradesmart.instruments</c> since the last <see cref="ClearLogs"/>.</summary>
    public IReadOnlyList<string> InstrumentsWarnings =>
        [.. AllLines.Where(line => line.Category == SdkLog.InstrumentsName && line.Level == LogLevel.Warning)
            .Select(line => line.Message)];

    /// <summary>Forgets the lines logged so far.</summary>
    public void ClearLogs() => _logOffset = Logs.Lines.Count;

    public void Dispose()
    {
        _factory.Dispose();
        Environment.Dispose();
    }

    [GeneratedRegex(@" in [0-9]+ ms\z")]
    private static partial Regex Elapsed();

    private List<string> Lines(LogLevel level) =>
        [.. AllLines.Where(line => line.Category == SdkLog.OrdersName && line.Level == level).Select(line => line.Message)];
}

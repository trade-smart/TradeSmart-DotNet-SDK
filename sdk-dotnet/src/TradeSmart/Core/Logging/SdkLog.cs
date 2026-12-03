using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TradeSmartOnline.Sdk.Core.Logging;

/// <summary>
/// The SDK's loggers: one <see cref="ILogger"/> per logger name of contract §13 (<see cref="LogCategory"/>), from the
/// application's <see cref="ILoggerFactory"/> (<c>ClientConfig.LoggerFactory</c>; by default
/// <see cref="NullLoggerFactory"/>, so nothing is logged). The SDK never configures logging.
/// </summary>
/// <remarks>
/// The <see cref="ILogger"/> objects are private: this class's methods are the only way to log, and every string they
/// take is redacted (<see cref="Redactor.Redact(string)"/>) before it reaches a logger, so the formatted text and the
/// structured values are both free of secrets (a test also checks that no library source outside <c>Core/Logging</c>
/// calls an <see cref="ILogger"/>). A log call never throws: whatever the logging backend throws is dropped, so a
/// failing logger can never disturb the call that logged (an order above all).
/// </remarks>
internal sealed class SdkLog
{
    /// <summary>The root logger name.</summary>
    public const string RootName = "tradesmart";

    /// <summary>The transport logger name.</summary>
    public const string TransportName = "tradesmart.transport";

    /// <summary>The order outcome logger name.</summary>
    public const string OrdersName = "tradesmart.orders";

    /// <summary>The stream logger name.</summary>
    public const string StreamName = "tradesmart.stream";

    /// <summary>The script-master logger name.</summary>
    public const string InstrumentsName = "tradesmart.instruments";

    /// <summary>The loggers, indexed by <see cref="LogCategory"/>.</summary>
    private readonly ILogger[] _loggers;

    /// <summary>Creates the loggers.</summary>
    /// <param name="loggerFactory">The application's factory; <see langword="null"/> logs nothing.</param>
    public SdkLog(ILoggerFactory? loggerFactory = null)
    {
        ILoggerFactory factory = loggerFactory ?? NullLoggerFactory.Instance;
        _loggers = [.. Names.Select(name => Create(factory, name))];
    }

    /// <summary>The logger names of contract §13, in <see cref="LogCategory"/> order: the root and its four children.</summary>
    public static IReadOnlyList<string> Names { get; } = [RootName, TransportName, OrdersName, StreamName, InstrumentsName];

    /// <summary>Loggers that log nothing.</summary>
    public static SdkLog None { get; } = new();

    private ILogger Orders => _loggers[(int)LogCategory.Orders];

    /// <summary>
    /// A wait as whole milliseconds for a log line, rounded up (a real wait never shows as 0 ms), at least 0 (any
    /// <see cref="TimeSpan"/> fits a <see langword="long"/> of milliseconds).
    /// </summary>
    /// <param name="wait">The wait.</param>
    /// <returns>The milliseconds.</returns>
    public static long WaitMilliseconds(TimeSpan wait) => (long)Math.Ceiling(Math.Max(0, wait.TotalMilliseconds));

    /// <summary>
    /// Whether <paramref name="category"/> writes lines at <paramref name="level"/>, so a caller can skip building an
    /// expensive text (a payload dump) that would not be written. <see langword="false"/> when the backend throws.
    /// </summary>
    public bool IsEnabled(LogCategory category, LogLevel level)
    {
        try
        {
            return _loggers[(int)category].IsEnabled(level);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The order outcome line (Information, <c>tradesmart.orders</c>, contract §5.6).</summary>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    /// <param name="result">One of <c>accepted</c>, <c>unknown</c>, <c>not_sent</c>, <c>rejected</c>.</param>
    /// <param name="idKey"><c>order_id</c>, or <c>al_id</c> for the GTT and OCO writes.</param>
    /// <param name="id">The id, or <c>-</c>.</param>
    /// <param name="elapsedMilliseconds">The time the call took.</param>
    public void OrderOutcome(string endpoint, string result, string idKey, string id, long elapsedMilliseconds)
    {
        try
        {
            ILogger logger = Orders;
            if (logger.IsEnabled(LogLevel.Information))
            {
                (string safeEndpoint, string safeResult, string safeKey, string safeId) =
                    (Redactor.Redact(endpoint), Redactor.Redact(result), Redactor.Redact(idKey), Redactor.Redact(id));
                LogMessages.OrderOutcome(logger, safeEndpoint, safeResult, safeKey, safeId, elapsedMilliseconds);
            }
        }
        catch (Exception)
        {
            // Dropped on purpose: a failing logger must never disturb the call that logged.
        }
    }

    /// <summary>The warning after an <c>OrderStatusUnknownException</c> (<c>tradesmart.orders</c>, contract §5.6).</summary>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="check">What to check: <c>orders()</c>, or <c>pending_gtts()</c> for the GTT and OCO writes.</param>
    public void OrderStatusUnknown(string endpoint, string check)
    {
        try
        {
            ILogger logger = Orders;
            if (logger.IsEnabled(LogLevel.Warning))
            {
                (string safeEndpoint, string safeCheck) = (Redactor.Redact(endpoint), Redactor.Redact(check));
                LogMessages.OrderStatusUnknown(logger, safeEndpoint, safeCheck);
            }
        }
        catch (Exception)
        {
            // Dropped on purpose (see OrderOutcome).
        }
    }

    /// <summary>The warning after a cancellation once the request was sent (<c>tradesmart.orders</c>, contract §5.6).</summary>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="check">What to check: <c>orders()</c>, or <c>pending_gtts()</c> for the GTT and OCO writes.</param>
    public void OutcomeUnknown(string endpoint, string check)
    {
        try
        {
            ILogger logger = Orders;
            if (logger.IsEnabled(LogLevel.Warning))
            {
                (string safeEndpoint, string safeCheck) = (Redactor.Redact(endpoint), Redactor.Redact(check));
                LogMessages.OutcomeUnknown(logger, safeEndpoint, safeCheck);
            }
        }
        catch (Exception)
        {
            // Dropped on purpose (see OrderOutcome).
        }
    }

    /// <summary>
    /// The summary line of a sliced order (<c>tradesmart.orders</c>, contract §5.7): Information for a complete call,
    /// Warning when it stopped, ended unknown or was interrupted; counts and quantities only.
    /// </summary>
    /// <param name="level">The level.</param>
    /// <param name="word">How the call ended, such as <c>complete</c> or <c>stopped (OrderRejectedException)</c>.</param>
    /// <param name="placed">The slices placed.</param>
    /// <param name="slices">The slices planned.</param>
    /// <param name="placedQuantity">The quantity placed.</param>
    /// <param name="unsentQuantity">The quantity not placed.</param>
    public void SlicedOrderSummary(
        LogLevel level, string word, int placed, int slices, long placedQuantity, long unsentQuantity)
    {
        try
        {
            ILogger logger = Orders;
            if (logger.IsEnabled(level))
            {
                string safeWord = Redactor.Redact(word);
                LogMessages.SlicedOrderSummary(logger, level, safeWord, placed, slices, placedQuantity, unsentQuantity);
            }
        }
        catch (Exception)
        {
            // Dropped on purpose (see OrderOutcome).
        }
    }

    /// <summary>Writes <paramref name="text"/>, redacted, to the <paramref name="category"/> logger at <paramref name="level"/>.</summary>
    /// <param name="category">The logger.</param>
    /// <param name="level">The level.</param>
    /// <param name="text">The text; it is redacted.</param>
    public void Write(LogCategory category, LogLevel level, string text)
    {
        try
        {
            ILogger logger = _loggers[(int)category];
            if (logger.IsEnabled(level))
            {
                string safeText = Redactor.Redact(text);
                LogMessages.Text(logger, level, safeText);
            }
        }
        catch (Exception)
        {
            // Dropped on purpose (see OrderOutcome).
        }
    }

    /// <summary>The logger called <paramref name="name"/>, or a no-op logger when the factory fails.</summary>
    private static ILogger Create(ILoggerFactory factory, string name)
    {
        try
        {
            return factory.CreateLogger(name);
        }
        catch (Exception)
        {
            return NullLogger.Instance;
        }
    }
}

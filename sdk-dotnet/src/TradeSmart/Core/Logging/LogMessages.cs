using Microsoft.Extensions.Logging;

namespace TradeSmartOnline.Sdk.Core.Logging;

/// <summary>
/// The SDK's log lines (the <c>LoggerMessage</c> source generator: AOT-safe, no boxing). Every string argument is
/// redacted by <see cref="SdkLog"/> before it gets here; call <see cref="SdkLog"/>, not these methods.
/// </summary>
internal static partial class LogMessages
{
    /// <summary>The order outcome line of contract §5.6: <c>&lt;Endpoint&gt; &lt;result&gt; order_id=&lt;id&gt; in &lt;ms&gt; ms</c>.</summary>
    [LoggerMessage(EventId = 1, EventName = "OrderOutcome", Level = LogLevel.Information,
        Message = "{Endpoint} {Result} {IdKey}={Id} in {ElapsedMilliseconds} ms")]
    public static partial void OrderOutcome(
        ILogger logger, string endpoint, string result, string idKey, string id, long elapsedMilliseconds);

    /// <summary>The warning after an <c>OrderStatusUnknownException</c> (contract §5.6).</summary>
    [LoggerMessage(EventId = 2, EventName = "OrderStatusUnknown", Level = LogLevel.Warning,
        Message = "{Endpoint}: order status unknown; check {Check} before acting")]
    public static partial void OrderStatusUnknown(ILogger logger, string endpoint, string check);

    /// <summary>The warning after a cancellation once the request was sent (contract §5.6).</summary>
    [LoggerMessage(EventId = 3, EventName = "OutcomeUnknown", Level = LogLevel.Warning,
        Message = "{Endpoint}: outcome unknown - check {Check}")]
    public static partial void OutcomeUnknown(ILogger logger, string endpoint, string check);

    /// <summary>A line of already-redacted text at <paramref name="level"/>.</summary>
    [LoggerMessage(EventId = 4, EventName = "Text", Message = "{Text}")]
    public static partial void Text(ILogger logger, LogLevel level, string text);

    /// <summary>The summary line of a sliced order (contract §5.7): counts and quantities only.</summary>
    [LoggerMessage(EventId = 5, EventName = "SlicedOrderSummary",
        Message = "place_sliced_order {Word}: {Placed}/{Slices} slices placed, quantity {PlacedQuantity} placed, {UnsentQuantity} unsent")]
    public static partial void SlicedOrderSummary(
        ILogger logger, LogLevel level, string word, int placed, int slices, long placedQuantity, long unsentQuantity);
}

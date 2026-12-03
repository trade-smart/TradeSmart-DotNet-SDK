using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>
/// The order outcome log (contract §5.6; logger <c>tradesmart.orders</c>).
/// </summary>
/// <remarks>
/// Only the order endpoints are logged, by name, also through <c>Request()</c>: the state-changing names of
/// <see cref="RequestNames"/> (<c>PlaceOrder</c>, <c>PlaceMultiOrder</c>, <c>ModifyOrder</c>, <c>CancelOrder</c>,
/// <c>ExitSNOOrder</c>, the GTT, OCO and iceberg writes) except <c>GenAcsTok</c>; not another endpoint a caller marks
/// state-changing. One Information line per call that reaches the logged block:
/// <c>&lt;Endpoint&gt; &lt;result&gt; order_id=&lt;id&gt; in &lt;ms&gt; ms</c> (<c>al_id=</c> for the GTT and OCO
/// writes), the result one of <c>accepted</c>, <c>unknown</c>, <c>not_sent</c>, <c>rejected</c> decided in that order.
/// <see cref="OrderStatusUnknownException"/> adds the Warning <c>&lt;Endpoint&gt;: order status unknown; check
/// orders() before acting</c>; a cancellation after the hand-over logs <c>unknown</c> with the Warning
/// <c>&lt;Endpoint&gt;: outcome unknown - check orders()</c> (<c>pending_gtts()</c> for the GTT and OCO writes). Never a
/// payload, price, symbol or token.
/// </remarks>
internal sealed class OutcomeLog(SdkLog log)
{
    /// <summary>The call returned: an accepted acknowledgement.</summary>
    public const string AcceptedWord = "accepted";

    /// <summary><see cref="OrderStatusUnknownException"/>, or a cancellation after the hand-over.</summary>
    public const string UnknownWord = "unknown";

    /// <summary>The request provably never reached the server.</summary>
    public const string NotSentWord = "not_sent";

    /// <summary>Any other SDK error after the request was sent.</summary>
    public const string RejectedWord = "rejected";

    /// <summary>The state-changing name that is not an order: a login.</summary>
    private const string GenAcsTok = "GenAcsTok";

    /// <summary>The payload key holding the order id when the acknowledgement has none.</summary>
    private const string OrderNumber = "norenordno";

    /// <summary>The id key of every line whose endpoint acknowledges no alert id.</summary>
    private const string OrderIdKey = "order_id";

    /// <summary>
    /// Whether <paramref name="endpoint"/>'s outcome is logged: every state-changing name of <see cref="RequestNames"/>
    /// except <c>GenAcsTok</c>. By name only.
    /// </summary>
    /// <param name="endpoint">A canonical endpoint name.</param>
    public static bool IsLogged(string endpoint) =>
        RequestNames.IsStateChanging(endpoint) && !string.Equals(endpoint, GenAcsTok, StringComparison.Ordinal);

    /// <summary>
    /// The word of a failed call: <c>unknown</c> for <see cref="OrderStatusUnknownException"/> whatever the send
    /// progress, else <c>not_sent</c> when nothing reached the server, else <c>rejected</c>.
    /// </summary>
    public static string WordOf(TradeSmartException error, bool sent) =>
        error is OrderStatusUnknownException ? UnknownWord : sent ? RejectedWord : NotSentWord;

    /// <summary>
    /// The id a line names: the acknowledged id when it is a non-blank string, stripped, and then only when it is visible
    /// ASCII (else <c>-</c>: the server's text cannot forge a line either); without one, the payload's <c>norenordno</c>
    /// (<c>al_id</c> for the GTT and OCO writes) when it is a non-empty string of visible ASCII, else <c>-</c>.
    /// </summary>
    /// <param name="endpoint">The canonical endpoint name.</param>
    /// <param name="payload">The wire payload.</param>
    /// <param name="ackId">The acknowledged id, or <see langword="null"/>.</param>
    public static string Id(string endpoint, IReadOnlyDictionary<string, object?> payload, string? ackId)
    {
        if (ackId is not null && !Whitespace.IsBlank(ackId))
        {
            string stripped = Whitespace.Strip(ackId);
            return IsVisibleAscii(stripped) ? stripped : "-";
        }

        return payload.TryGetValue(SuccessWords.AckField(endpoint) ?? OrderNumber, out object? value)
            && value is string text
            && text.Length > 0
            && IsVisibleAscii(text)
            ? text
            : "-";
    }

    /// <summary>Whether every character is visible ASCII (<c>!</c> to <c>~</c>): a line break cannot forge a line.</summary>
    private static bool IsVisibleAscii(string text)
    {
        foreach (char c in text)
        {
            if (c is < '!' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The Information line of an accepted call.</summary>
    public void Accepted(string endpoint, string id, TimeSpan elapsed) => Line(endpoint, AcceptedWord, id, elapsed);

    /// <summary>A failed call's line; <see cref="OrderStatusUnknownException"/> adds its Warning.</summary>
    /// <param name="endpoint">The canonical endpoint name.</param>
    /// <param name="error">The SDK exception the call ends with.</param>
    /// <param name="sent">Whether the request may have reached the server.</param>
    /// <param name="id">The id (<see cref="Id"/>).</param>
    /// <param name="elapsed">The time since the call started.</param>
    public void Failure(string endpoint, TradeSmartException error, bool sent, string id, TimeSpan elapsed)
    {
        string word = WordOf(error, sent);
        Line(endpoint, word, id, elapsed);
        if (word == UnknownWord)
        {
            log.OrderStatusUnknown(endpoint, SuccessWords.CheckHint(endpoint));
        }
    }

    /// <summary>
    /// A cancellation (or any other non-SDK exception) after the request was handed to the handler: <c>unknown</c> plus
    /// the Warning <c>&lt;Endpoint&gt;: outcome unknown - check orders()</c>.
    /// </summary>
    /// <param name="endpoint">The canonical endpoint name.</param>
    /// <param name="id">The id (<see cref="Id"/>).</param>
    /// <param name="elapsed">The time since the request was handed over.</param>
    public void Interrupted(string endpoint, string id, TimeSpan elapsed)
    {
        Line(endpoint, UnknownWord, id, elapsed);
        log.OutcomeUnknown(endpoint, SuccessWords.CheckHint(endpoint));
    }

    private void Line(string endpoint, string word, string id, TimeSpan elapsed) => log.OrderOutcome(
        endpoint,
        word,
        SuccessWords.AckField(endpoint) ?? OrderIdKey,
        id,
        (long)Math.Round(Math.Max(0, elapsed.TotalMilliseconds), MidpointRounding.ToEven));
}

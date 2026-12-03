using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The order and GTT book reads <c>OrderBook</c>, <c>SingleOrdHist</c>, <c>TradeBook</c>, <c>GetPendingGTTOrder</c>,
/// <c>GetTrgOi</c> and <c>GetEnabledGTTs</c> (contract §2.3, §4.3; Python <c>endpoints/orders.py</c> and
/// <c>endpoints/gtt.py</c>). The writes live in their own classes.
/// </summary>
internal static class OrderBookEndpoints
{
    private const string OrderBookName = "OrderBook";
    private const string SingleOrdHistName = "SingleOrdHist";
    private const string TradeBookName = "TradeBook";
    private const string PendingName = "GetPendingGTTOrder";
    private const string TriggeredName = "GetTrgOi";
    private const string EnabledName = "GetEnabledGTTs";

    /// <summary><c>Orders()</c>: <c>uid</c> only (the docs' examples and the live server; §2.3).</summary>
    public static CallSpec<IReadOnlyList<Order>> Orders(string uid, SdkLog log) => Reads.Read(
        OrderBookName,
        Reads.Payload(("uid", uid)),
        Expect.List,
        allowEmpty: true,
        Reads.List(OrderBookName, Reads.Context(log, OrderBookName), Order.Parse));

    /// <summary><c>OrderHistory(orderId)</c>: <c>uid</c>, <c>norenordno</c>.</summary>
    /// <exception cref="RequestValidationException">Field <c>norenordno</c>: the id is <see langword="null"/>.</exception>
    public static CallSpec<IReadOnlyList<OrderHistoryEntry>> OrderHistory(string uid, SdkLog log, string? orderId) =>
        Reads.Read(
            SingleOrdHistName,
            Reads.Payload(("uid", uid), ("norenordno", Reads.Text(orderId, "norenordno"))),
            Expect.List,
            allowEmpty: true,
            Reads.List(SingleOrdHistName, Reads.Context(log, SingleOrdHistName), OrderHistoryEntry.Parse));

    /// <summary><c>Trades()</c>: <c>uid</c>, <c>actid</c>.</summary>
    public static CallSpec<IReadOnlyList<Trade>> Trades(string uid, SdkLog log) => Reads.Read(
        TradeBookName,
        Reads.Payload(("uid", uid), ("actid", uid)),
        Expect.List,
        allowEmpty: true,
        Reads.List(TradeBookName, Reads.Context(log, TradeBookName), Trade.Parse));

    /// <summary><c>PendingGtts()</c>: <c>uid</c> only, as documented.</summary>
    public static CallSpec<IReadOnlyList<Gtt>> PendingGtts(string uid, SdkLog log) => Reads.Read(
        PendingName,
        Reads.Payload(("uid", uid)),
        Expect.List,
        allowEmpty: true,
        Reads.List(PendingName, Reads.Context(log, PendingName), Gtt.Parse));

    /// <summary><c>TriggeredGtts()</c>: <c>uid</c>, <c>actid</c>, as documented.</summary>
    public static CallSpec<IReadOnlyList<TriggeredGtt>> TriggeredGtts(string uid, SdkLog log) => Reads.Read(
        TriggeredName,
        Reads.Payload(("uid", uid), ("actid", uid)),
        Expect.List,
        allowEmpty: true,
        Reads.List(TriggeredName, Reads.Context(log, TriggeredName), TriggeredGtt.Parse));

    /// <summary><c>GttAlertTypes()</c>: <c>uid</c> only; the <c>ai_ts[].ai_t</c> values in the server's order.</summary>
    public static CallSpec<IReadOnlyList<string>> GttAlertTypes(string uid) => Reads.Read(
        EnabledName,
        Reads.Payload(("uid", uid)),
        Expect.Object,
        allowEmpty: true,
        AlertTypes);

    /// <summary>
    /// The alert families: "no data", <c>[]</c> and an <c>Ok</c> object without <c>ai_ts</c> (or with
    /// <see langword="null"/>) are none; anything else that is not a list of objects with a text <c>ai_t</c> is a
    /// <see cref="ResponseParseException"/>.
    /// </summary>
    private static IReadOnlyList<string> AlertTypes(Classified result, ResponseInfo response)
    {
        if (result is Classified.Empty or Classified.Ok { Body: IReadOnlyList<object?> { Count: 0 } })
        {
            return [];
        }

        if (result is not Classified.Ok { Body: IReadOnlyDictionary<string, object?> body })
        {
            throw BadAlertTypes(response);
        }

        if (!body.TryGetValue("ai_ts", out object? items) || items is null)
        {
            return [];
        }

        if (items is not IReadOnlyList<object?> list)
        {
            throw BadAlertTypes(response);
        }

        string[] families = new string[list.Count];
        for (int i = 0; i < families.Length; i++)
        {
            families[i] = list[i] is IReadOnlyDictionary<string, object?> entry && entry.TryGetValue("ai_t", out object? family)
                && family is string text
                ? text
                : throw BadAlertTypes(response);
        }

        return Array.AsReadOnly(families);
    }

    private static ResponseParseException BadAlertTypes(ResponseInfo response) =>
        Reads.ParseError(EnabledName, "ai_ts must be a list of objects with a text ai_t", response);
}

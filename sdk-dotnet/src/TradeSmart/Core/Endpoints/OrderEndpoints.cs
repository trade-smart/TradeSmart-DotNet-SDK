using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Validation;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The order writes <c>PlaceOrder</c>, <c>ModifyOrder</c>, <c>CancelOrder</c> and <c>ExitSNOOrder</c>, and the read
/// <c>GetOrderMargin</c> (contract §2.3, §2.4, §5.2, §5.4; Python <c>endpoints/orders.py</c>). The order book reads live
/// in <see cref="OrderBookEndpoints"/>. The writes are state-changing: sent at most once, never retried, an ambiguous
/// outcome is <see cref="OrderStatusUnknownException"/>. Each method validates and builds the payload before it returns
/// the spec, so a <see cref="RequestValidationException"/> comes before the call path (no outcome line).
/// </summary>
internal static class OrderEndpoints
{
    private const string PlaceOrderName = "PlaceOrder";
    private const string ModifyOrderName = "ModifyOrder";
    private const string CancelOrderName = "CancelOrder";
    private const string ExitSnoOrderName = "ExitSNOOrder";
    private const string GetOrderMarginName = "GetOrderMargin";
    private const string OrderNumber = "norenordno";

    /// <summary>
    /// <c>PlaceOrder(p)</c>: the acknowledgement's <c>norenordno</c> as received (not trimmed); a missing or blank one
    /// is <see cref="OrderStatusUnknownException"/>. The per-call algo id, else the configured one, is sent.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static CallSpec<string> PlaceOrder(string uid, string? configAlgoId, SdkLog log, PlaceOrderParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        OrderedMap payload = OrderValidation.PlaceOrder(uid, parameters, configAlgoId);
        return Write(PlaceOrderName, payload, log, (ack, _, response) =>
            ack.OrderId is { } id && !Whitespace.IsBlank(id) ? id : throw UnknownAck(PlaceOrderName, response));
    }

    /// <summary>
    /// <c>ModifyOrder(orderId, p)</c>: the acknowledgement's <c>norenordno</c>, else its <c>result</c>, else
    /// <paramref name="orderId"/> (the acknowledged values trimmed, a blank one skipped; Python
    /// <c>modify_ack_order_id</c>).
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static CallSpec<string> ModifyOrder(
        string uid, string? configAlgoId, SdkLog log, string? orderId, ModifyOrderParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        OrderedMap payload = OrderValidation.ModifyOrder(uid, orderId, parameters, configAlgoId);
        string sent = (string)payload[OrderNumber]!;
        return Write(ModifyOrderName, payload, log, (ack, body, _) =>
            AckText(ack.OrderId) ?? (body.TryGetValue("result", out object? result) ? AckText(result) : null) ?? sent);
    }

    /// <summary><c>CancelOrder(orderId)</c>: returns <paramref name="orderId"/>.</summary>
    /// <exception cref="RequestValidationException">On <c>norenordno</c>.</exception>
    public static CallSpec<string> CancelOrder(string uid, SdkLog log, string? orderId)
    {
        OrderedMap payload = OrderValidation.CancelOrder(uid, orderId);
        string sent = (string)payload[OrderNumber]!;
        return Write(CancelOrderName, payload, log, (_, _, _) => sent);
    }

    /// <summary><c>ExitOrder(orderId, product)</c>: <c>ExitSNOOrder</c>; returns <paramref name="orderId"/>.</summary>
    /// <exception cref="RequestValidationException">The id is empty or the product is not CO or BO.</exception>
    public static CallSpec<string> ExitOrder(string uid, SdkLog log, string? orderId, Product product)
    {
        OrderedMap payload = OrderValidation.ExitOrder(uid, orderId, product);
        string sent = (string)payload[OrderNumber]!;
        return Write(ExitSnoOrderName, payload, log, (_, _, _) => sent);
    }

    /// <summary><c>OrderMargin(p)</c>: <c>GetOrderMargin</c>, a read (retried like every read).</summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static CallSpec<OrderMargin> OrderMargin(string uid, SdkLog log, OrderMarginParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return Reads.Read(
            GetOrderMarginName,
            OrderValidation.OrderMargin(uid, parameters),
            Expect.Object,
            allowEmpty: false,
            Reads.Object(
                GetOrderMarginName,
                Reads.Context(log, GetOrderMarginName),
                global::TradeSmartOnline.Sdk.Models.OrderMargin.Parse)); // the method OrderMargin hides the type here
    }

    /// <summary>
    /// An order write: state-changing (never retried), the object acknowledgement parsed as <see cref="OrderAck"/> (one
    /// that cannot be parsed is an unknown outcome: the engine maps the parse failure, contract §4.1, §13). The outcome
    /// line names the acknowledgement's <c>norenordno</c>, else the payload's (contract §5.6), whatever the method
    /// returns.
    /// </summary>
    private static CallSpec<string> Write(
        string endpoint,
        OrderedMap payload,
        SdkLog log,
        Func<OrderAck, IReadOnlyDictionary<string, object?>, ResponseInfo, string> result)
    {
        // One spec per call: the decoder hands the acknowledged order number to the outcome line.
        string? acknowledged = null;
        return new CallSpec<string>(
            endpoint,
            payload,
            (classified, response) =>
            {
                if (classified is not Classified.Ok { Body: IReadOnlyDictionary<string, object?> body })
                {
                    throw UnknownAck(endpoint, response);
                }

                var ack = OrderAck.Parse(body, Reads.Context(log, endpoint));
                acknowledged = ack.OrderId;
                return result(ack, body, response);
            },
            stateChanging: true,
            ackId: _ => acknowledged);
    }

    /// <summary>The server accepted the request but its acknowledgement is unusable: an unknown outcome.</summary>
    private static OrderStatusUnknownException UnknownAck(string endpoint, ResponseInfo response) => new(
        endpoint,
        endpoint + " was accepted by the server (stat Ok) but the acknowledgement could not be parsed or carried no"
            + " order number; check orders()/order_history() before acting",
        response.HttpStatus,
        response.BodyText);

    /// <summary>A non-blank text or integer acknowledgement value, trimmed (Python <c>_ack_text</c>), else null.</summary>
    private static string? AckText(object? value)
    {
        string? text = value switch
        {
            string s => s,
            JsonNumber n when IsInteger(n.Text) => n.Text,
            _ => null,
        };
        return text is null || Whitespace.IsBlank(text) ? null : Whitespace.Strip(text);
    }

    private static bool IsInteger(string text)
    {
        ReadOnlySpan<char> digits = text.StartsWith('-') ? text.AsSpan(1) : text;
        return digits.Length > 0 && digits.IndexOfAnyExceptInRange('0', '9') < 0;
    }
}

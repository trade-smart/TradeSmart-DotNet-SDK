using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// The calls the shared vectors name (<c>outcome_words.json</c>, <c>transport_failures.json</c>), run on a client in the
/// blocking or the async form, and the contract's name of what a call threw.
/// </summary>
/// <remarks>
/// The <c>request_*</c> calls go through the public <c>Request</c>, <c>limits</c> through <c>Margins</c>, and the order,
/// GTT and OCO writes (<c>place_order</c>, ..., <c>cancel_oco</c>) through their typed methods with valid synthetic
/// parameters. <c>place_order_invalid</c> is a <c>PlaceOrder</c> with quantity 0: the
/// <see cref="RequestValidationException"/> is raised while the call is built, before the call path (no outcome line).
/// </remarks>
internal static class VectorCalls
{
    private const string OrderId = "26111000000001";
    private const string GttAlertId = "26111200000010";
    private const string OcoAlertId = "26111800000001";

    private static readonly PlaceOrderParams MarketOrder = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.MIS,
        OrderType = OrderType.MARKET,
    };

    private static readonly ModifyOrderParams LimitModify = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        Quantity = 1,
        OrderType = OrderType.LIMIT,
        Price = "101.10",
        Product = Product.MIS,
        Validity = Validity.DAY,
    };

    private static readonly PlaceGttParams GttPlace = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        AlertType = GttAlertType.LTP_ABOVE,
        TriggerValue = "1500",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Tag = "synthetic",
        Price = "1500",
    };

    private static readonly ModifyGttParams GttModify = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        AlertType = GttAlertType.LTP_ABOVE,
        TriggerValue = "1500",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Tag = "synthetic",
        Price = "1500",
        Validity = Validity.DAY,
        AlertValidity = GttValidity.GTT,
    };

    private static readonly OcoLeg StopLoss = new() { TriggerValue = "1600", Price = "1600" };

    private static readonly OcoLeg Target = new() { TriggerValue = "1400", Price = "1400" };

    private static readonly PlaceOcoParams OcoPlace = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        TransactionType = TransactionType.BUY,
        Quantity = 1,
        Product = Product.CNC,
        StopLoss = StopLoss,
        Target = Target,
        AlertValidity = GttValidity.DAY,
    };

    private static readonly ModifyOcoParams OcoModify = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        TransactionType = TransactionType.BUY,
        Quantity = 1,
        Product = Product.CNC,
        StopLoss = StopLoss,
        Target = Target,
        Validity = Validity.DAY,
        AlertValidity = GttValidity.DAY,
    };

    /// <summary>Runs <paramref name="call"/> in the blocking form.</summary>
    public static object? Run(TradeSmart client, string call, CancellationToken cancellationToken = default)
    {
        if (AsRequest(call) is { } request)
        {
            return client.Request(request.Endpoint, request.Payload, request.Parameters, cancellationToken);
        }

        return call switch
        {
            "limits" => client.Margins(cancellationToken),
            "place_order" => client.PlaceOrder(MarketOrder, cancellationToken),
            "place_order_invalid" => client.PlaceOrder(MarketOrder with { Quantity = 0 }, cancellationToken),
            "modify_order" => client.ModifyOrder(OrderId, LimitModify, cancellationToken),
            "cancel_order" => client.CancelOrder(OrderId, cancellationToken),
            "exit_order" => client.ExitOrder(OrderId, Product.BO, cancellationToken),
            "place_gtt" => client.PlaceGtt(GttPlace, cancellationToken),
            "modify_gtt" => client.ModifyGtt(GttAlertId, GttModify, cancellationToken),
            "cancel_gtt" => client.CancelGtt(GttAlertId, cancellationToken),
            "place_oco" => client.PlaceOco(OcoPlace, cancellationToken),
            "modify_oco" => client.ModifyOco(OcoAlertId, OcoModify, cancellationToken),
            "cancel_oco" => client.CancelOco(OcoAlertId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "not a vector call"),
        };
    }

    /// <summary>Runs <paramref name="call"/> in the async form.</summary>
    public static async Task<object?> RunAsync(TradeSmart client, string call, CancellationToken cancellationToken = default)
    {
        if (AsRequest(call) is { } request)
        {
            return await client.RequestAsync(request.Endpoint, request.Payload, request.Parameters, cancellationToken);
        }

        return call switch
        {
            "limits" => await client.MarginsAsync(cancellationToken),
            "place_order" => await client.PlaceOrderAsync(MarketOrder, cancellationToken),
            "place_order_invalid" => await client.PlaceOrderAsync(MarketOrder with { Quantity = 0 }, cancellationToken),
            "modify_order" => await client.ModifyOrderAsync(OrderId, LimitModify, cancellationToken),
            "cancel_order" => await client.CancelOrderAsync(OrderId, cancellationToken),
            "exit_order" => await client.ExitOrderAsync(OrderId, Product.BO, cancellationToken),
            "place_gtt" => await client.PlaceGttAsync(GttPlace, cancellationToken),
            "modify_gtt" => await client.ModifyGttAsync(GttAlertId, GttModify, cancellationToken),
            "cancel_gtt" => await client.CancelGttAsync(GttAlertId, cancellationToken),
            "place_oco" => await client.PlaceOcoAsync(OcoPlace, cancellationToken),
            "modify_oco" => await client.ModifyOcoAsync(OcoAlertId, OcoModify, cancellationToken),
            "cancel_oco" => await client.CancelOcoAsync(OcoAlertId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "not a vector call"),
        };
    }

    /// <summary>The contract's name of <paramref name="error"/> (<c>OrderStatusUnknownError</c>, <c>KeyboardInterrupt</c>).</summary>
    public static string ErrorName(Exception error) => error switch
    {
        OperationCanceledException => "KeyboardInterrupt",
        _ when error.GetType() == typeof(ApiException) => "APIError",
        TradeSmartException => error.GetType().Name.Replace("Exception", "Error", StringComparison.Ordinal),
        _ => error.GetType().Name,
    };

    private static RequestCall? AsRequest(string call) => call switch
    {
        "request_place_order" => new("placeorder", Payload(("exch", "NSE")), new RequestParams { StateChanging = true }),
        "request_place_gtt" => new("placegttorder", Payload(("exch", "NSE")), new RequestParams { StateChanging = false }),
        "request_cancel_gtt" => new(
            "CANCELGTTORDER", Payload(("al_id", "26111200000099")), new RequestParams { StateChanging = false }),
        "request_cancel_oco" => new(
            "CANCELOCOORDER", Payload(("al_id", "26111800000099")), new RequestParams { StateChanging = false }),
        "request_place_iceberg" => new("placeicebergorder", Payload(("exch", "NSE")), new RequestParams { StateChanging = false }),
        "request_order_book_state_changing" => new(
            "OrderBook", Payload(), new RequestParams { StateChanging = true, Expect = Expect.List }),
        _ => null,
    };

    private static Dictionary<string, object?> Payload(params (string Key, object? Value)[] entries)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string key, object? value) in entries)
        {
            payload[key] = value;
        }

        return payload;
    }

    private sealed record RequestCall(string Endpoint, Dictionary<string, object?> Payload, RequestParams Parameters);
}

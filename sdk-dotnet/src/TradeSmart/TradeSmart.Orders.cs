using TradeSmartOnline.Sdk.Core.Endpoints;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk;

/// <content>
/// The order, GTT and OCO writes and the order margin (contract §2.3, §2.4, §2.8, §2.9, §5.2-5.6). The parameters are
/// checked before anything is sent (<see cref="RequestValidationException"/>, its entries named by their wire keys;
/// nothing is sent and no outcome line is logged). A write is sent <b>at most once</b> and never retried: when the
/// outcome is ambiguous it throws <see cref="OrderStatusUnknownException"/>, and the caller checks <c>Orders()</c>
/// (<c>PendingGtts()</c> for the GTT and OCO writes) before acting; it must never resend automatically. A definite
/// refusal is <see cref="OrderRejectedException"/>. Each write logs one outcome line on <c>tradesmart.orders</c>.
/// </content>
public sealed partial class TradeSmart
{
    /// <summary>Places an order (<c>PlaceOrder</c>).</summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">
    /// Cancels the call: before the request is handed over nothing is sent; after it, the order may be live (logged
    /// <c>unknown</c>) and is never resent.
    /// </param>
    /// <returns>The order number (<c>norenordno</c>) as received. It means TradeSmart accepted the request, not that the
    /// order is open: the final state is in <c>Orders()</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The order may have been placed; check <c>Orders()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the order.</exception>
    public string PlaceOrder(PlaceOrderParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(OrderEndpoints.PlaceOrder(ClientId, Config.AlgoId, Engine.Log, parameters), cancellationToken);

    /// <summary>The async form of <see cref="PlaceOrder"/>.</summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The order number as received.</returns>
    public async Task<string> PlaceOrderAsync(
        PlaceOrderParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OrderEndpoints.PlaceOrder(ClientId, Config.AlgoId, Engine.Log, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Modifies an open order (<c>ModifyOrder</c>).</summary>
    /// <param name="orderId">The order number (<c>norenordno</c>), non-empty.</param>
    /// <param name="parameters">The order's fields as they should be.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged order number, else the acknowledgement's <c>result</c>, else <paramref name="orderId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The modify may have been applied; check <c>Orders()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the modify.</exception>
    public string ModifyOrder(
        string orderId, ModifyOrderParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(
            OrderEndpoints.ModifyOrder(ClientId, Config.AlgoId, Engine.Log, orderId, parameters), cancellationToken);

    /// <summary>The async form of <see cref="ModifyOrder"/>.</summary>
    /// <param name="orderId">The order number, non-empty.</param>
    /// <param name="parameters">The order's fields as they should be.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The order number (as <see cref="ModifyOrder"/>).</returns>
    public async Task<string> ModifyOrderAsync(
        string orderId, ModifyOrderParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OrderEndpoints.ModifyOrder(ClientId, Config.AlgoId, Engine.Log, orderId, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Cancels an open order (<c>CancelOrder</c>). An accepted cancel can still be refused moments later (an order that
    /// is no longer open): the final state is in <c>Orders()</c>.
    /// </summary>
    /// <param name="orderId">The order number (<c>norenordno</c>), non-empty.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns><paramref name="orderId"/>.</returns>
    /// <exception cref="RequestValidationException">Field <c>norenordno</c>: the id is empty; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The cancel may have been applied; check <c>Orders()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the cancel.</exception>
    public string CancelOrder(string orderId, CancellationToken cancellationToken = default) =>
        Engine.Call(OrderEndpoints.CancelOrder(ClientId, Engine.Log, orderId), cancellationToken);

    /// <summary>The async form of <see cref="CancelOrder"/>.</summary>
    /// <param name="orderId">The order number, non-empty.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns><paramref name="orderId"/>.</returns>
    public async Task<string> CancelOrderAsync(string orderId, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OrderEndpoints.CancelOrder(ClientId, Engine.Log, orderId), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Exits a cover or bracket order (<c>ExitSNOOrder</c>).</summary>
    /// <param name="orderId">The order number (<c>norenordno</c>), non-empty.</param>
    /// <param name="product">The order's product: <see cref="Product.CO"/> or <see cref="Product.BO"/>.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns><paramref name="orderId"/>.</returns>
    /// <exception cref="RequestValidationException">The id is empty or the product is not CO or BO; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The exit may have been applied; check <c>Orders()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the exit.</exception>
    public string ExitOrder(string orderId, Product product, CancellationToken cancellationToken = default) =>
        Engine.Call(OrderEndpoints.ExitOrder(ClientId, Engine.Log, orderId, product), cancellationToken);

    /// <summary>The async form of <see cref="ExitOrder"/>.</summary>
    /// <param name="orderId">The order number, non-empty.</param>
    /// <param name="product">The order's product: CO or BO.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns><paramref name="orderId"/>.</returns>
    public async Task<string> ExitOrderAsync(
        string orderId, Product product, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OrderEndpoints.ExitOrder(ClientId, Engine.Log, orderId, product), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// The margin an order would need (<c>GetOrderMargin</c>). A read: retried like every read, nothing is placed.
    /// </summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The margin.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid; nothing was sent.</exception>
    public OrderMargin OrderMargin(OrderMarginParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(OrderEndpoints.OrderMargin(ClientId, Engine.Log, parameters), cancellationToken);

    /// <summary>The async form of <see cref="OrderMargin"/>.</summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The margin.</returns>
    public async Task<OrderMargin> OrderMarginAsync(
        OrderMarginParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OrderEndpoints.OrderMargin(ClientId, Engine.Log, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Places a GTT (<c>PlaceGTTOrder</c>). A GTT whose condition is already true fires at once and places a real order.
    /// </summary>
    /// <param name="parameters">The GTT.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The alert id (<c>al_id</c>) as received.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid (an OCO alert type included); nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The GTT may exist; check <c>PendingGtts()</c> by its tag.</exception>
    /// <exception cref="OrderRejectedException">The server refused the GTT.</exception>
    public string PlaceGtt(PlaceGttParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(GttEndpoints.PlaceGtt(ClientId, Engine.Log, parameters), cancellationToken);

    /// <summary>The async form of <see cref="PlaceGtt"/>.</summary>
    /// <param name="parameters">The GTT.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The alert id as received.</returns>
    public async Task<string> PlaceGttAsync(PlaceGttParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                GttEndpoints.PlaceGtt(ClientId, Engine.Log, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Modifies a pending GTT (<c>ModifyGTTOrder</c>), sending every field again. A modify that makes the condition true
    /// fires the GTT at once.
    /// </summary>
    /// <param name="alertId">The alert id (<c>al_id</c>), non-blank.</param>
    /// <param name="parameters">The whole GTT, the validities included (no defaults).</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received (it may differ from <paramref name="alertId"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The modify may have been applied; check <c>PendingGtts()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the modify (<c>Invalid Oi</c> included).</exception>
    public string ModifyGtt(
        string alertId, ModifyGttParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(GttEndpoints.ModifyGtt(ClientId, Engine.Log, alertId, parameters), cancellationToken);

    /// <summary>The async form of <see cref="ModifyGtt"/>.</summary>
    /// <param name="alertId">The alert id, non-blank.</param>
    /// <param name="parameters">The whole GTT.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received.</returns>
    public async Task<string> ModifyGttAsync(
        string alertId, ModifyGttParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                GttEndpoints.ModifyGtt(ClientId, Engine.Log, alertId, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Cancels a GTT that has not triggered (<c>CancelGTTOrder</c>).</summary>
    /// <param name="alertId">The alert id (<c>al_id</c>), non-blank.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received.</returns>
    /// <exception cref="RequestValidationException">Field <c>al_id</c>: the id is blank; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The cancel may have been applied; check <c>PendingGtts()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the cancel (<c>Invalid Oi</c> included).</exception>
    public string CancelGtt(string alertId, CancellationToken cancellationToken = default) =>
        Engine.Call(GttEndpoints.CancelGtt(ClientId, Engine.Log, alertId), cancellationToken);

    /// <summary>The async form of <see cref="CancelGtt"/>.</summary>
    /// <param name="alertId">The alert id, non-blank.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received.</returns>
    public async Task<string> CancelGttAsync(string alertId, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                GttEndpoints.CancelGtt(ClientId, Engine.Log, alertId), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Places an OCO, a stop-loss and a target on one position (<c>PlaceOCOOrder</c>). A trigger already crossed may
    /// fire at once.
    /// </summary>
    /// <param name="parameters">The OCO.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The alert id (<c>al_id</c>) as received.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid (its wire path in each entry); nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The OCO may exist; check <c>PendingGtts()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the OCO.</exception>
    public string PlaceOco(PlaceOcoParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(OcoEndpoints.PlaceOco(ClientId, Engine.Log, parameters), cancellationToken);

    /// <summary>The async form of <see cref="PlaceOco"/>.</summary>
    /// <param name="parameters">The OCO.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The alert id as received.</returns>
    public async Task<string> PlaceOcoAsync(PlaceOcoParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OcoEndpoints.PlaceOco(ClientId, Engine.Log, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Modifies a pending OCO (<c>ModifyOCOOrder</c>), sending the whole OCO again.</summary>
    /// <param name="alertId">The alert id (<c>al_id</c>), non-blank.</param>
    /// <param name="parameters">The whole OCO, the validities included (no defaults).</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received (it may differ from <paramref name="alertId"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">A parameter is invalid; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The modify may have been applied; check <c>PendingGtts()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the modify (<c>Invalid Oi</c> included).</exception>
    public string ModifyOco(
        string alertId, ModifyOcoParams parameters, CancellationToken cancellationToken = default) =>
        Engine.Call(OcoEndpoints.ModifyOco(ClientId, Engine.Log, alertId, parameters), cancellationToken);

    /// <summary>The async form of <see cref="ModifyOco"/>.</summary>
    /// <param name="alertId">The alert id, non-blank.</param>
    /// <param name="parameters">The whole OCO.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received.</returns>
    public async Task<string> ModifyOcoAsync(
        string alertId, ModifyOcoParams parameters, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OcoEndpoints.ModifyOco(ClientId, Engine.Log, alertId, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Cancels a pending OCO (<c>CancelOCOOrder</c>).</summary>
    /// <param name="alertId">The alert id (<c>al_id</c>), non-blank.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received.</returns>
    /// <exception cref="RequestValidationException">Field <c>al_id</c>: the id is blank; nothing was sent.</exception>
    /// <exception cref="OrderStatusUnknownException">The cancel may have been applied; check <c>PendingGtts()</c>.</exception>
    /// <exception cref="OrderRejectedException">The server refused the cancel (<c>Invalid Oi</c> included).</exception>
    public string CancelOco(string alertId, CancellationToken cancellationToken = default) =>
        Engine.Call(OcoEndpoints.CancelOco(ClientId, Engine.Log, alertId), cancellationToken);

    /// <summary>The async form of <see cref="CancelOco"/>.</summary>
    /// <param name="alertId">The alert id, non-blank.</param>
    /// <param name="cancellationToken">Cancels the call (as <see cref="PlaceOrder"/>).</param>
    /// <returns>The acknowledged alert id exactly as received.</returns>
    public async Task<string> CancelOcoAsync(string alertId, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
                OcoEndpoints.CancelOco(ClientId, Engine.Log, alertId), cancellationToken)
            .ConfigureAwait(false);
}

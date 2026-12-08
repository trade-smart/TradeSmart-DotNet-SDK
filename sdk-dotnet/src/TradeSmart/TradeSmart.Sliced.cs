using TradeSmartOnline.Sdk.Core.Slicing;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk;

/// <content>
/// Sliced orders (contract §5.7): an order larger than the exchange's freeze limit, split by the SDK into slices that
/// each fit the limit and placed one after another as ordinary <c>PlaceOrder</c> calls (TradeSmart has no slicing
/// endpoint).
/// </content>
public sealed partial class TradeSmart
{
    /// <summary>
    /// Places <paramref name="parameters"/> as slices that each fit the exchange's freeze limit, one <c>PlaceOrder</c>
    /// after another (never retried, paced by the client-side order rate limit, each with its own outcome line), and
    /// stops at the first failure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The slice size comes from the exchange's script master (the row of <see cref="PlaceSlicedOrderParams.Tradingsymbol"/>,
    /// trimmed, in any case: its token and lot size; downloaded or reused as by <c>Instruments</c>) and
    /// <c>SecurityInfo()</c>'s freeze quantity: the largest whole number of lots up to the freeze quantity, lowered by
    /// <see cref="PlaceSlicedOrderParams.MaxSliceQuantity"/>. As many full slices as fit go out, then the remainder; a
    /// quantity within one slice goes out as one order. Every other parameter is sent unchanged on every slice.
    /// </para>
    /// <para>
    /// A definite failure on a slice (<see cref="OrderRejectedException"/>, a client-side
    /// <see cref="RateLimitException"/>, a closed client, any other <see cref="TradeSmartException"/> whose outcome is
    /// known) stops the sending and is returned in <see cref="SlicedOrderResult.Error"/>, with the slices before it
    /// placed. A cancellation (or any other exception that is not an SDK error) stops the sending and passes through
    /// unchanged, its <see cref="Exception.Data"/> holding a note under <see cref="SlicedOrderData.NoteKey"/> (the order
    /// ids placed and the unsent quantity) and the partial <see cref="SlicedOrderResult"/> under
    /// <see cref="SlicedOrderData.SlicedResultKey"/>;
    /// the slice in flight may have been sent. A summary line (counts and quantities only) goes to
    /// <c>tradesmart.orders</c>. There is no group modify or cancel: the result has every order id.
    /// </para>
    /// </remarks>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the reads, and stops further slices once the sending started.</param>
    /// <returns>The planned slices and what was placed: <see cref="SlicedOrderResult.Complete"/> when every slice was.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Nothing was sent: a missing or invalid quantity, trading symbol, exchange, <c>MaxSliceQuantity</c> or
    /// <c>MaxSlices</c>; a quantity or <c>MaxSliceQuantity</c> that is not a whole number of lots; no script-master row,
    /// token or lot size; a <c>SecurityInfo()</c> lot size that differs from the script master's; an unknown freeze
    /// quantity without <c>MaxSliceQuantity</c>; a freeze quantity below one lot; more slices than <c>MaxSlices</c>; a
    /// disclosed quantity larger than the smallest slice.
    /// </exception>
    /// <exception cref="RequestValidationException"><c>PlaceOrder</c> refuses the first slice's parameters; nothing was sent.</exception>
    /// <exception cref="ConfigurationException">
    /// The client-side order limit would always stop the slices part-way (more slices than
    /// <c>OrderRateLimitPerMinute</c>, or more than <c>OrderRateLimitPerSecond</c> in <c>raise</c> mode or with an
    /// <c>OrderRateLimitMaxWait</c> below 1 second); or the client is closed. Nothing was sent.
    /// </exception>
    /// <exception cref="RateLimitException">
    /// The current minute has no room for every slice, counting the place, modify, cancel and exit calls already sent
    /// in it (<see cref="RateLimitException.RetryAfter"/> says when it has); nothing was sent.
    /// </exception>
    /// <exception cref="OrderStatusUnknownException">
    /// A slice's outcome is unknown: the slices before it were placed (<see cref="OrderStatusUnknownException.SlicedResult"/>),
    /// nothing more was sent. Check <c>Orders()</c> before sending anything again.
    /// </exception>
    /// <exception cref="OperationCanceledException">The caller cancelled (see above).</exception>
    /// <exception cref="TradeSmartException">
    /// A script-master download or the <c>SecurityInfo()</c> read failed (as those calls fail); nothing was sent.
    /// </exception>
    public SlicedOrderResult PlaceSlicedOrder(
        PlaceSlicedOrderParams parameters, CancellationToken cancellationToken = default) =>
        new SlicedOrderRunner(Engine, ScriptMaster, Config, ClientId).Run(parameters, cancellationToken);

    /// <summary>The async form of <see cref="PlaceSlicedOrder"/>: the same steps, results and exceptions.</summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the reads, and stops further slices once the sending started.</param>
    /// <returns>The planned slices and what was placed.</returns>
    public async Task<SlicedOrderResult> PlaceSlicedOrderAsync(
        PlaceSlicedOrderParams parameters, CancellationToken cancellationToken = default) =>
        await new SlicedOrderRunner(Engine, ScriptMaster, Config, ClientId)
            .RunAsync(parameters, cancellationToken)
            .ConfigureAwait(false);
}

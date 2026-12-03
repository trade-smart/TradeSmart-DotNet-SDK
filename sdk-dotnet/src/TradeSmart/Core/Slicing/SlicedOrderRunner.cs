using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Endpoints;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Slicing;

/// <summary>
/// <c>PlaceSlicedOrder</c> (contract §5.7; Python <c>place_sliced_order</c>): resolves the contract (the script-master
/// row, then <c>GetSecurityInfo</c>, a read retried like every read), plans the slices, refuses what would stop
/// part-way, then places the slices one after another, each an ordinary <c>PlaceOrder</c> through the call engine (its
/// validation, the order rate limiter, its outcome line; never retried).
/// </summary>
/// <remarks>
/// <para>
/// Sending stops at the first failure: a definite one (any <see cref="TradeSmartException"/> other than
/// <see cref="OrderStatusUnknownException"/>) is returned in the result; an unknown outcome is thrown as
/// <see cref="OrderStatusUnknownException"/> with the partial result in
/// <see cref="OrderStatusUnknownException.SlicedResult"/>; anything else (the caller's cancellation) gets a
/// note and the partial result in its <see cref="Exception.Data"/> (<see cref="SlicedOrderData.NoteKey"/>,
/// <see cref="SlicedOrderData.SlicedResultKey"/>), a
/// Warning summary, and passes through unchanged. A summary line goes to <c>tradesmart.orders</c> once the sending
/// starts: Information when complete, else Warning.
/// </para>
/// <para>
/// The blocking form waits only through the engine's blocking calls (never on a <see cref="Task"/>); the async form
/// awaits with <c>ConfigureAwait(false)</c>.
/// </para>
/// </remarks>
internal sealed class SlicedOrderRunner(CallEngine engine, ScriptMaster scriptMaster, ClientConfig config, string clientId)
{
    /// <summary>Places a sliced order on the calling thread.</summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the reads and stops further slices.</param>
    /// <returns>The result: complete, or stopped by a definite failure (<see cref="SlicedOrderResult.Error"/>).</returns>
    public SlicedOrderResult Run(PlaceSlicedOrderParams parameters, CancellationToken cancellationToken)
    {
        (Exchange exchange, string code) = Start(parameters);
        RowCache.Index index = scriptMaster.Index(exchange, cancellationToken);
        SlicePlanner.Contract contract = SlicePlanner.ContractOf(index.InstrumentRow(parameters.Tradingsymbol!), code);
        SecurityInfo info = engine.Call(
            MarketEndpoints.SecurityInfo(clientId, engine.Log, exchange, contract.Token), cancellationToken);
        Progress progress = Plan(parameters, contract, info);
        foreach (long size in progress.Slices)
        {
            string id;
            try
            {
                id = engine.Call(PlaceOrder(parameters, size), cancellationToken);
            }
            catch (OrderStatusUnknownException error)
            {
                throw progress.Unknown(error);
            }
            catch (TradeSmartException error)
            {
                return progress.Stopped(error);
            }
            catch (Exception interruption)
            {
                progress.Interrupted(interruption);
                throw;
            }

            progress.Placed(id);
        }

        return progress.Done();
    }

    /// <summary>The async form of <see cref="Run"/>: the same steps and results.</summary>
    /// <param name="parameters">The order.</param>
    /// <param name="cancellationToken">Cancels the reads and stops further slices.</param>
    /// <returns>The result.</returns>
    public async Task<SlicedOrderResult> RunAsync(PlaceSlicedOrderParams parameters, CancellationToken cancellationToken)
    {
        (Exchange exchange, string code) = Start(parameters);
        RowCache.Index index = await scriptMaster.IndexAsync(exchange, cancellationToken).ConfigureAwait(false);
        SlicePlanner.Contract contract = SlicePlanner.ContractOf(index.InstrumentRow(parameters.Tradingsymbol!), code);
        SecurityInfo info = await engine
            .CallAsync(MarketEndpoints.SecurityInfo(clientId, engine.Log, exchange, contract.Token), cancellationToken)
            .ConfigureAwait(false);
        Progress progress = Plan(parameters, contract, info);
        foreach (long size in progress.Slices)
        {
            string id;
            try
            {
                id = await engine.CallAsync(PlaceOrder(parameters, size), cancellationToken).ConfigureAwait(false);
            }
            catch (OrderStatusUnknownException error)
            {
                throw progress.Unknown(error);
            }
            catch (TradeSmartException error)
            {
                return progress.Stopped(error);
            }
            catch (Exception interruption)
            {
                progress.Interrupted(interruption);
                throw;
            }

            progress.Placed(id);
        }

        return progress.Done();
    }

    /// <summary>The checks before any request: the sizes, the trading symbol and the exchange.</summary>
    private static (Exchange Exchange, string Code) Start(PlaceSlicedOrderParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        SlicePlanner.CheckArguments(
            parameters.Quantity, parameters.MaxSliceQuantity, parameters.MaxSlices, parameters.Tradingsymbol);
        Exchange exchange = parameters.Exchange
            ?? throw new ArgumentException("Exchange is required", nameof(parameters));
        return (exchange, ScriptMaster.ExchangeCode(exchange));
    }

    /// <summary>
    /// The plan and every refusal after the reads (contract §5.7): the slices, the disclosed quantity, the order rate
    /// limits and <c>PlaceOrder</c>'s own checks on the first slice. Nothing is sent when one fails.
    /// </summary>
    private Progress Plan(PlaceSlicedOrderParams parameters, SlicePlanner.Contract contract, SecurityInfo info)
    {
        long quantity = parameters.Quantity!.Value;
        IReadOnlyList<long> slices = SlicePlanner.Plan(
            quantity,
            contract.LotSize,
            SlicePlanner.FreezeQuantity(info, contract.LotSize),
            parameters.MaxSliceQuantity,
            parameters.MaxSlices);
        SlicePlanner.CheckDisclosedQuantity(parameters.DisclosedQuantity, slices);
        SlicePlanner.CheckOrderRateFit(slices.Count, config);
        SlicePlanner.CheckOrderRoom(engine.OrderRoomWait(slices.Count), config);
        _ = PlaceOrder(parameters, slices[0]); // PlaceOrder's own checks, once: RequestValidationException, nothing sent
        return new Progress(quantity, slices, engine.Log);
    }

    /// <summary>One slice's <c>PlaceOrder</c> call, validated and built.</summary>
    private CallSpec<string> PlaceOrder(PlaceSlicedOrderParams parameters, long quantity) =>
        OrderEndpoints.PlaceOrder(clientId, config.AlgoId, engine.Log, parameters.Slice(quantity));

    /// <summary>The slices of one call and the ids acknowledged so far; used by one caller (the slices follow each other).</summary>
    private sealed class Progress(long requested, IReadOnlyList<long> slices, SdkLog log)
    {
        private readonly List<string> _orderIds = [];

        public IReadOnlyList<long> Slices => slices;

        public void Placed(string id) => _orderIds.Add(id);

        /// <summary>Every slice placed: the complete result, logged at Information.</summary>
        public SlicedOrderResult Done() => Logged("complete", Result(null), warn: false);

        /// <summary>A definite failure on the next slice: the partial result with <paramref name="error"/>, logged.</summary>
        public SlicedOrderResult Stopped(TradeSmartException error) =>
            Logged("stopped (" + error.GetType().Name + ")", Result(error), warn: true);

        /// <summary>
        /// An ambiguous slice: the same exception again with the partial result attached and a note added to its
        /// message; logged at Warning.
        /// </summary>
        public OrderStatusUnknownException Unknown(OrderStatusUnknownException error)
        {
            SlicedOrderResult partial = Result(null);
            string prefix = error.Endpoint + ": order status unknown: ";
            string message = error.Message.StartsWith(prefix, StringComparison.Ordinal)
                ? error.Message[prefix.Length..]
                : error.Message;
            string note = string.Create(
                CultureInfo.InvariantCulture,
                $"; PlaceSlicedOrder: slice {_orderIds.Count + 1} of {slices.Count} has an unknown outcome; {_orderIds.Count} slice(s) placed ({partial.PlacedQuantity} of {requested}), nothing more was sent. Check orders() before sending anything again.");
            Logged("unknown", partial, warn: true);
            return new OrderStatusUnknownException(error.Endpoint, message + note, error.HttpStatus, error.Body, partial);
        }

        /// <summary>
        /// Anything else stopped the loop (the caller's cancellation): a note with the order ids placed so far and the
        /// unsent quantity, and the partial result, in <paramref name="interruption"/>'s <see cref="Exception.Data"/>
        /// (when it accepts them), and a Warning summary. Never fails; the caller rethrows it unchanged.
        /// </summary>
        public void Interrupted(Exception interruption)
        {
            SlicedOrderResult partial = Result(null);
            string name = interruption.GetType().Name;
            int count = _orderIds.Count;
            string pending = count < slices.Count
                ? string.Create(CultureInfo.InvariantCulture, $"slice {count + 1} of {slices.Count} may have been sent; ")
                : "";
            string ids = count == 0 ? "none" : string.Join(", ", _orderIds);
            string note = string.Create(
                CultureInfo.InvariantCulture,
                $"PlaceSlicedOrder interrupted ({name}): {count} slice(s) placed (order ids: {ids}), quantity {partial.PlacedQuantity} of {requested} placed, {partial.UnsentQuantity} unsent; {pending}nothing more was sent. Check orders() before sending anything again.");
            try
            {
                interruption.Data[SlicedOrderData.NoteKey] = note;
                interruption.Data[SlicedOrderData.SlicedResultKey] = partial;
            }
            catch (Exception)
            {
                // An exception whose Data refuses the entries: the summary line still has the counts.
            }

            Logged("interrupted (" + name + ")", partial, warn: true);
        }

        private SlicedOrderResult Result(TradeSmartException? error)
        {
            long placed = 0;
            for (int i = 0; i < _orderIds.Count; i++)
            {
                placed += slices[i];
            }

            return new SlicedOrderResult(
                requested, slices, _orderIds, placed, requested - placed, _orderIds.Count == slices.Count, error);
        }

        private SlicedOrderResult Logged(string word, SlicedOrderResult result, bool warn)
        {
            log.SlicedOrderSummary(
                result.Complete && !warn ? LogLevel.Information : LogLevel.Warning,
                word,
                result.OrderIds.Count,
                result.SliceQuantities.Count,
                result.PlacedQuantity,
                result.UnsentQuantity);
            return result;
        }
    }
}

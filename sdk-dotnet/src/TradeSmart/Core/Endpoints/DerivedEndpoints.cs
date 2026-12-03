using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Options;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using ChainContract = TradeSmartOnline.Sdk.Models.OptionContract;
using OptionGreeksResult = TradeSmartOnline.Sdk.Greeks.OptionGreeks;
using QuoteModel = TradeSmartOnline.Sdk.Models.Quote;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The derived reads <c>OptionGreeks</c>, <c>OptionChainSnapshot</c> and <c>Buildup</c> (contract §10.7, §11.3, §11.4;
/// Python <c>client.py</c> with <c>_option_contracts.py</c>). They combine the client's own <c>Quote</c>,
/// <c>OptionChain</c> and <c>HistoricalData</c> calls (each through the call engine: its validation, rate limits and
/// retry rules) with the script-master index and the Greeks and analytics functions.
/// </summary>
/// <remarks>
/// Each method has a blocking and an async form with the same steps: the blocking form waits only through the engine's
/// and the script master's blocking calls, never on a <see cref="Task"/>; the async form awaits with
/// <c>ConfigureAwait(false)</c>. The clock is read once per <c>OptionGreeks</c> call, before its quotes: the expired
/// check, the years, the carry and <c>CalculatedAt</c> share that instant.
/// </remarks>
/// <param name="engine">The client's call engine.</param>
/// <param name="scriptMaster">The client's script master (the parsed-row index).</param>
/// <param name="clientId">The client id (<c>uid</c>).</param>
/// <param name="time">The client's clock.</param>
internal sealed class DerivedEndpoints(CallEngine engine, ScriptMaster scriptMaster, string clientId, TimeProvider time)
{
    /// <summary>The most quotes the async chain snapshot keeps in flight at once (§11.4).</summary>
    public const int MaxQuotesInFlight = 10;

    /// <summary>The default number of strikes on each side of a chain snapshot (§11.5).</summary>
    public const int DefaultCount = 25;

    private const string SinceOpen = "since_open";

    // ================================================================== OptionGreeks (§10.7)

    /// <summary>
    /// <c>OptionGreeks</c>: step 0's checks, the script-master index, at most two <c>GetQuotes</c> (the future unless its
    /// price or a spot was given, the option unless its price was given or it has expired), then the Greeks
    /// (<see cref="GreeksFlow"/>).
    /// </summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">The option's trading symbol.</param>
    /// <param name="options">The rates, prices and expiry time; <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the download and the quotes.</param>
    /// <returns>The result.</returns>
    public OptionGreeksResult OptionGreeks(
        Exchange exchange, string tradingSymbol, OptionGreeksParams? options, CancellationToken cancellationToken)
    {
        GreeksFlow.Inputs inputs = GreeksFlow.Check(options);
        string code = GreeksFlow.Start(exchange, tradingSymbol, inputs);
        GreeksFlow.Plan plan = GreeksFlow.PlanOf(scriptMaster.Index(exchange, cancellationToken), code, tradingSymbol, inputs);
        DateTimeOffset now = time.GetUtcNow();
        bool expired = GreeksFlow.HasExpired(plan, inputs, now);
        decimal? futureQuote = null;
        if (plan.Future is { } future)
        {
            try
            {
                futureQuote = engine.Call(Quote(exchange, future.Token), cancellationToken).LastPrice;
            }
            catch (TradeSmartException error) when (expired && IsContractQuoteFailure(error))
            {
                futureQuote = null;
            }
        }

        decimal? optionQuote = null;
        if (!inputs.OptionGiven && !expired)
        {
            optionQuote = engine.Call(Quote(exchange, plan.Option.Token), cancellationToken).LastPrice;
        }

        return GreeksFlow.Result(plan, inputs, optionQuote, futureQuote, now);
    }

    /// <summary>The async form of <see cref="OptionGreeks"/>: the same steps.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">The option's trading symbol.</param>
    /// <param name="options">The rates, prices and expiry time.</param>
    /// <param name="cancellationToken">Cancels the download and the quotes.</param>
    /// <returns>The result.</returns>
    public async Task<OptionGreeksResult> OptionGreeksAsync(
        Exchange exchange, string tradingSymbol, OptionGreeksParams? options, CancellationToken cancellationToken)
    {
        GreeksFlow.Inputs inputs = GreeksFlow.Check(options);
        string code = GreeksFlow.Start(exchange, tradingSymbol, inputs);
        RowCache.Index index = await scriptMaster.IndexAsync(exchange, cancellationToken).ConfigureAwait(false);
        GreeksFlow.Plan plan = GreeksFlow.PlanOf(index, code, tradingSymbol, inputs);
        DateTimeOffset now = time.GetUtcNow();
        bool expired = GreeksFlow.HasExpired(plan, inputs, now);
        decimal? futureQuote = null;
        if (plan.Future is { } future)
        {
            try
            {
                futureQuote = (await engine.CallAsync(Quote(exchange, future.Token), cancellationToken).ConfigureAwait(false))
                    .LastPrice;
            }
            catch (TradeSmartException error) when (expired && IsContractQuoteFailure(error))
            {
                futureQuote = null;
            }
        }

        decimal? optionQuote = null;
        if (!inputs.OptionGiven && !expired)
        {
            optionQuote = (await engine.CallAsync(Quote(exchange, plan.Option.Token), cancellationToken).ConfigureAwait(false))
                .LastPrice;
        }

        return GreeksFlow.Result(plan, inputs, optionQuote, futureQuote, now);
    }

    /// <summary>
    /// Whether a quote failure concerns one contract only (§11.4): exactly <see cref="ApiException"/> (a <c>Not_Ok</c>
    /// for that contract, not a subclass), <see cref="NotFoundException"/> or <see cref="ResponseParseException"/>.
    /// </summary>
    /// <param name="error">The failure.</param>
    /// <returns><see langword="true"/> for a contract-specific failure.</returns>
    internal static bool IsContractQuoteFailure(TradeSmartException error) =>
        error.GetType() == typeof(ApiException) || error is NotFoundException or ResponseParseException;

    private CallSpec<QuoteModel> Quote(Exchange exchange, string? token) =>
        MarketEndpoints.Quote(clientId, engine.Log, exchange, token);

    // ================================================================== OptionChainSnapshot (§11.4)

    /// <summary><c>OptionChainSnapshot</c> on the calling thread: <c>GetOptionChain</c>, then one quote per contract in order.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">An option's trading symbol.</param>
    /// <param name="strikePrice">The centre strike.</param>
    /// <param name="count">Strikes on each side.</param>
    /// <param name="cancellationToken">Cancels the chain call and the quotes.</param>
    /// <returns>The snapshot.</returns>
    public OptionChainSnapshot OptionChainSnapshot(
        Exchange exchange, string tradingSymbol, PriceInput strikePrice, int count, CancellationToken cancellationToken)
    {
        string code = ScriptMaster.ExchangeCode(exchange);
        IReadOnlyList<ChainContract> contracts = engine.Call(
            MarketEndpoints.OptionChain(clientId, engine.Log, exchange, tradingSymbol, strikePrice, count), cancellationToken);
        var quotes = new QuoteModel?[contracts.Count];
        for (int i = 0; i < contracts.Count; i++)
        {
            quotes[i] = QuoteOrNull(exchange, contracts[i].Token, cancellationToken);
        }

        return Snapshot(code, tradingSymbol, contracts, quotes);
    }

    /// <summary>
    /// The async snapshot: <c>GetOptionChain</c>, then the quotes with at most <see cref="MaxQuotesInFlight"/> in flight.
    /// The first error that is not contract-specific (or a cancellation) cancels the quotes in flight and those not yet
    /// started and waits for them to end; then a cancellation of <paramref name="cancellationToken"/> wins (an
    /// <see cref="OperationCanceledException"/> on the caller's token), else that first error is thrown.
    /// </summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">An option's trading symbol.</param>
    /// <param name="strikePrice">The centre strike.</param>
    /// <param name="count">Strikes on each side.</param>
    /// <param name="cancellationToken">Cancels the chain call and the quotes.</param>
    /// <returns>The snapshot.</returns>
    public async Task<OptionChainSnapshot> OptionChainSnapshotAsync(
        Exchange exchange, string tradingSymbol, PriceInput strikePrice, int count, CancellationToken cancellationToken)
    {
        string code = ScriptMaster.ExchangeCode(exchange);
        IReadOnlyList<ChainContract> contracts = await engine.CallAsync(
            MarketEndpoints.OptionChain(clientId, engine.Log, exchange, tradingSymbol, strikePrice, count), cancellationToken)
            .ConfigureAwait(false);
        QuoteModel?[] quotes = await QuotesAsync(exchange, contracts, cancellationToken).ConfigureAwait(false);
        return Snapshot(code, tradingSymbol, contracts, quotes);
    }

    /// <summary>One quote per contract, at most <see cref="MaxQuotesInFlight"/> at once; see <see cref="OptionChainSnapshotAsync"/>.</summary>
    private Task<QuoteModel?[]> QuotesAsync(
        Exchange exchange, IReadOnlyList<ChainContract> contracts, CancellationToken cancellationToken) =>
        FetchAllAsync(
            [.. contracts.Select(contract => contract.Token)],
            MaxQuotesInFlight,
            (token, stop) => QuoteOrNullAsync(exchange, token, stop),
            cancellationToken);

    /// <summary>
    /// <paramref name="fetch"/> for each token, at most <paramref name="maxInFlight"/> at once (a null or empty token is
    /// <see langword="null"/> without a fetch). The first exception a fetch throws (or a cancellation) cancels the
    /// fetches in flight and those not yet started and waits for them to end; then a cancellation of
    /// <paramref name="cancellationToken"/> wins, else that first exception is thrown.
    /// </summary>
    internal static async Task<T?[]> FetchAllAsync<T>(
        IReadOnlyList<string?> tokens,
        int maxInFlight,
        Func<string, CancellationToken, Task<T?>> fetch,
        CancellationToken cancellationToken)
        where T : class
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var slots = new SemaphoreSlim(maxInFlight, maxInFlight);
        var failure = new StrongBox<Exception?>();

        async Task<T?> FetchAsync(string? token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return null;
            }

            bool holding = false;
            try
            {
                await slots.WaitAsync(stop.Token).ConfigureAwait(false);
                holding = true;

                // A waiter can be handed a slot after the stop (SemaphoreSlim drops a cancelled waiter only later).
                stop.Token.ThrowIfCancellationRequested();
                return await fetch(token, stop.Token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // The first failure wins; the cancellations it causes in the other quotes are not failures of their own.
                // It cancels before its slot is freed (finally, below): a slot freed first goes to the first fetch
                // waiting for one, which could then start, and send its quote, before the cancellation.
                if (Interlocked.CompareExchange(ref failure.Value, error, null) is null)
                {
                    stop.Cancel();
                }

                throw;
            }
            finally
            {
                if (holding)
                {
                    slots.Release();
                }
            }
        }

        Task<T?>[] quotes = [.. tokens.Select(FetchAsync)];
        try
        {
            await Task.WhenAll(quotes).ConfigureAwait(false);
        }
        catch (Exception) when (failure.Value is { } first)
        {
            // A caller's cancellation surfaces with the caller's token, never the internal linked one.
            cancellationToken.ThrowIfCancellationRequested();
            ExceptionDispatchInfo.Throw(first);
        }

        return [.. quotes.Select(quote => quote.Result)];
    }

    private QuoteModel? QuoteOrNull(Exchange exchange, string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        try
        {
            return engine.Call(Quote(exchange, token), cancellationToken);
        }
        catch (TradeSmartException error) when (IsContractQuoteFailure(error))
        {
            return null;
        }
    }

    private async Task<QuoteModel?> QuoteOrNullAsync(Exchange exchange, string token, CancellationToken cancellationToken)
    {
        try
        {
            return await engine.CallAsync(Quote(exchange, token), cancellationToken).ConfigureAwait(false);
        }
        catch (TradeSmartException error) when (IsContractQuoteFailure(error))
        {
            return null;
        }
    }

    /// <summary>
    /// The snapshot (§11.4 steps 2 and 4): a contract without a quote, a strike or an option type of CE/PE (trimmed, any
    /// case) goes to <c>Missing</c>, named by its trading symbol, else its token, else <c>"&lt;strike&gt; &lt;type&gt;"</c>
    /// (<c>?</c> for an unknown part); the rows sorted by strike, then CE before PE (a stable sort).
    /// </summary>
    private OptionChainSnapshot Snapshot(
        string code, string tradingSymbol, IReadOnlyList<ChainContract> contracts, QuoteModel?[] quotes)
    {
        var rows = new List<ChainRow>();
        var missing = new List<string>();
        for (int i = 0; i < contracts.Count; i++)
        {
            ChainContract contract = contracts[i];
            string kind = contract.OptionType is null ? "" : Whitespace.Strip(contract.OptionType).ToUpperInvariant();
            if (quotes[i] is not { } quote || contract.StrikePrice is not { } strike || kind is not ("CE" or "PE"))
            {
                missing.Add(MissingName(contract, kind));
                continue;
            }

            rows.Add(new ChainRow(
                strike,
                kind,
                contract.Tradingsymbol ?? "",
                contract.Token ?? "",
                quote.LastPrice,
                quote.OpenInterest,
                quote.Volume,
                quote.Close,
                bid: null,
                ask: null,
                previousOpenInterest: null,
                updatedAt: null));
        }

        List<ChainRow> sorted = [.. rows.OrderBy(row => row.Strike).ThenBy(row => row.OptionType, StringComparer.Ordinal)];
        return new OptionChainSnapshot(code, tradingSymbol, time.GetUtcNow().ToOffset(FieldTypes.Ist), sorted, missing);
    }

    private static string MissingName(ChainContract contract, string kind)
    {
        if (!string.IsNullOrEmpty(contract.Tradingsymbol))
        {
            return contract.Tradingsymbol;
        }

        if (!string.IsNullOrEmpty(contract.Token))
        {
            return contract.Token;
        }

        return (contract.StrikePrice is { } strike ? Decimals.Plain(strike) : "?") + " " + (kind.Length > 0 ? kind : "?");
    }

    // ================================================================== Buildup (§11.3)

    /// <summary>
    /// <c>Buildup</c>: one <c>GetQuotes</c>, then one <c>TPSeries</c> at interval 1 from 00:00 IST today to now; price
    /// change <c>lp − c</c>, open-interest change the sum of <c>intoi</c>, basis <c>since_open</c>.
    /// </summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="token">The instrument token.</param>
    /// <param name="cancellationToken">Cancels the two reads.</param>
    /// <returns>The reading.</returns>
    public Analytics.BuildupReading Buildup(Exchange exchange, string token, CancellationToken cancellationToken)
    {
        QuoteModel quote = engine.Call(Quote(exchange, token), cancellationToken);
        IReadOnlyList<Candle> candles = engine.Call(
            MarketEndpoints.HistoricalData(clientId, engine.Log, exchange, token, SinceOpenWindow()), cancellationToken);
        return Reading(quote, candles);
    }

    /// <summary>The async form of <see cref="Buildup"/>: the same steps.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="token">The instrument token.</param>
    /// <param name="cancellationToken">Cancels the two reads.</param>
    /// <returns>The reading.</returns>
    public async Task<Analytics.BuildupReading> BuildupAsync(Exchange exchange, string token, CancellationToken cancellationToken)
    {
        QuoteModel quote = await engine.CallAsync(Quote(exchange, token), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Candle> candles = await engine.CallAsync(
            MarketEndpoints.HistoricalData(clientId, engine.Log, exchange, token, SinceOpenWindow()), cancellationToken)
            .ConfigureAwait(false);
        return Reading(quote, candles);
    }

    /// <summary>The <c>TPSeries</c> window of <see cref="Buildup"/>: today 00:00 IST to now, 1-minute candles.</summary>
    private HistoricalDataParams SinceOpenWindow()
    {
        DateTimeOffset now = time.GetUtcNow().ToOffset(FieldTypes.Ist);
        return new HistoricalDataParams
        {
            From = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, FieldTypes.Ist),
            To = now,
            Interval = "1",
        };
    }

    /// <summary>
    /// The reading: <c>lp − c</c> and the sum of the candles' <c>intoi</c>, each <see langword="null"/> when a side is
    /// missing (no candle with <c>intoi</c>) or the result is beyond <see cref="decimal"/>'s range.
    /// </summary>
    private static Analytics.BuildupReading Reading(QuoteModel quote, IReadOnlyList<Candle> candles)
    {
        decimal? priceChange = null;
        decimal? oiChange = null;
        try
        {
            priceChange = quote.LastPrice - quote.Close;
        }
        catch (OverflowException)
        {
            // Beyond decimal's range: unusable, so missing (as Analytics.BuildupFromSnapshot).
        }

        try
        {
            foreach (Candle candle in candles)
            {
                if (candle.Intoi is { } change)
                {
                    oiChange = (oiChange ?? 0m) + change;
                }
            }
        }
        catch (OverflowException)
        {
            oiChange = null;
        }

        return new Analytics.BuildupReading(
            Analytics.Analytics.ClassifyBuildup(priceChange, oiChange), priceChange, oiChange, SinceOpen);
    }
}

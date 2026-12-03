using TradeSmartOnline.Sdk.Core.Endpoints;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk;

/// <content>
/// The derived reads (contract §10.7, §11.3, §11.4): estimates the SDK computes from the client's own <c>Quote</c>,
/// <c>OptionChain</c> and <c>HistoricalData</c> calls and the script master. Each request goes through the same call
/// path as those methods (validation, client-side rate limits, retries of reads).
/// </content>
public sealed partial class TradeSmart
{
    /// <summary>The derived reads of this client.</summary>
    private DerivedEndpoints Derived => new(Engine, ScriptMaster, ClientId, _time);

    /// <summary>
    /// Implied volatility and Greeks of an option (estimates; see <see cref="Greeks.OptionPricing"/>): Black-76 on the
    /// underlying future (selected from the script master and quoted, or <see cref="OptionGreeksParams.UnderlyingPrice"/>
    /// as the future's price), or Black-Scholes-Merton with the dividend yield when
    /// <see cref="OptionGreeksParams.SpotPrice"/> is given.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The future is the option's own expiry, else the nearest later, else the nearest earlier. One of another expiry is
    /// brought to the option's expiry (not on MCX, whose options are written on the future) as
    /// <c>F · e^{−(rate − dividendYield)·(Tf − To)}</c>: pass the index's dividend yield, or for a currency option the
    /// foreign interest rate, as <see cref="OptionGreeksParams.DividendYield"/> (default 0). Prices not given are fetched
    /// with <c>Quote</c>: at most two <c>GetQuotes</c>, the future's first. A quote without a last price gives status
    /// <c>no_price</c>, not an exception.
    /// </para>
    /// <para>
    /// After the expiry instant (the exchange close in IST, or <see cref="OptionGreeksParams.ExpiryTime"/>) the option is
    /// not quoted: the status is <c>expired</c> (the intrinsic value on the underlying), and if the future's quote is then
    /// refused for that contract (<see cref="ApiException"/> itself, <see cref="NotFoundException"/>,
    /// <see cref="ResponseParseException"/>) the status is <c>no_price</c>. The clock is read once, before the quotes.
    /// The script master is downloaded or reused as by <c>Instruments</c> and parsed once per file version.
    /// </para>
    /// </remarks>
    /// <param name="exchange">The exchange (text converts in any case), such as <see cref="Exchange.NFO"/>.</param>
    /// <param name="tradingSymbol">The option's trading symbol, such as <c>"NIFTY26DEC24000CE"</c> (trimmed, any case).</param>
    /// <param name="options">The rates, prices and expiry time; <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Cancels the download and the quotes.</param>
    /// <returns>The Greeks with the prices, the model and the instants they were computed from.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tradingSymbol"/> is <see langword="null"/>; nothing is sent.</exception>
    /// <exception cref="ArgumentException">
    /// Before anything is sent: a non-finite <c>rate</c> or <c>dividendYield</c>; a price that is <c>default</c> or text
    /// outside the decimal grammar; a malformed <c>expiryTime</c>; an exchange that is not one of
    /// <see cref="Exchange"/>'s members; a spot and an underlying price together. After the script master is read: an
    /// option that is not in it or a malformed row (<c>tradingSymbol</c>, <c>rows</c>), no usable future, an exchange
    /// without a known close and no <c>expiryTime</c>. After the quotes: a rate or dividend yield so large that a discount
    /// or carry factor overflows a <see cref="double"/> (<c>rate</c>, <c>dividendYield</c>), or an option row whose strike
    /// is not positive (<c>strike</c>).
    /// </exception>
    /// <exception cref="TradeSmartException">The script-master download or a quote failed (as those calls fail).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public Greeks.OptionGreeks OptionGreeks(
        Exchange exchange, string tradingSymbol, OptionGreeksParams? options = null, CancellationToken cancellationToken = default) =>
        Derived.OptionGreeks(exchange, tradingSymbol, options, cancellationToken);

    /// <summary>The async form of <see cref="OptionGreeks"/>: the same steps, results and exceptions.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">The option's trading symbol.</param>
    /// <param name="options">The rates, prices and expiry time; <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Cancels the download and the quotes.</param>
    /// <returns>The Greeks.</returns>
    public async Task<Greeks.OptionGreeks> OptionGreeksAsync(
        Exchange exchange, string tradingSymbol, OptionGreeksParams? options = null, CancellationToken cancellationToken = default) =>
        await Derived.OptionGreeksAsync(exchange, tradingSymbol, options, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// <c>OptionChain</c> plus one <c>Quote</c> per contract, one after another: the chain's last prices, open interest,
    /// volumes and closes at one moment, with <see cref="Models.OptionChainSnapshot.Pcr"/> and
    /// <see cref="Models.OptionChainSnapshot.MaxPain"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A contract whose quote is refused for that contract alone (<see cref="ApiException"/> itself, not a subclass;
    /// <see cref="NotFoundException"/>; <see cref="ResponseParseException"/>), or that has no token, no strike or an option
    /// type other than CE/PE, is listed in <see cref="Models.OptionChainSnapshot.Missing"/> by its trading symbol, else its
    /// token, else <c>"&lt;strike&gt; &lt;type&gt;"</c> (<c>?</c> for an unknown part); every other error is thrown. Rows
    /// are sorted by strike, then CE before PE.
    /// </para>
    /// <para>
    /// One <c>GetOptionChain</c> and one <c>GetQuotes</c> per contract (4 × <paramref name="count"/> contracts, 101
    /// requests at the default 25), with no throttle of its own beyond the client's rate limits. To watch a chain, use the
    /// stream's live option chain, which sends no REST request.
    /// </para>
    /// </remarks>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="tradingSymbol">An option's trading symbol (<c>tsym</c>).</param>
    /// <param name="strikePrice">The centre strike (<c>strprc</c>): a decimal, decimal text, an integer or a double.</param>
    /// <param name="count">Strikes on each side (<c>cnt</c>), 1 to 50.</param>
    /// <param name="cancellationToken">Cancels the chain call and the quotes.</param>
    /// <returns>The snapshot; its exchange is the upper-case code and <c>FetchedAt</c> is in IST.</returns>
    /// <exception cref="ArgumentException">The exchange is not one of <see cref="Exchange"/>'s members; nothing is sent.</exception>
    /// <exception cref="RequestValidationException">
    /// Every failing one of <c>tsym</c>, <c>strprc</c> and <c>cnt</c> (outside 1 to 50); nothing is sent.
    /// </exception>
    /// <exception cref="TradeSmartException">The chain call failed, or a quote failed in a way that is not specific to one contract.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public Models.OptionChainSnapshot OptionChainSnapshot(
        Exchange exchange,
        string tradingSymbol,
        PriceInput strikePrice,
        int count = DerivedEndpoints.DefaultCount,
        CancellationToken cancellationToken = default) =>
        Derived.OptionChainSnapshot(exchange, tradingSymbol, strikePrice, count, cancellationToken);

    /// <summary>
    /// The async form of <see cref="OptionChainSnapshot"/>: the same results and exceptions, with at most 10 quotes in
    /// flight. The first error that is not specific to one contract, or a cancellation, cancels the quotes in flight and
    /// those not started yet (none of them is sent after it), and is thrown once they have ended; when
    /// <paramref name="cancellationToken"/> was cancelled, that cancellation wins over any other error.
    /// </summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">An option's trading symbol.</param>
    /// <param name="strikePrice">The centre strike.</param>
    /// <param name="count">Strikes on each side, 1 to 50.</param>
    /// <param name="cancellationToken">Cancels the chain call and the quotes.</param>
    /// <returns>The snapshot.</returns>
    public async Task<Models.OptionChainSnapshot> OptionChainSnapshotAsync(
        Exchange exchange,
        string tradingSymbol,
        PriceInput strikePrice,
        int count = DerivedEndpoints.DefaultCount,
        CancellationToken cancellationToken = default) =>
        await Derived.OptionChainSnapshotAsync(exchange, tradingSymbol, strikePrice, count, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// The open-interest buildup of an instrument since today's open: price change since the previous close
    /// (<c>lp − c</c> of one <c>Quote</c>) and open-interest change since 00:00 IST (the sum of <c>intoi</c> over one
    /// <c>HistoricalData</c> call at interval 1 from 00:00 IST to now), basis <c>since_open</c>.
    /// </summary>
    /// <remarks>
    /// REST has no previous-day open interest; the stream's snapshot gives the full-day view
    /// (<see cref="Analytics.Analytics.BuildupFromSnapshot(IReadOnlyDictionary{string, string})"/>, basis
    /// <c>previous_close_and_previous_oi</c>). A change with a missing side (no last price or close; no candle with
    /// <c>intoi</c>) is <see langword="null"/>, and the state is then <c>NEUTRAL</c>.
    /// </remarks>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="token">The instrument token as text.</param>
    /// <param name="cancellationToken">Cancels the two reads.</param>
    /// <returns>The reading.</returns>
    /// <exception cref="RequestValidationException">Field <c>exch</c> or <c>token</c>; nothing is sent.</exception>
    /// <exception cref="TradeSmartException">The quote or the series read failed (as those calls fail).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public Analytics.BuildupReading Buildup(Exchange exchange, string token, CancellationToken cancellationToken = default) =>
        Derived.Buildup(exchange, token, cancellationToken);

    /// <summary>The async form of <see cref="Buildup"/>: the same steps, results and exceptions.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="token">The instrument token as text.</param>
    /// <param name="cancellationToken">Cancels the two reads.</param>
    /// <returns>The reading.</returns>
    public async Task<Analytics.BuildupReading> BuildupAsync(
        Exchange exchange, string token, CancellationToken cancellationToken = default) =>
        await Derived.BuildupAsync(exchange, token, cancellationToken).ConfigureAwait(false);
}

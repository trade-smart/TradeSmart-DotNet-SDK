using TradeSmartOnline.Sdk.Core.Endpoints;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk;

/// <content>
/// The typed reads (contract §2.3, §4.3). Each is retried on network errors, timeouts, a server 429 and server errors
/// (§5.1). A list read returns an empty list for the server's "no data" answer; an object read throws
/// <see cref="ApiException"/> for it. Arguments are checked before anything is sent
/// (<see cref="RequestValidationException"/>, its fields named by their wire keys). An exchange converts from text in
/// any case (<c>"nse"</c>); one that is not a member of <see cref="Exchange"/> is refused on field <c>exch</c>.
/// </content>
public sealed partial class TradeSmart
{
    /// <summary>The user's details (<c>UserDetails</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The details.</returns>
    public UserDetails Profile(CancellationToken cancellationToken = default) =>
        Engine.Call(UserEndpoints.Profile(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="Profile"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The details.</returns>
    public async Task<UserDetails> ProfileAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(UserEndpoints.Profile(ClientId, Engine.Log), cancellationToken).ConfigureAwait(false);

    /// <summary>The account's funds and margins (<c>Limits</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The limits.</returns>
    public Limits Margins(CancellationToken cancellationToken = default) =>
        Engine.Call(PortfolioEndpoints.Margins(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="Margins"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The limits.</returns>
    public async Task<Limits> MarginsAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(PortfolioEndpoints.Margins(ClientId, Engine.Log), cancellationToken).ConfigureAwait(false);

    /// <summary>The day's positions (<c>PositionBook</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The positions (read-only; empty when there are none).</returns>
    public IReadOnlyList<Position> Positions(CancellationToken cancellationToken = default) =>
        Engine.Call(PortfolioEndpoints.Positions(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="Positions"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The positions (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<Position>> PositionsAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(PortfolioEndpoints.Positions(ClientId, Engine.Log), cancellationToken).ConfigureAwait(false);

    /// <summary>The holdings of one product (<c>Holdings</c>), CNC by default.</summary>
    /// <param name="parameters">The product; <see langword="null"/> for CNC.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The holdings (read-only; empty when there are none).</returns>
    /// <exception cref="RequestValidationException">Field <c>prd</c>: the product is not a member of <see cref="Product"/>.</exception>
    public IReadOnlyList<Holding> Holdings(HoldingsParams? parameters = null, CancellationToken cancellationToken = default) =>
        Engine.Call(PortfolioEndpoints.Holdings(ClientId, Engine.Log, parameters), cancellationToken);

    /// <summary>The async form of <see cref="Holdings"/>.</summary>
    /// <param name="parameters">The product; <see langword="null"/> for CNC.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The holdings (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<Holding>> HoldingsAsync(
        HoldingsParams? parameters = null, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(PortfolioEndpoints.Holdings(ClientId, Engine.Log, parameters), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>The day's orders (<c>OrderBook</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The orders (read-only; empty when there are none).</returns>
    public IReadOnlyList<Order> Orders(CancellationToken cancellationToken = default) =>
        Engine.Call(OrderBookEndpoints.Orders(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="Orders"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The orders (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<Order>> OrdersAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(OrderBookEndpoints.Orders(ClientId, Engine.Log), cancellationToken).ConfigureAwait(false);

    /// <summary>The history of one order (<c>SingleOrdHist</c>).</summary>
    /// <param name="orderId">The order number (<c>norenordno</c>).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The entries, in the server's order (read-only; empty when there are none).</returns>
    /// <exception cref="RequestValidationException">Field <c>norenordno</c>: the id is <see langword="null"/>.</exception>
    public IReadOnlyList<OrderHistoryEntry> OrderHistory(string orderId, CancellationToken cancellationToken = default) =>
        Engine.Call(OrderBookEndpoints.OrderHistory(ClientId, Engine.Log, orderId), cancellationToken);

    /// <summary>The async form of <see cref="OrderHistory"/>.</summary>
    /// <param name="orderId">The order number (<c>norenordno</c>).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The entries, in the server's order (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<OrderHistoryEntry>> OrderHistoryAsync(
        string orderId, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(OrderBookEndpoints.OrderHistory(ClientId, Engine.Log, orderId), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>The day's fills (<c>TradeBook</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The trades (read-only; empty when there are none).</returns>
    public IReadOnlyList<Trade> Trades(CancellationToken cancellationToken = default) =>
        Engine.Call(OrderBookEndpoints.Trades(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="Trades"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The trades (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<Trade>> TradesAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(OrderBookEndpoints.Trades(ClientId, Engine.Log), cancellationToken).ConfigureAwait(false);

    /// <summary>The pending GTT and OCO alerts (<c>GetPendingGTTOrder</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The alerts (read-only; empty when there are none).</returns>
    public IReadOnlyList<Gtt> PendingGtts(CancellationToken cancellationToken = default) =>
        Engine.Call(OrderBookEndpoints.PendingGtts(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="PendingGtts"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The alerts (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<Gtt>> PendingGttsAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(OrderBookEndpoints.PendingGtts(ClientId, Engine.Log), cancellationToken).ConfigureAwait(false);

    /// <summary>The triggered and cancelled GTT and OCO alerts (<c>GetTrgOi</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The alerts (read-only; empty when there are none).</returns>
    public IReadOnlyList<TriggeredGtt> TriggeredGtts(CancellationToken cancellationToken = default) =>
        Engine.Call(OrderBookEndpoints.TriggeredGtts(ClientId, Engine.Log), cancellationToken);

    /// <summary>The async form of <see cref="TriggeredGtts"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The alerts (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<TriggeredGtt>> TriggeredGttsAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(OrderBookEndpoints.TriggeredGtts(ClientId, Engine.Log), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>The GTT alert families enabled for the account (<c>GetEnabledGTTs</c>), such as <c>LTP</c>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The <c>ai_ts[].ai_t</c> values in the server's order (read-only; empty when there are none).</returns>
    /// <exception cref="ResponseParseException"><c>ai_ts</c> is not a list of objects with a text <c>ai_t</c>.</exception>
    public IReadOnlyList<string> GttAlertTypes(CancellationToken cancellationToken = default) =>
        Engine.Call(OrderBookEndpoints.GttAlertTypes(ClientId), cancellationToken);

    /// <summary>The async form of <see cref="GttAlertTypes"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The alert families in the server's order (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<string>> GttAlertTypesAsync(CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(OrderBookEndpoints.GttAlertTypes(ClientId), cancellationToken).ConfigureAwait(false);

    /// <summary>Instruments matching a text (<c>SearchScrip</c>).</summary>
    /// <param name="text">The search text, such as <c>"RELIANCE"</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The matches (read-only; empty when none match).</returns>
    /// <exception cref="RequestValidationException">Field <c>stext</c>: the text is <see langword="null"/>.</exception>
    public IReadOnlyList<ScripMatch> SearchInstruments(string text, CancellationToken cancellationToken = default) =>
        Engine.Call(MarketEndpoints.SearchInstruments(ClientId, Engine.Log, text), cancellationToken);

    /// <summary>The async form of <see cref="SearchInstruments"/>.</summary>
    /// <param name="text">The search text.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The matches (read-only; empty when none match).</returns>
    public async Task<IReadOnlyList<ScripMatch>> SearchInstrumentsAsync(
        string text, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(MarketEndpoints.SearchInstruments(ClientId, Engine.Log, text), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>The quote of one instrument (<c>GetQuotes</c>; client-side limit 100 per second, 1000 per minute).</summary>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="token">The instrument token as text, such as <c>"2885"</c> (sent as given).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The quote.</returns>
    /// <exception cref="RequestValidationException">Field <c>exch</c>, or <c>token</c> (<see langword="null"/>).</exception>
    public Quote Quote(Exchange exchange, string token, CancellationToken cancellationToken = default) =>
        Engine.Call(MarketEndpoints.Quote(ClientId, Engine.Log, exchange, token), cancellationToken);

    /// <summary>The async form of <see cref="Quote(Exchange, string, CancellationToken)"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="token">The instrument token as text.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The quote.</returns>
    public async Task<Quote> QuoteAsync(Exchange exchange, string token, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(MarketEndpoints.Quote(ClientId, Engine.Log, exchange, token), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>The details of one instrument (<c>GetSecurityInfo</c>).</summary>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="token">The instrument token as text (sent as given).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The details.</returns>
    /// <exception cref="RequestValidationException">Field <c>exch</c>, or <c>token</c> (<see langword="null"/>).</exception>
    public SecurityInfo SecurityInfo(Exchange exchange, string token, CancellationToken cancellationToken = default) =>
        Engine.Call(MarketEndpoints.SecurityInfo(ClientId, Engine.Log, exchange, token), cancellationToken);

    /// <summary>The async form of <see cref="SecurityInfo(Exchange, string, CancellationToken)"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="token">The instrument token as text.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The details.</returns>
    public async Task<SecurityInfo> SecurityInfoAsync(
        Exchange exchange, string token, CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(MarketEndpoints.SecurityInfo(ClientId, Engine.Log, exchange, token), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// The option contracts around a strike (<c>GetOptionChain</c>; client-side limit 5 per second, 60 per minute, fixed).
    /// For continuous watching use the stream's live option chain, which sends no REST request.
    /// </summary>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="tradingSymbol">An option's trading symbol (<c>tsym</c>).</param>
    /// <param name="strikePrice">The centre strike (<c>strprc</c>): a decimal, decimal text, an integer or a double.</param>
    /// <param name="count">Strikes on each side (<c>cnt</c>), 1 to 50.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The contracts (read-only; empty when there are none).</returns>
    /// <exception cref="RequestValidationException">
    /// Field <c>exch</c>; or every failing one of <c>tsym</c>, <c>strprc</c> and <c>cnt</c> (outside 1 to 50).
    /// </exception>
    public IReadOnlyList<OptionContract> OptionChain(
        Exchange exchange,
        string tradingSymbol,
        PriceInput strikePrice,
        int count,
        CancellationToken cancellationToken = default) =>
        Engine.Call(
            MarketEndpoints.OptionChain(ClientId, Engine.Log, exchange, tradingSymbol, strikePrice, count), cancellationToken);

    /// <summary>The async form of <see cref="OptionChain"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">An option's trading symbol.</param>
    /// <param name="strikePrice">The centre strike.</param>
    /// <param name="count">Strikes on each side, 1 to 50.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The contracts (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<OptionContract>> OptionChainAsync(
        Exchange exchange,
        string tradingSymbol,
        PriceInput strikePrice,
        int count,
        CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
            MarketEndpoints.OptionChain(ClientId, Engine.Log, exchange, tradingSymbol, strikePrice, count),
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Intraday candles (<c>TPSeries</c>; client-side limit 100 per second, 1000 per minute), newest first. The docs'
    /// windows: NSE/BSE 360 days, MCX 70 days, NFO/BFO/CDS/BCD 65 days.
    /// </summary>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="token">The instrument token as text.</param>
    /// <param name="parameters">The window and interval; <see langword="null"/> sends none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The candles (read-only; empty when there are none).</returns>
    /// <exception cref="RequestValidationException">
    /// Field <c>exch</c>; <c>time</c> (a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Local"/> or
    /// <see cref="DateTimeKind.Unspecified"/>, such as <see cref="DateTime.Now"/>); or <c>token</c> and <c>intrv</c>.
    /// </exception>
    public IReadOnlyList<Candle> HistoricalData(
        Exchange exchange,
        string token,
        HistoricalDataParams? parameters = null,
        CancellationToken cancellationToken = default) =>
        Engine.Call(MarketEndpoints.HistoricalData(ClientId, Engine.Log, exchange, token, parameters), cancellationToken);

    /// <summary>The async form of <see cref="HistoricalData"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="token">The instrument token as text.</param>
    /// <param name="parameters">The window and interval; <see langword="null"/> sends none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The candles (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<Candle>> HistoricalDataAsync(
        Exchange exchange,
        string token,
        HistoricalDataParams? parameters = null,
        CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(
            MarketEndpoints.HistoricalData(ClientId, Engine.Log, exchange, token, parameters),
            cancellationToken).ConfigureAwait(false);

    /// <summary>Daily candles (<c>EODChartData</c>).</summary>
    /// <param name="exchange">The exchange (text converts in any case).</param>
    /// <param name="tradingSymbol">The trading symbol, such as <c>"RELIANCE-EQ"</c> (sent as <c>EXCH:TSYM</c>).</param>
    /// <param name="from">The first day: a <see cref="DateOnly"/> (00:00 IST), a <see cref="DateTimeOffset"/>, a UTC
    /// <see cref="DateTime"/> or epoch seconds.</param>
    /// <param name="to">The last day, in the same forms.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The candles (read-only; empty when there are none).</returns>
    /// <exception cref="RequestValidationException">Field <c>exch</c>, <c>tsym</c> or <c>time</c>.</exception>
    public IReadOnlyList<DailyCandle> DailyHistory(
        Exchange exchange,
        string tradingSymbol,
        TimeInput from,
        TimeInput to,
        CancellationToken cancellationToken = default) =>
        Engine.Call(MarketEndpoints.DailyHistory(Engine.Log, exchange, tradingSymbol, from, to), cancellationToken);

    /// <summary>The async form of <see cref="DailyHistory"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">The trading symbol.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The candles (read-only; empty when there are none).</returns>
    public async Task<IReadOnlyList<DailyCandle>> DailyHistoryAsync(
        Exchange exchange,
        string tradingSymbol,
        TimeInput from,
        TimeInput to,
        CancellationToken cancellationToken = default) =>
        await Engine.CallAsync(MarketEndpoints.DailyHistory(Engine.Log, exchange, tradingSymbol, from, to), cancellationToken)
            .ConfigureAwait(false);
}

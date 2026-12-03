using System.Collections.Frozen;
using System.Globalization;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using QuoteModel = TradeSmartOnline.Sdk.Models.Quote;
using SecurityInfoModel = TradeSmartOnline.Sdk.Models.SecurityInfo;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The market data reads <c>SearchScrip</c>, <c>GetQuotes</c>, <c>GetSecurityInfo</c>, <c>GetOptionChain</c>,
/// <c>TPSeries</c> and <c>EODChartData</c> (contract §2.3, §4.3; Python <c>endpoints/market.py</c>). Arguments are
/// checked in Python's order: the exchange alone first, then (option chain, historical data) the times, then the other
/// fields together in one <see cref="RequestValidationException"/>.
/// </summary>
internal static class MarketEndpoints
{
    /// <summary>The largest <c>count</c> (strikes per side, wire <c>cnt</c>) of <c>OptionChain</c> (§2.3).</summary>
    public const int MaxOptionChainCount = 50;

    private const string SearchScripName = "SearchScrip";
    private const string GetQuotesName = "GetQuotes";
    private const string GetSecurityInfoName = "GetSecurityInfo";
    private const string GetOptionChainName = "GetOptionChain";
    private const string TpSeriesName = "TPSeries";
    private const string EodChartDataName = "EODChartData";

    /// <summary>The <c>TPSeries</c> intervals in minutes, compared as text.</summary>
    private static readonly FrozenSet<string> TpsIntervals =
        ModelSupport.Keys("1", "3", "5", "10", "15", "30", "60", "120", "240");

    /// <summary><c>SearchInstruments(text)</c>: <c>uid</c>, <c>stext</c>; rows from <c>values</c>.</summary>
    /// <exception cref="RequestValidationException">Field <c>stext</c>: the text is <see langword="null"/>.</exception>
    public static CallSpec<IReadOnlyList<ScripMatch>> SearchInstruments(string uid, SdkLog log, string? text) => Reads.Read(
        SearchScripName,
        Reads.Payload(("uid", uid), ("stext", Reads.Text(text, "stext"))),
        Expect.Object,
        allowEmpty: true,
        Reads.Values(SearchScripName, Reads.Context(log, SearchScripName), ScripMatch.Parse));

    /// <summary><c>Quote(exchange, token)</c>: <c>uid</c>, <c>exch</c>, <c>token</c> (rate group <c>quotes</c>).</summary>
    /// <exception cref="RequestValidationException">Field <c>exch</c> or <c>token</c>.</exception>
    public static CallSpec<Quote> Quote(string uid, SdkLog log, Exchange exchange, string? token) => Reads.Read(
        GetQuotesName,
        ExchangeToken(uid, exchange, token),
        Expect.Object,
        allowEmpty: false,
        Reads.Object(GetQuotesName, Reads.Context(log, GetQuotesName), QuoteModel.Parse));

    /// <summary><c>SecurityInfo(exchange, token)</c>: as <see cref="Quote"/>.</summary>
    /// <exception cref="RequestValidationException">Field <c>exch</c> or <c>token</c>.</exception>
    public static CallSpec<SecurityInfo> SecurityInfo(string uid, SdkLog log, Exchange exchange, string? token) => Reads.Read(
        GetSecurityInfoName,
        ExchangeToken(uid, exchange, token),
        Expect.Object,
        allowEmpty: false,
        Reads.Object(GetSecurityInfoName, Reads.Context(log, GetSecurityInfoName), SecurityInfoModel.Parse));

    /// <summary>
    /// <c>OptionChain(exchange, tradingSymbol, strikePrice, count)</c>: <c>uid, exch, tsym, strprc, cnt</c>; rows from
    /// <c>values</c> (rate group <c>option_chain</c>).
    /// </summary>
    /// <exception cref="RequestValidationException">
    /// Field <c>exch</c>; or every failing one of <c>tsym</c> (<see langword="null"/>), <c>strprc</c> (no strike, blank
    /// text, or not a price) and <c>cnt</c> (outside 1 to <see cref="MaxOptionChainCount"/>).
    /// </exception>
    public static CallSpec<IReadOnlyList<OptionContract>> OptionChain(
        string uid, SdkLog log, Exchange exchange, string? tradingSymbol, PriceInput strikePrice, int count)
    {
        string exch = Reads.ExchangeCode(exchange);
        var errors = new List<FieldError>();
        if (tradingSymbol is null)
        {
            errors.Add(Error("tsym", "string_type", "must be a string"));
        }

        string? strike = null;
        if (strikePrice.Kind == PriceInput.Form.None
            || (strikePrice.Kind == PriceInput.Form.Text && Whitespace.IsBlank(strikePrice.Text!)))
        {
            errors.Add(Error("strprc", "missing", "Field required")); // Python: blank is not given
        }
        else
        {
            try
            {
                strike = PriceText.Of(strikePrice, "strprc");
            }
            catch (RequestValidationException refused)
            {
                errors.AddRange(refused.Errors);
            }
        }

        if (count < 1)
        {
            errors.Add(Error("cnt", "greater_than_equal", "must be at least 1"));
        }
        else if (count > MaxOptionChainCount)
        {
            errors.Add(Error(
                "cnt", "less_than_equal", "must be at most " + MaxOptionChainCount.ToString(CultureInfo.InvariantCulture)));
        }

        if (errors.Count > 0 || tradingSymbol is null || strike is null)
        {
            throw new RequestValidationException(errors);
        }

        return Reads.Read(
            GetOptionChainName,
            Reads.Payload(
                ("uid", uid),
                ("exch", exch),
                ("tsym", tradingSymbol),
                ("strprc", strike),
                ("cnt", count.ToString(CultureInfo.InvariantCulture))),
            Expect.Object,
            allowEmpty: true,
            Reads.Values(GetOptionChainName, Reads.Context(log, GetOptionChainName), OptionContract.Parse));
    }

    /// <summary>
    /// <c>HistoricalData(exchange, token, p)</c>: <c>uid, exch, token[, st, et, intrv]</c>, each optional key omitted when
    /// not set (rate group <c>tpseries</c>).
    /// </summary>
    /// <exception cref="RequestValidationException">
    /// Field <c>exch</c>, then <c>time</c>, then every failing one of <c>token</c> and <c>intrv</c>.
    /// </exception>
    public static CallSpec<IReadOnlyList<Candle>> HistoricalData(
        string uid, SdkLog log, Exchange exchange, string? token, HistoricalDataParams? parameters)
    {
        string exch = Reads.ExchangeCode(exchange);
        parameters ??= new HistoricalDataParams();
        string? st = parameters.From is { } from ? Reads.Epoch(from) : null;
        string? et = parameters.To is { } to ? Reads.Epoch(to) : null;
        string? interval = parameters.Interval;
        var errors = new List<FieldError>();
        if (token is null)
        {
            errors.Add(Error("token", "string_type", "must be a string"));
        }

        if (interval is not null && !TpsIntervals.Contains(interval))
        {
            errors.Add(Error("intrv", "value_error", "interval must be one of 1, 3, 5, 10, 15, 30, 60, 120, 240 (minutes)"));
        }

        if (errors.Count > 0 || token is null)
        {
            throw new RequestValidationException(errors);
        }

        OrderedMap payload = Reads.Payload(("uid", uid), ("exch", exch), ("token", token));
        if (st is not null)
        {
            payload.Set("st", st);
        }

        if (et is not null)
        {
            payload.Set("et", et);
        }

        if (interval is not null)
        {
            payload.Set("intrv", interval);
        }

        return Reads.Read(
            TpSeriesName,
            payload,
            Expect.List,
            allowEmpty: true,
            Reads.List(TpSeriesName, Reads.Context(log, TpSeriesName), Candle.Parse));
    }

    /// <summary>
    /// <c>DailyHistory(exchange, tradingSymbol, from, to)</c>: <c>sym</c> = <c>EXCH:TSYM</c>, <c>from</c>, <c>to</c>;
    /// documented without <c>uid</c>.
    /// </summary>
    /// <exception cref="RequestValidationException">Field <c>exch</c>, <c>tsym</c> or <c>time</c>.</exception>
    public static CallSpec<IReadOnlyList<DailyCandle>> DailyHistory(
        SdkLog log, Exchange exchange, string? tradingSymbol, TimeInput from, TimeInput to)
    {
        string sym = Reads.ExchangeCode(exchange) + ":" + Reads.Text(tradingSymbol, "tsym");
        ParseContext context = Reads.Context(log, EodChartDataName);
        return Reads.Read(
            EodChartDataName,
            Reads.Payload(("sym", sym), ("from", Reads.Epoch(from)), ("to", Reads.Epoch(to))),
            Expect.List,
            allowEmpty: true,
            (result, response) => DailyCandles(result, response, context));
    }

    private static OrderedMap ExchangeToken(string uid, Exchange exchange, string? token)
    {
        string exch = Reads.ExchangeCode(exchange);
        return Reads.Payload(("uid", uid), ("exch", exch), ("token", Reads.Text(token, "token")));
    }

    /// <summary><c>EODChartData</c> rows: a list of JSON-encoded strings (objects are accepted as they are).</summary>
    private static IReadOnlyList<DailyCandle> DailyCandles(Classified result, ResponseInfo response, ParseContext context)
    {
        if (result is Classified.Empty)
        {
            return ModelSupport.Own<DailyCandle>([]);
        }

        if (result is not Classified.Ok { Body: IReadOnlyList<object?> items })
        {
            throw Reads.ParseError(EodChartDataName, "expected a JSON list", response);
        }

        var rows = new DailyCandle[items.Count];
        for (int i = 0; i < rows.Length; i++)
        {
            object? decoded = items[i];
            if (decoded is string text)
            {
                try
                {
                    decoded = JsonReader.Parse(text);
                }
                catch (JsonParseException)
                {
                    throw Reads.ParseError(EodChartDataName, "element is not valid JSON", response);
                }
            }

            rows[i] = decoded is IReadOnlyDictionary<string, object?> row
                ? DailyCandle.Parse(row, context)
                : throw Reads.ParseError(EodChartDataName, "element is not a JSON object", response);
        }

        return ModelSupport.Own(rows);
    }

    private static FieldError Error(string field, string type, string message) => new([field], message, type);
}

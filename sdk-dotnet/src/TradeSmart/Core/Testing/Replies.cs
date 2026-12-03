using System.Buffers;
using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>
/// The offline broker's reply builders (contract §16 "Shapes"): pure functions returning wire records with the
/// documented field names, every key of the matching file in <c>specifications/test-fixtures/</c> included. Prices and
/// money are <see cref="decimal"/> until they become wire text. A wire record is an
/// <see cref="OrderedDictionary{TKey,TValue}"/> of text, nested records and lists (<see cref="Wire"/>); the JSON writer
/// (<see cref="Json"/>) writes it in key order.
/// </summary>
internal static class Replies
{
    /// <summary>India Standard Time; every time the broker shows is IST.</summary>
    public static readonly TimeSpan Ist = new(5, 30, 0);

    /// <summary>Product code to its display alias (<c>s_prdt_ali</c>).</summary>
    public static readonly IReadOnlyDictionary<string, string> ProductAlias = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["C"] = "CNC",
        ["I"] = "MIS",
        ["M"] = "NRML",
        ["H"] = "CO",
        ["B"] = "BO",
        ["F"] = "MTF",
    };

    /// <summary>The friendly <c>SetQuote</c> names and their wire keys, in the order an error lists them.</summary>
    public static readonly OrderedDictionary<string, string> QuoteFields = new(StringComparer.Ordinal)
    {
        ["lastPrice"] = "lp",
        ["open"] = "o",
        ["high"] = "h",
        ["low"] = "l",
        ["close"] = "c",
        ["volume"] = "v",
        ["oi"] = "oi",
        ["changePercent"] = "pc",
        ["bid"] = "bp1",
        ["ask"] = "sp1",
        ["bidQty"] = "bq1",
        ["askQty"] = "sq1",
    };

    /// <summary>The friendly <c>SetCandles</c> names and their wire keys.</summary>
    public static readonly OrderedDictionary<string, string> CandleFields = new(StringComparer.Ordinal)
    {
        ["open"] = "into",
        ["high"] = "inth",
        ["low"] = "intl",
        ["close"] = "intc",
        ["volume"] = "intv",
        ["oi"] = "intoi",
        ["vwap"] = "intvwap",
    };

    /// <summary>
    /// Quote wire keys a test may set, and whether each takes a number: the fields of the <c>Quote</c> and
    /// <c>DepthFeed</c> models (numbers: Price, StreamPrice, Volume, Quantity, EpochTime) without the message identity
    /// (<c>t</c>, <c>e</c>, <c>tk</c>, <c>ssboe</c>), plus <c>lut</c>, <c>ft</c> and the friendly names' keys
    /// (<c>OfflineBrokerRestTests</c> checks this table against <c>specifications/models.json</c>).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, bool> QuoteWire = Keys(
        numeric: "pp ls ti sptprc lut lp uc lc ulpp llpp wk52_h wk52_l oi toi strprc nav o c h l v ap ltq tbq tsq "
            + "bp1 bp2 bp3 bp4 bp5 sp1 sp2 sp3 sp4 sp5 bq1 bq2 bq3 bq4 bq5 sq1 sq2 sq3 sq4 sq5 bo1 bo2 bo3 bo4 bo5 "
            + "so1 so2 so3 so4 so5 scrip_base_prc issuecap poi cp ue le 52h 52l ft pc",
        text: "stat request_time exch tsym token mult cname symname seg exd instname optt isin prcftr_d ltt ltd "
            + "und_exch und_tk ord_msg e_date cutof_all ts");

    /// <summary>Candle wire keys a test may set (<c>time</c> is checked on its own): <c>Candle</c> and <c>DailyCandle</c>.</summary>
    public static readonly IReadOnlyDictionary<string, bool> CandleWire = Keys(
        numeric: "ssboe into inth intl intc intvwap intv v intoi oi", text: "stat");

    /// <summary>The position quantity keys.</summary>
    public static readonly string[] PositionQuantities =
        ["netqty", "daybuyqty", "daysellqty", "cfbuyqty", "cfsellqty", "openbuyqty", "opensellqty"];

    /// <summary>The position amount keys.</summary>
    public static readonly string[] PositionAmounts =
    [
        "netavgprc", "dayavgprc", "daybuyavgprc", "daysellavgprc", "daybuyamt", "daysellamt", "cforgavgprc",
        "cfbuyavgprc", "cfsellavgprc", "cfbuyamt", "cfsellamt", "totbuyamt", "totsellamt", "totbuyavgprc",
        "totsellavgprc", "lp", "rpnl", "bep", "openbuyamt", "opensellamt", "openbuyavgprc", "opensellavgprc", "upldprc",
        "netupldprc",
    ];

    private static readonly IReadOnlyDictionary<string, string> Segments = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["NSE"] = "EQT",
        ["BSE"] = "EQT",
        ["NFO"] = "DER",
        ["BFO"] = "DER",
        ["CDS"] = "FX",
        ["BCD"] = "FX",
        ["MCX"] = "COM",
    };

    private static readonly string[] Months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
    private static readonly string[] Depth = Sides("bp", "sp");
    private static readonly string[] DepthQuantities = Sides("bq", "sq", "bo", "so");
    private static readonly string[] HistoryOnly = ["rpt", "pan", "introp_exch"];

    private static readonly string[] LimitsZero =
    [
        "cash", "payin", "payout", "brkcollamt", "unclearedcash", "aux_daycash", "aux_brkcollamt", "aux_unclearedcash",
        "daycash", "turnoverlmt", "pendordvallmt", "remarks_amt", "blk_amt", "cac_daycash",
    ];

    private static readonly string[] HoldingZero =
        ["holdqty", "dpqty", "npoadqty", "brkcolqty", "colqty", "benqty", "unplgdqty", "btstqty", "btstcolqty", "usedqty"];

    private static readonly string[] ChainKeys =
        ["exch", "token", "tsym", "optt", "pp", "ls", "ti", "strprc", "instname", "cname", "dname"];

    private static readonly string[] PositionUpdateKeys =
    [
        "exch", "token", "tsym", "uid", "actid", "prd", "daybuyqty", "daysellqty", "daybuyamt", "daysellamt",
        "cfbuyqty", "cfsellqty", "cfbuyamt", "cfsellamt", "openbuyqty", "opensellqty", "openbuyamt", "opensellamt",
        "rpnl", "netqty", "totbuyamt", "totsellamt", "totbuyavgprc", "totsellavgprc",
    ];

    // ------------------------------------------------------------------ wire records and values

    /// <summary>A new, empty wire record.</summary>
    public static OrderedDictionary<string, object?> Wire() => new(StringComparer.Ordinal);

    /// <summary>A read-only view of <paramref name="record"/>.</summary>
    public static IReadOnlyDictionary<string, object?> ReadOnly(OrderedDictionary<string, object?> record) =>
        new ReadOnlyDictionary<string, object?>(record);

    private static Dictionary<string, bool> Keys(string numeric, string text)
    {
        var keys = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string key in text.Split(' '))
        {
            keys[key] = false;
        }

        foreach (string key in numeric.Split(' '))
        {
            keys[key] = true;
        }

        return keys;
    }

    private static string[] Sides(params string[] prefixes) =>
        [.. prefixes.SelectMany(prefix => Enumerable.Range(1, 5).Select(n => prefix + n.ToString(CultureInfo.InvariantCulture)))];

    /// <summary>
    /// A value as text: a string as it is, a number by its plain text, a boolean as <c>true</c>/<c>false</c>, and
    /// <paramref name="fallback"/> for <see langword="null"/> and anything else (a record, a list).
    /// </summary>
    public static string Text(object? value, string fallback = "") => value switch
    {
        string text => text,
        decimal number => Decimals.Plain(number),
        JsonNumber number => number.Text,
        int or long or short or byte or BigInteger => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        bool flag => flag ? "true" : "false",
        _ => fallback,
    };

    /// <summary>
    /// The value as a decimal, or <see langword="null"/> when it is not a number: text in the decimal grammar
    /// (surrounding whitespace allowed), a JSON number, a <see cref="decimal"/>, an integer, a finite binary number
    /// (read through its shortest text) or a <see cref="PriceInput"/>.
    /// </summary>
    public static decimal? ToDecimal(object? value)
    {
        switch (value)
        {
            case string text:
                return Decimals.TryParse(Whitespace.Strip(text), out decimal parsed) ? parsed : null;
            case JsonNumber number:
                return Decimals.TryParse(number.Text, out decimal read) ? read : null;
            case decimal number:
                return number;
            case int or long or short or byte or sbyte or ushort or uint:
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            case PriceInput price:
                return FromPrice(price);
            case IConvertible binary when value is double or float:
                return FromPrice(binary.ToDouble(CultureInfo.InvariantCulture));
            default:
                return null;
        }
    }

    private static decimal? FromPrice(PriceInput price)
    {
        try
        {
            return Decimals.TryParse(Core.Wire.PriceText.Of(price, "value"), out decimal value) ? value : null;
        }
        catch (RequestValidationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A test-given value as wire text: numbers become plain decimal text, booleans <c>true</c>/<c>false</c>; records
    /// and lists are converted the same way at every depth; anything else becomes its text (a NaN stays visible, so its
    /// field check refuses it).
    /// </summary>
    public static object? WireValue(object? value)
    {
        switch (value)
        {
            case null or string:
                return value;
            case bool flag:
                return flag ? "true" : "false";
            case IReadOnlyDictionary<string, object?> map:
                OrderedDictionary<string, object?> record = Wire();
                foreach (KeyValuePair<string, object?> entry in map)
                {
                    record[entry.Key] = WireValue(entry.Value);
                }

                return record;
            case IDictionary map:
                OrderedDictionary<string, object?> converted = Wire();
                foreach (DictionaryEntry entry in map)
                {
                    converted[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!] = WireValue(entry.Value);
                }

                return converted;
            case IEnumerable list:
                return list.Cast<object?>().Select(WireValue).ToList();
            default:
                return ToDecimal(value) is { } number
                    ? Decimals.Plain(number)
                    : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// A test-given reply body as a JSON-writable value: records, lists, text, booleans, <see langword="null"/>,
    /// integers of every type (signed, unsigned and big) and decimals (a binary number becomes its shortest decimal).
    /// </summary>
    /// <exception cref="ArgumentException">A non-finite number, a key that is not text, or another type.</exception>
    public static object? JsonValue(object? value)
    {
        switch (value)
        {
            case null or string or bool or JsonNumber:
                return value;
            case IDictionary map:
                OrderedDictionary<string, object?> record = Wire();
                foreach (DictionaryEntry entry in map)
                {
                    if (entry.Key is not string key)
                    {
                        throw new ArgumentException("a reply's keys must be strings", nameof(value));
                    }

                    record[key] = JsonValue(entry.Value);
                }

                return record;
            case IReadOnlyDictionary<string, object?> map:
                OrderedDictionary<string, object?> copy = Wire();
                foreach (KeyValuePair<string, object?> entry in map)
                {
                    copy[entry.Key] = JsonValue(entry.Value);
                }

                return copy;
            case IEnumerable list:
                return list.Cast<object?>().Select(JsonValue).ToList();
            case int or long or short or byte or sbyte or ushort or uint:
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            case ulong or BigInteger or Int128 or UInt128:
                // Beyond the long range: written as its exact digits.
                return new JsonNumber(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            default:
                return (value is decimal or double or float ? ToDecimal(value) : null)
                    ?? throw new ArgumentException(
                        "a reply holds only records, lists, text, booleans, null and finite numbers, not a "
                        + value.GetType().Name,
                        nameof(value));
        }
    }

    /// <summary>A number with trailing zeros removed (<c>101.50</c> becomes <c>101.5</c>).</summary>
    public static decimal Normal(decimal value) => value / 1.000000000000000000000000000000000m;

    /// <summary>A price with at least two decimals (<c>101.5</c> becomes <c>101.50</c>).</summary>
    public static string PriceText(decimal? value, string empty = "0.00") =>
        value is { } number ? Decimals.Plain(Normal(number) + 0.00m) : empty;

    /// <summary>An average price rounded half-up to two decimals, as the API shows averages.</summary>
    public static string AverageText(decimal? value, string empty = "0.00") =>
        value is { } number ? Decimals.Plain(decimal.Round(number, 2, MidpointRounding.AwayFromZero) + 0.00m) : empty;

    // ------------------------------------------------------------------ JSON

    /// <summary><paramref name="value"/> as compact JSON (records in key order; a number as its plain text).</summary>
    public static string Json(object? value) => Encoding.UTF8.GetString(JsonBytes(value));

    /// <summary><paramref name="value"/> as compact JSON, UTF-8.</summary>
    public static byte[] JsonBytes(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteJson(writer, value);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteJson(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case JsonNumber number:
                writer.WriteRawValue(number.Text, skipInputValidation: true);
                break;
            case decimal number:
                writer.WriteRawValue(Decimals.Plain(number), skipInputValidation: true);
                break;
            case long or int:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset time:
                writer.WriteStringValue(RequestTime(time));
                break;
            case IReadOnlyDictionary<string, object?> map:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> entry in map)
                {
                    writer.WritePropertyName(entry.Key);
                    WriteJson(writer, entry.Value);
                }

                writer.WriteEndObject();
                break;
            case IEnumerable list:
                writer.WriteStartArray();
                foreach (object? item in list)
                {
                    WriteJson(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    // ------------------------------------------------------------------ times

    /// <summary>The IST day (<c>yyMMdd</c>) of the synthetic order and alert ids.</summary>
    public static string IdDay(DateTimeOffset when) => when.ToOffset(Ist).ToString("yyMMdd", CultureInfo.InvariantCulture);

    /// <summary><c>HH:mm:ss dd-MM-yyyy</c> in IST (<c>request_time</c>, <c>norentm</c>).</summary>
    public static string RequestTime(DateTimeOffset when) =>
        when.ToOffset(Ist).ToString("HH:mm:ss dd-MM-yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>dd-MM-yyyy HH:mm:ss</c> in IST (<c>fltm</c>, <c>exch_tm</c>).</summary>
    public static string FillTime(DateTimeOffset when) =>
        when.ToOffset(Ist).ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Epoch seconds as text.</summary>
    public static string Epoch(DateTimeOffset when) => when.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    /// <summary>A stored alert's time (<c>norentm</c>); now when it has none.</summary>
    private static DateTimeOffset Stamp(object? value) => value is DateTimeOffset time ? time : DateTimeOffset.UtcNow;

    private static string Dmy(DateOnly day) =>
        day.Day.ToString("00", CultureInfo.InvariantCulture) + "-" + Months[day.Month - 1] + "-"
        + day.Year.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether <paramref name="value"/> is a time a candle may carry: a <see cref="DateTimeOffset"/>, a
    /// <see cref="DateTime"/> of kind <see cref="DateTimeKind.Utc"/> (another kind has no offset) or a
    /// <see cref="DateOnly"/>.
    /// </summary>
    public static bool IsTime(object? value) =>
        value is DateTimeOffset or DateOnly or DateTime { Kind: DateTimeKind.Utc };

    private static DateTimeOffset InstantOf(object time) => time switch
    {
        DateOnly day => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Ist),
        DateTime utc => new DateTimeOffset(utc),
        _ => (DateTimeOffset)time,
    };

    private static DateOnly DayOf(object time) =>
        time is DateOnly day ? day : DateOnly.FromDateTime(InstantOf(time).ToOffset(Ist).DateTime);

    // ------------------------------------------------------------------ instrument helpers

    private static string Str(IReadOnlyDictionary<string, object?>? record, string key, string fallback) =>
        record is not null && record.TryGetValue(key, out object? value) && value is string text ? text : fallback;

    /// <summary>Instrument fields every record repeats, with defaults for an instrument never added.</summary>
    private static OrderedDictionary<string, object?> Base(IReadOnlyDictionary<string, object?>? instrument)
    {
        OrderedDictionary<string, object?> record = Wire();
        record["token"] = Str(instrument, "token", "");
        record["pp"] = Str(instrument, "pp", "2");
        record["ls"] = Str(instrument, "ls", "1");
        record["ti"] = Str(instrument, "ti", "0.05");
        record["instname"] = Str(instrument, "instname", "");
        record["symname"] = Str(instrument, "symname", "");
        record["cname"] = Str(instrument, "cname", "");
        record["dname"] = Str(instrument, "dname", "");
        record["mult"] = "1";
        record["prcftr"] = "1.000000";
        return record;
    }

    /// <summary>The display alias of a product code.</summary>
    public static string Alias(string product) => ProductAlias.GetValueOrDefault(product, product);

    /// <summary>The segment of an exchange code, or empty.</summary>
    public static string Segment(string exchange) => Segments.GetValueOrDefault(exchange, "");

    private static void PutAll(OrderedDictionary<string, object?> target, IEnumerable<KeyValuePair<string, object?>> source)
    {
        foreach (KeyValuePair<string, object?> entry in source)
        {
            target[entry.Key] = entry.Value;
        }
    }

    private static List<OrderedDictionary<string, object?>> Copies(IEnumerable<IReadOnlyDictionary<string, object?>> rows) =>
        [.. rows.Select(row => new OrderedDictionary<string, object?>(row, StringComparer.Ordinal))];

    // ------------------------------------------------------------------ instruments

    /// <summary>An instrument as a <c>SearchScrip</c> match (also the chain and the script master's source).</summary>
    /// <exception cref="ArgumentException">The tick size or the strike is not a number.</exception>
    public static OrderedDictionary<string, object?> InstrumentRow(Sdk.Testing.Instrument instrument)
    {
        decimal tick = ToDecimal(instrument.TickSize)
            ?? throw new ArgumentException("TickSize must be a number", nameof(instrument));
        decimal? strike = null;
        if (instrument.Strike is { } given)
        {
            strike = ToDecimal(given) ?? throw new ArgumentException("Strike must be a number", nameof(instrument));
        }

        OrderedDictionary<string, object?> row = Wire();
        row["exch"] = instrument.Exchange;
        row["token"] = instrument.Token;
        row["tsym"] = instrument.Symbol;
        row["cname"] = instrument.Symbol;
        row["dname"] = instrument.Symbol;
        row["instname"] = instrument.InstrumentType;
        row["symname"] = instrument.Underlying ?? instrument.Symbol.Split('-')[0];
        row["seg"] = Segment(instrument.Exchange);
        decimal normalTick = Normal(tick);
        row["pp"] = Math.Max(2, (int)normalTick.Scale).ToString(CultureInfo.InvariantCulture);
        row["ls"] = instrument.LotSize.ToString(CultureInfo.InvariantCulture);
        row["ti"] = Decimals.Plain(normalTick);
        if (instrument.OptionType is not null)
        {
            row["optt"] = instrument.OptionType;
        }
        else if (instrument.InstrumentType.StartsWith("FUT", StringComparison.OrdinalIgnoreCase))
        {
            row["optt"] = "XX";
        }

        if (strike is not null)
        {
            row["strprc"] = PriceText(strike);
        }

        if (instrument.Expiry is { } expiry)
        {
            row["exd"] = Dmy(expiry);
        }

        foreach (KeyValuePair<string, object?> entry in instrument.Extra ?? new Dictionary<string, object?>())
        {
            row[entry.Key] = WireValue(entry.Value);
        }

        return row;
    }

    /// <summary>The <c>SearchScrip</c> reply.</summary>
    public static OrderedDictionary<string, object?> SearchScrip(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["stat"] = "Ok";
        reply["values"] = Copies(rows);
        return reply;
    }

    /// <summary>The <c>GetOptionChain</c> reply.</summary>
    public static OrderedDictionary<string, object?> OptionChain(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        var values = new List<OrderedDictionary<string, object?>>();
        foreach (IReadOnlyDictionary<string, object?> instrument in rows)
        {
            OrderedDictionary<string, object?> row = Wire();
            foreach (string key in ChainKeys)
            {
                row[key] = instrument.GetValueOrDefault(key);
            }

            values.Add(row);
        }

        OrderedDictionary<string, object?> reply = Wire();
        reply["stat"] = "Ok";
        reply["values"] = values;
        return reply;
    }

    /// <summary>The <c>GetSecurityInfo</c> reply (values the test did not set are empty).</summary>
    public static OrderedDictionary<string, object?> SecurityInfo(IReadOnlyDictionary<string, object?> instrument, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["stat"] = "Ok";
        reply["isin"] = "";
        reply["issue_d"] = "";
        reply["listing_d"] = "";
        reply["uc"] = "";
        reply["lc"] = "";
        reply["prcftr_d"] = "(1 / 1 ) * (1 / 1)";
        reply["frzqty"] = "";
        PutAll(reply, Base(instrument));
        PutAll(reply, instrument);
        return reply;
    }

    // ------------------------------------------------------------------ market data

    /// <summary>The <c>GetQuotes</c> reply: the instrument, zero defaults, then the fields the test set.</summary>
    public static OrderedDictionary<string, object?> Quote(
        string exchange,
        string token,
        IReadOnlyDictionary<string, object?>? instrument,
        IReadOnlyDictionary<string, object?> fields,
        DateTimeOffset when)
    {
        DateTimeOffset ist = when.ToOffset(Ist);
        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["stat"] = "Ok";
        reply["exch"] = exchange;
        reply["tsym"] = Str(instrument, "tsym", "");
        reply["seg"] = Segment(exchange);
        reply["isin"] = "";
        reply["lut"] = Epoch(when);
        foreach (string key in (string[])["uc", "lc", "ulpp", "llpp", "wk52_h", "wk52_l"])
        {
            reply[key] = "";
        }

        reply["toi"] = "0";
        reply["issuecap"] = "";
        reply["cutof_all"] = "false";
        reply["prcftr_d"] = "(1 / 1 ) * (1 / 1)";
        reply["ltq"] = "0";
        reply["ltt"] = ist.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        reply["ltd"] = ist.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        reply["tbq"] = "0";
        reply["tsq"] = "0";
        OrderedDictionary<string, object?> shared = Base(instrument);
        shared.Remove("prcftr");
        shared.Remove("dname");
        PutAll(reply, shared);
        reply["token"] = token;
        foreach (string key in ((string[])["lp", "c", "h", "l", "ap", "o"]).Concat(Depth))
        {
            reply[key] = "0.00";
        }

        foreach (string key in ((string[])["v", "oi"]).Concat(DepthQuantities))
        {
            reply[key] = "0";
        }

        PutAll(reply, fields);
        return reply;
    }

    /// <summary>One <c>TPSeries</c> candle from friendly names or wire keys; <c>time</c> an instant, a day or text.</summary>
    public static OrderedDictionary<string, object?> CandleRow(IReadOnlyDictionary<string, object?> candle)
    {
        OrderedDictionary<string, object?> row = Wire();
        row["stat"] = "Ok";
        row["intvwap"] = "0.00";
        row["intv"] = "0";
        row["intoi"] = "0";
        CandleValues(row, candle);
        object? stamp = candle.GetValueOrDefault("time");
        if (stamp is not null && IsTime(stamp))
        {
            DateTimeOffset instant = InstantOf(stamp);
            row["time"] = FillTime(instant);
            row["ssboe"] = Epoch(instant);
        }
        else
        {
            row["time"] = stamp as string ?? "";
            row.TryAdd("ssboe", "0");
        }

        row.TryAdd("v", row["intv"]);
        row.TryAdd("oi", row["intoi"]);
        return row;
    }

    /// <summary>One <c>EODChartData</c> candle before encoding (<c>ssboe</c> is 00:00 UTC of the day).</summary>
    public static OrderedDictionary<string, object?> EodRecord(IReadOnlyDictionary<string, object?> candle)
    {
        OrderedDictionary<string, object?> row = Wire();
        CandleValues(row, candle);
        object? stamp = candle.GetValueOrDefault("time");
        if (stamp is not null && IsTime(stamp))
        {
            DateOnly day = DayOf(stamp);
            row["time"] = Dmy(day);
            row["ssboe"] = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
                .ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            row["time"] = stamp as string ?? "";
            row.TryAdd("ssboe", "0");
        }

        return row;
    }

    private static void CandleValues(OrderedDictionary<string, object?> row, IReadOnlyDictionary<string, object?> candle)
    {
        foreach (KeyValuePair<string, object?> entry in candle)
        {
            if (entry.Key != "time")
            {
                row[CandleFields.GetValueOrDefault(entry.Key, entry.Key)] = WireValue(entry.Value);
            }
        }
    }

    // ------------------------------------------------------------------ account

    /// <summary>The <c>Limits</c> reply: zero defaults, then the values the test set.</summary>
    public static OrderedDictionary<string, object?> Limits(IReadOnlyDictionary<string, object?> funds, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["stat"] = "Ok";
        reply["prfname"] = "OFFLINE";
        foreach (string key in LimitsZero)
        {
            reply[key] = "0.00";
        }

        reply["remarks_text"] = "";
        PutAll(reply, funds);
        return reply;
    }

    /// <summary>One <c>Holdings</c> record: zero defaults, then the test's wire fields.</summary>
    public static OrderedDictionary<string, object?> HoldingRow(IReadOnlyDictionary<string, object?> row)
    {
        OrderedDictionary<string, object?> record = Wire();
        record["stat"] = "Ok";
        record["exch_tsym"] = new List<object?>();
        foreach (string key in HoldingZero)
        {
            record[key] = "0";
        }

        record["upldprc"] = "0.00";
        PutAll(record, row);
        return record;
    }

    /// <summary>The <c>UserDetails</c> reply of the synthetic account, then the test's fields.</summary>
    public static OrderedDictionary<string, object?> UserDetails(
        string clientId, IReadOnlyDictionary<string, object?> user, DateTimeOffset when)
    {
        string[] exchanges = ["NSE", "NFO", "CDS", "MCX", "BSE", "BFO", "BCD"];
        var products = new List<OrderedDictionary<string, object?>>();
        foreach (string product in (string[])["C", "I", "M", "H", "B"])
        {
            OrderedDictionary<string, object?> entry = Wire();
            entry["prd"] = product;
            entry["s_prdt_ali"] = ProductAlias[product];
            entry["exch"] = exchanges;
            products.Add(entry);
        }

        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["uname"] = "Offline User";
        reply["m_num"] = "";
        reply["email"] = "offline.user@example.invalid";
        reply["access_type"] = new[] { "API" };
        reply["exarr"] = exchanges;
        reply["prarr"] = products;
        reply["orarr"] = new[] { "MKT", "LMT", "SL-LMT", "SL-MKT" };
        reply["brkname"] = "OFFLINE";
        reply["uid"] = clientId;
        reply["brnchid"] = "HO";
        reply["actid"] = clientId;
        reply["uprev"] = "INVESTOR";
        reply["stat"] = "Ok";
        PutAll(reply, user);
        return reply;
    }

    // ------------------------------------------------------------------ orders

    /// <summary>The <c>PlaceOrder</c> acknowledgement.</summary>
    public static OrderedDictionary<string, object?> PlaceAck(string orderId, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["stat"] = "Ok";
        reply["norenordno"] = orderId;
        return reply;
    }

    /// <summary>The <c>ModifyOrder</c> / <c>CancelOrder</c> acknowledgement (the live shape).</summary>
    public static OrderedDictionary<string, object?> OrderAck(string orderId, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["stat"] = "Ok";
        reply["request_time"] = RequestTime(when);
        reply["result"] = orderId;
        return reply;
    }

    /// <summary>The <c>ExitSNOOrder</c> acknowledgement (the documented success example).</summary>
    public static OrderedDictionary<string, object?> ExitAck(DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["stat"] = "Ok";
        reply["dmsg"] = "success";
        return reply;
    }

    /// <summary>A <c>Not_Ok</c> reply.</summary>
    public static OrderedDictionary<string, object?> NotOk(string message, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["stat"] = "Not_Ok";
        reply["request_time"] = RequestTime(when);
        reply["emsg"] = message;
        return reply;
    }

    /// <summary>The synthetic exchange order number of an order.</summary>
    public static string ExchangeOrderId(OrderState order) => "11" + order.Id;

    private static string PayloadText(OrderState order, string key, string fallback) =>
        order.Payload.TryGetValue(key, out object? value) && value is not null ? Text(value) : fallback;

    private static bool Present(object? value) => value is not null and not "";

    /// <summary>One <c>OrderBook</c> record of the order as it is now; <paramref name="when"/> is its last change.</summary>
    public static OrderedDictionary<string, object?> OrderRow(
        OrderState order, string placed, string clientId, IReadOnlyDictionary<string, object?>? instrument, DateTimeOffset when)
    {
        string status = order.Status;
        OrderedDictionary<string, object?> row = Wire();
        row["stat"] = "Ok";
        row["norenordno"] = order.Id;
        row["kidid"] = "1";
        row["uid"] = clientId;
        row["actid"] = clientId;
        row["exch"] = order.Exchange;
        row["tsym"] = order.Symbol;
        row["rejby"] = status == "REJECTED" ? "RMS" : "";
        row["src_uid"] = "";
        row["qty"] = order.Quantity.ToString(CultureInfo.InvariantCulture);
        row["ipaddr"] = "127.0.0.1";
        row["ordenttm"] = placed;
        row["trantype"] = order.Side;
        row["prctyp"] = order.OrderType;
        row["ret"] = PayloadText(order, "ret", "DAY");
        row["rejreason"] = order.RejectReason ?? "";
        row["ordersource"] = "API";
        row["prc"] = PriceText(order.Price);
        row["dscqty"] = PayloadText(order, "dscqty", "0");
        row["rprc"] = "0.00";
        row["brnchid"] = "HO";
        row["C"] = "C";
        row["s_prdt_ali"] = Alias(order.Product);
        row["prd"] = order.Product;
        row["status"] = status;
        row["st_intrn"] = status;
        row["norentm"] = RequestTime(when);
        row["remarks"] = PayloadText(order, "remarks", "");
        row["rqty"] = "0";
        row["ui_dev_code"] = clientId + "_API";
        PutAll(row, Base(instrument));
        foreach (string key in (string[])["blprc", "bpprc", "trailprc"])
        {
            object? leg = order.Payload.GetValueOrDefault(key); // bracket and cover order legs, only when sent
            if (Present(leg))
            {
                row[key] = PriceText(ToDecimal(leg));
            }
        }

        if (order.TriggerPrice is not null)
        {
            row["trgprc"] = PriceText(order.TriggerPrice);
        }

        if (status is not "PENDING" and not "REJECTED")
        {
            row["exchordid"] = ExchangeOrderId(order);
        }

        if (order.FilledQuantity > 0)
        {
            row["fillshares"] = order.FilledQuantity.ToString(CultureInfo.InvariantCulture);
            row["avgprc"] = AverageText(order.AveragePrice);
        }

        object? alertId = order.Payload.GetValueOrDefault("add_ord_id");
        if (Present(alertId))
        {
            row["add_ord_id"] = Text(alertId); // placed by a triggered GTT: the alert id
        }

        if (status == "CANCELED")
        {
            row["cancelqty"] = (order.Quantity - order.FilledQuantity).ToString(CultureInfo.InvariantCulture);
        }

        return row;
    }

    /// <summary>One <c>SingleOrdHist</c> record: the order row plus the report type.</summary>
    public static OrderedDictionary<string, object?> HistoryRow(
        OrderState order,
        string placed,
        string clientId,
        IReadOnlyDictionary<string, object?>? instrument,
        DateTimeOffset when,
        string report)
    {
        OrderedDictionary<string, object?> row = OrderRow(order, placed, clientId, instrument, when);
        row["rpt"] = report;
        row["pan"] = "";
        row["introp_exch"] = Segment(order.Exchange);
        return row;
    }

    /// <summary>The <c>OrderBook</c> record: the latest history row without the history-only keys.</summary>
    public static OrderedDictionary<string, object?> OrderBookRow(IReadOnlyDictionary<string, object?> latest)
    {
        OrderedDictionary<string, object?> row = Wire();
        PutAll(row, latest.Where(entry => !HistoryOnly.Contains(entry.Key)));
        return row;
    }

    /// <summary>One <c>TradeBook</c> record for one fill.</summary>
    public static OrderedDictionary<string, object?> TradeRow(
        OrderState order,
        string clientId,
        IReadOnlyDictionary<string, object?>? instrument,
        DateTimeOffset when,
        string fillId,
        long quantity,
        decimal price)
    {
        OrderedDictionary<string, object?> shared = Base(instrument);
        OrderedDictionary<string, object?> row = Wire();
        row["stat"] = "Ok";
        row["uid"] = clientId;
        row["actid"] = clientId;
        row["exch"] = order.Exchange;
        row["tsym"] = order.Symbol;
        row["norenordno"] = order.Id;
        row["qty"] = order.Quantity.ToString(CultureInfo.InvariantCulture);
        row["prd"] = order.Product;
        row["s_prdt_ali"] = Alias(order.Product);
        row["trantype"] = order.Side;
        row["prctyp"] = order.OrderType;
        row["fillshares"] = order.FilledQuantity.ToString(CultureInfo.InvariantCulture);
        row["avgprc"] = AverageText(order.AveragePrice);
        row["exchordid"] = ExchangeOrderId(order);
        row["remarks"] = PayloadText(order, "remarks", "");
        row["ret"] = PayloadText(order, "ret", "DAY");
        row["cstFrm"] = "C";
        row["fltm"] = FillTime(when);
        row["flid"] = fillId;
        row["flqty"] = quantity.ToString(CultureInfo.InvariantCulture);
        row["flprc"] = PriceText(price);
        row["ordersource"] = "API";
        row["norentm"] = RequestTime(when);
        row["exch_tm"] = FillTime(when);
        row["prc"] = PriceText(order.Price);
        foreach (string key in (string[])["token", "pp", "ti", "ls", "mult"])
        {
            row[key] = shared[key];
        }

        return row;
    }

    /// <summary>The stream <c>om</c> message for a change of the order.</summary>
    /// <param name="order">The order after the change.</param>
    /// <param name="clientId">The account.</param>
    /// <param name="when">The change time.</param>
    /// <param name="report">The report type (<c>NewAck</c>, <c>New</c>, <c>Fill</c>, ...).</param>
    /// <param name="fill">The fill (id, quantity, price), or <see langword="null"/>.</param>
    public static OrderedDictionary<string, object?> OrderUpdate(
        OrderState order, string clientId, DateTimeOffset when, string report, (string Id, long Quantity, decimal Price)? fill)
    {
        string status = order.Status;
        OrderedDictionary<string, object?> m = Wire();
        m["t"] = "om";
        m["norenordno"] = order.Id;
        m["uid"] = clientId;
        m["actid"] = clientId;
        m["exch"] = order.Exchange;
        m["tsym"] = order.Symbol;
        m["qty"] = order.Quantity.ToString(CultureInfo.InvariantCulture);
        m["prc"] = PriceText(order.Price);
        m["pcode"] = order.Product;
        m["status"] = status;
        m["reporttype"] = report;
        m["trantype"] = order.Side;
        m["prctyp"] = order.OrderType;
        m["ret"] = PayloadText(order, "ret", "DAY");
        m["fillshares"] = order.FilledQuantity.ToString(CultureInfo.InvariantCulture);
        m["avgprc"] = AverageText(order.AveragePrice, "");
        m["fltm"] = fill is null ? "" : FillTime(when);
        m["flid"] = fill?.Id ?? "";
        m["flqty"] = fill is { } f ? f.Quantity.ToString(CultureInfo.InvariantCulture) : "";
        m["flprc"] = fill is { } p ? PriceText(p.Price) : "";
        m["rejreason"] = order.RejectReason ?? "";
        m["exchordid"] = status is "PENDING" or "REJECTED" ? "" : ExchangeOrderId(order);
        m["cancelqty"] = status == "CANCELED"
            ? (order.Quantity - order.FilledQuantity).ToString(CultureInfo.InvariantCulture)
            : "0";
        m["remarks"] = PayloadText(order, "remarks", "");
        m["dscqty"] = PayloadText(order, "dscqty", "0");
        m["trgprc"] = PriceText(order.TriggerPrice);
        m["exch_tm"] = FillTime(when);
        m["amo"] = "No";
        m["tm"] = Epoch(when);
        m["ntm"] = (new BigInteger(when.ToUnixTimeMilliseconds()) * 1_000_000).ToString(CultureInfo.InvariantCulture);
        return m;
    }

    // ------------------------------------------------------------------ positions

    /// <summary>A flat <c>PositionBook</c> record (all quantities and amounts zero).</summary>
    public static OrderedDictionary<string, object?> PositionRow(
        string clientId, string exchange, string token, string symbol, string product, IReadOnlyDictionary<string, object?>? instrument)
    {
        OrderedDictionary<string, object?> shared = Base(instrument);
        OrderedDictionary<string, object?> row = Wire();
        row["stat"] = "Ok";
        row["exch"] = exchange;
        row["tsym"] = symbol;
        row["token"] = token.Length == 0 ? shared["token"] : token;
        row["uid"] = clientId;
        row["actid"] = clientId;
        row["prd"] = product;
        row["s_prdt_ali"] = Alias(product);
        foreach (string key in PositionQuantities)
        {
            row[key] = "0";
        }

        foreach (string key in PositionAmounts)
        {
            row[key] = "0.00";
        }

        foreach (string key in (string[])["mult", "pp", "prcftr", "ti", "ls", "instname", "dname", "cname"])
        {
            row[key] = shared[key];
        }

        return row;
    }

    /// <summary>The stream <c>pm</c> message for a position record.</summary>
    public static OrderedDictionary<string, object?> PositionUpdate(IReadOnlyDictionary<string, object?> row)
    {
        OrderedDictionary<string, object?> m = Wire();
        m["t"] = "pm";
        foreach (string key in PositionUpdateKeys)
        {
            m[key] = row.GetValueOrDefault(key);
        }

        m["buyavgprc"] = row.GetValueOrDefault("totbuyavgprc");
        m["sellavgprc"] = row.GetValueOrDefault("totsellavgprc");
        OrderedDictionary<string, object?> child = Wire();
        child["exch"] = row.GetValueOrDefault("exch");
        child["tsym"] = row.GetValueOrDefault("tsym");
        child["netqty"] = row.GetValueOrDefault("netqty");
        m["child_orders"] = new List<object?> { child };
        return m;
    }

    // ------------------------------------------------------------------ GTT and OCO

    /// <summary>A GTT or OCO write acknowledgement: <c>request_time</c>, the word, <c>al_id</c>.</summary>
    public static OrderedDictionary<string, object?> GttAck(string word, string alertId, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> reply = Wire();
        reply["request_time"] = RequestTime(when);
        reply["stat"] = word;
        reply["al_id"] = alertId;
        return reply;
    }

    private static decimal DecimalOf(object? value) => ToDecimal(value) ?? 0m;

    private static long Whole(object? value) => (long)decimal.Truncate(DecimalOf(value));

    /// <summary>A whole number as a JSON number (the documented <c>qty</c> of the alert rows).</summary>
    private static JsonNumber Number(long value) => new(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>One <c>GetPendingGTTOrder</c> GTT record (documented keys; <c>qty</c> a number).</summary>
    public static OrderedDictionary<string, object?> GttRow(
        IReadOnlyDictionary<string, object?> gtt, string clientId, IReadOnlyDictionary<string, object?>? instrument)
    {
        OrderedDictionary<string, object?> shared = Base(instrument);
        string product = Text(gtt.GetValueOrDefault("prd"));
        OrderedDictionary<string, object?> row = Wire();
        row["stat"] = "Ok";
        row["ai_t"] = gtt.GetValueOrDefault("ai_t");
        row["al_id"] = gtt.GetValueOrDefault("al_id");
        row["tsym"] = gtt.GetValueOrDefault("tsym");
        row["exch"] = gtt.GetValueOrDefault("exch");
        row["token"] = shared["token"];
        row["remarks"] = gtt.GetValueOrDefault("remarks");
        row["validity"] = gtt.GetValueOrDefault("validity");
        row["pp"] = shared["pp"];
        row["ls"] = shared["ls"];
        row["actid"] = clientId;
        row["trantype"] = gtt.GetValueOrDefault("trantype");
        row["prctyp"] = gtt.GetValueOrDefault("prctyp");
        row["qty"] = Number(Whole(gtt.GetValueOrDefault("qty")));
        row["prc"] = PriceText(DecimalOf(gtt.GetValueOrDefault("prc")));
        row["prd"] = product;
        row["s_prdt_ali"] = Alias(product);
        row["ret"] = gtt.GetValueOrDefault("ret");
        row["ordersource"] = "API";
        row["d"] = PriceText(DecimalOf(gtt.GetValueOrDefault("d")));
        object? trigger = gtt.GetValueOrDefault("trgprc");
        if (!string.IsNullOrWhiteSpace(Text(trigger)))
        {
            row["trgprc"] = PriceText(DecimalOf(trigger));
        }

        return row;
    }

    /// <summary>One <c>GetTrgOi</c> record: the pending record plus the trigger time and flags.</summary>
    public static OrderedDictionary<string, object?> TriggeredGttRow(
        IReadOnlyDictionary<string, object?> gtt, string clientId, IReadOnlyDictionary<string, object?>? instrument)
    {
        OrderedDictionary<string, object?> row = GttRow(gtt, clientId, instrument);
        row["norentm"] = RequestTime(Stamp(gtt.GetValueOrDefault("norentm")));
        row["sms_flag"] = "0";
        row["email_flag"] = "0";
        row["push_flag"] = "0";
        return row;
    }

    /// <summary>The <c>GetEnabledGTTs</c> reply (the documented example: <c>ATP</c>, <c>LTP</c>; compact time).</summary>
    public static OrderedDictionary<string, object?> EnabledGtts(DateTimeOffset when)
    {
        var types = new List<OrderedDictionary<string, object?>>();
        foreach (string family in (string[])["ATP", "LTP"])
        {
            OrderedDictionary<string, object?> type = Wire();
            type["ai_t"] = family;
            types.Add(type);
        }

        OrderedDictionary<string, object?> reply = Wire();
        reply["stat"] = "Ok";
        reply["request_time"] = when.ToOffset(Ist).ToString("ddMMyyyyHHmmss", CultureInfo.InvariantCulture);
        reply["ai_ts"] = types;
        return reply;
    }

    private static IReadOnlyDictionary<string, object?> Record(object? value) =>
        value as IReadOnlyDictionary<string, object?> ?? new Dictionary<string, object?>();

    private static OrderedDictionary<string, object?> OcoLegRow(
        IReadOnlyDictionary<string, object?> leg, string clientId, bool aliasProduct)
    {
        OrderedDictionary<string, object?> row = Wire();
        row["actid"] = clientId;
        row["trantype"] = leg.GetValueOrDefault("trantype");
        row["prctyp"] = leg.GetValueOrDefault("prctyp");
        row["qty"] = Number(Whole(leg.GetValueOrDefault("qty")));
        row["prc"] = PriceText(DecimalOf(leg.GetValueOrDefault("prc")));
        row["C"] = "0";
        row["prd"] = leg.GetValueOrDefault("prd");
        row["ordersource"] = "API";
        if (!string.IsNullOrWhiteSpace(Text(leg.GetValueOrDefault("trgprc"))))
        {
            row["trgprc"] = PriceText(DecimalOf(leg.GetValueOrDefault("trgprc")));
        }

        if (aliasProduct)
        {
            row["s_prdt_ali"] = Alias(Text(leg.GetValueOrDefault("prd")));
        }

        return row;
    }

    /// <summary>
    /// One OCO record of <c>GetPendingGTTOrder</c> (the observed shape): leg 1's order fields copied to the top level,
    /// <c>d</c> the <c>x</c> trigger, <c>remarks</c> empty, <c>norentm</c> and <c>upd_tm</c> the placing time, legs
    /// without <c>tsym</c> / <c>exch</c> / <c>ret</c> (<c>trgprc</c> only when the leg was sent with one), <c>qty</c> a
    /// number, only leg 1 with <c>s_prdt_ali</c>, trigger values with two decimals.
    /// </summary>
    public static OrderedDictionary<string, object?> OcoRow(
        IReadOnlyDictionary<string, object?> oco, string clientId, IReadOnlyDictionary<string, object?>? instrument)
    {
        OrderedDictionary<string, object?> shared = Base(instrument);
        IReadOnlyDictionary<string, object?> first = Record(oco.GetValueOrDefault("place_order_params"));
        IReadOnlyDictionary<string, object?> second = Record(oco.GetValueOrDefault("place_order_params_leg2"));
        var triggers = new List<OrderedDictionary<string, object?>>();
        string x = "0.00";
        if (oco.GetValueOrDefault("oivariable") is IEnumerable<object?> slots)
        {
            foreach (object? item in slots)
            {
                IReadOnlyDictionary<string, object?> slot = Record(item);
                OrderedDictionary<string, object?> trigger = Wire();
                trigger["var_name"] = slot.GetValueOrDefault("var_name");
                string value = PriceText(DecimalOf(slot.GetValueOrDefault("d")));
                trigger["d"] = value;
                if (slot.GetValueOrDefault("var_name") is "x")
                {
                    x = value;
                }

                triggers.Add(trigger);
            }
        }

        string placed = RequestTime(Stamp(oco.GetValueOrDefault("norentm")));
        OrderedDictionary<string, object?> row = Wire();
        row["stat"] = "Ok";
        row["ai_t"] = oco.GetValueOrDefault("ai_t");
        row["al_id"] = oco.GetValueOrDefault("al_id");
        row["tsym"] = oco.GetValueOrDefault("tsym");
        row["exch"] = oco.GetValueOrDefault("exch");
        row["token"] = shared["token"];
        row["remarks"] = "";
        row["validity"] = oco.GetValueOrDefault("validity");
        row["pp"] = shared["pp"];
        row["ls"] = shared["ls"];
        row["ti"] = shared["ti"];
        row["norentm"] = placed;
        row["upd_tm"] = placed;
        row["d"] = x;
        row["trantype"] = first.GetValueOrDefault("trantype");
        row["prctyp"] = first.GetValueOrDefault("prctyp");
        row["qty"] = Number(Whole(first.GetValueOrDefault("qty")));
        row["prc"] = PriceText(DecimalOf(first.GetValueOrDefault("prc")));
        row["prd"] = first.GetValueOrDefault("prd");
        row["ordersource"] = "API";
        row["C"] = "0";
        row["place_order_params"] = OcoLegRow(first, clientId, aliasProduct: true);
        row["place_order_params_leg2"] = OcoLegRow(second, clientId, aliasProduct: false);
        row["oivariable"] = triggers;
        return row;
    }

    /// <summary>A cancelled OCO as <c>GetTrgOi</c> lists it: the pending row with <c>stat</c> <c>CANCELLED</c>.</summary>
    public static OrderedDictionary<string, object?> CancelledOcoRow(
        IReadOnlyDictionary<string, object?> oco, string clientId, IReadOnlyDictionary<string, object?>? instrument)
    {
        OrderedDictionary<string, object?> row = OcoRow(oco, clientId, instrument);
        row["stat"] = "CANCELLED";
        return row;
    }

    // ------------------------------------------------------------------ stream

    /// <summary>The stream connect acknowledgement: <c>s="OK"</c> (as observed live) or <c>Not_Ok</c>.</summary>
    public static OrderedDictionary<string, object?> ConnectAck(string uid, bool ok)
    {
        OrderedDictionary<string, object?> message = Wire();
        message["t"] = "ak";
        message["uid"] = uid;
        message["s"] = ok ? "OK" : "Not_Ok";
        return message;
    }

    /// <summary>The stream heartbeat acknowledgement.</summary>
    public static OrderedDictionary<string, object?> HeartbeatAck(DateTimeOffset when)
    {
        OrderedDictionary<string, object?> message = Wire();
        message["t"] = "hk";
        message["ft"] = Epoch(when);
        return message;
    }

    /// <summary>
    /// A subscription acknowledgement (<c>tk</c> or <c>dk</c>) with the current quote: the instrument, zero defaults, then
    /// the quote fields the test set or ticked.
    /// </summary>
    public static OrderedDictionary<string, object?> Snapshot(
        string kind,
        string exchange,
        string token,
        IReadOnlyDictionary<string, object?>? instrument,
        IReadOnlyDictionary<string, object?> fields,
        DateTimeOffset when)
    {
        OrderedDictionary<string, object?> shared = Base(instrument);
        OrderedDictionary<string, object?> message = Wire();
        message["t"] = kind;
        message["e"] = exchange;
        message["tk"] = token;
        message["ts"] = Str(instrument, "tsym", "");
        message["pp"] = shared["pp"];
        message["ti"] = shared["ti"];
        message["ls"] = shared["ls"];
        message["pc"] = "0.00";
        message["poi"] = "0";
        message["toi"] = "0";
        message["ft"] = Epoch(when);
        foreach (string key in (string[])["lp", "o", "h", "l", "c", "ap", "bp1", "sp1"])
        {
            message[key] = "0.00";
        }

        foreach (string key in (string[])["v", "oi", "bq1", "sq1"])
        {
            message[key] = "0";
        }

        if (kind == "dk")
        {
            foreach (string key in Depth)
            {
                message.TryAdd(key, "0.00");
            }

            foreach (string key in DepthQuantities)
            {
                message.TryAdd(key, "0");
            }

            foreach (string key in (string[])["cp", "lc", "uc", "ue", "le", "52h", "52l"])
            {
                message[key] = "0.00";
            }

            message["ltt"] = "";
            message["ltq"] = "0";
            message["tbq"] = "0";
            message["tsq"] = "0";
        }

        foreach (KeyValuePair<string, object?> entry in fields)
        {
            if (entry.Key is not ("tsym" or "token"))
            {
                message[entry.Key] = entry.Value;
            }
        }

        message["t"] = kind;
        return message;
    }

    /// <summary>A stream feed (<c>tf</c> or <c>df</c>): only the changed quote fields besides <c>t</c>, <c>e</c>, <c>tk</c> and <c>ft</c>.</summary>
    public static OrderedDictionary<string, object?> Feed(
        string kind, string exchange, string token, IReadOnlyDictionary<string, object?> fields, DateTimeOffset when)
    {
        OrderedDictionary<string, object?> message = Wire();
        message["t"] = kind;
        message["e"] = exchange;
        message["tk"] = token;
        PutAll(message, fields); // quote wire keys only: never t, e or tk
        message["ft"] = Epoch(when);
        return message;
    }

    /// <summary>A <c>GetPendingGTTOrder</c> record: the OCO shape for an OCO, else the GTT one.</summary>
    public static OrderedDictionary<string, object?> PendingGttRow(
        IReadOnlyDictionary<string, object?> alert, string clientId, IReadOnlyDictionary<string, object?>? instrument) =>
        BrokerState.IsOco(alert) ? OcoRow(alert, clientId, instrument) : GttRow(alert, clientId, instrument);
}

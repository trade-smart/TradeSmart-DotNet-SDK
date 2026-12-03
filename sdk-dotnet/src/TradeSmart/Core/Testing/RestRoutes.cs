using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Testing;

namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>
/// The offline broker's REST routes (contract §16): <c>POST /NorenWClientAPIv2/{Endpoint}</c> answered from a
/// <see cref="BrokerState"/>, and <c>GET /{EXCH}_symbols.txt.zip</c> with a script master built from the added
/// instruments. Drills armed for an endpoint fire here.
/// </summary>
internal sealed class RestRoutes
{
    /// <summary>The REST path prefix.</summary>
    public const string BasePath = "/NorenWClientAPIv2/";

    /// <summary>The documented empty-book refusal.</summary>
    public const string NoData = "Error Occurred : 5 \"no data\"";

    /// <summary>The documented text (with its two spaces).</summary>
    public const string SessionExpired = "Session Expired :  Invalid Session Key";

    private const string ZipSuffix = "_symbols.txt.zip";
    private const long DaySeconds = 86_400;
    private const long IstSeconds = 19_800;

    /// <summary>The exchanges whose script masters are served, in the documented order.</summary>
    private static readonly string[] Exchanges = ["NSE", "BSE", "NFO", "BFO", "CDS", "BCD", "MCX"];

    /// <summary>Script-master columns and the instrument key each comes from (BFO names the strike <c>Strike</c>).</summary>
    private static readonly (string Column, string Key)[] Columns =
    [
        ("Exchange", "exch"), ("Token", "token"), ("LotSize", "ls"), ("Symbol", "symname"), ("TradingSymbol", "tsym"),
        ("Expiry", "exd"), ("Instrument", "instname"), ("OptionType", "optt"), ("StrikePrice", "strprc"), ("TickSize", "ti"),
    ];

    private readonly BrokerState _state;
    private readonly Dictionary<string, Func<IReadOnlyDictionary<string, object?>, DateTimeOffset, HttpReply>> _routes;

    /// <summary>Routes answering from <paramref name="state"/>.</summary>
    public RestRoutes(BrokerState state)
    {
        _state = state;
        _routes = new(StringComparer.Ordinal)
        {
            ["GenAcsTok"] = (_, now) => GenAcsTok(now),
            ["UserDetails"] = (_, now) => Json(Replies.UserDetails(state.ClientId, state.User, now)),
            ["Limits"] = (_, now) => Json(Replies.Limits(state.Funds, now)),
            ["Holdings"] = (_, _) => Json(state.Holdings.Select(Replies.HoldingRow).ToList()), // empty: [] (observed live)
            ["PositionBook"] = (_, now) => Rows(Copies(state.Positions), now),
            ["OrderBook"] = (_, now) => OrderBook(now),
            ["SingleOrdHist"] = OrderHistory,
            ["TradeBook"] = (_, now) => Rows(Copies(state.Trades), now),
            ["PlaceOrder"] = (p, now) => Invalid(() => Json(Replies.PlaceAck(state.Place(p).Id, now)), now),
            ["ModifyOrder"] = (p, now) => Outcome(() => state.Modify(p), Replies.OrderAck, now),
            ["CancelOrder"] = (p, now) => Outcome(() => state.CancelRequest(Text(p, "norenordno")), Replies.OrderAck, now),
            ["ExitSNOOrder"] = (p, now) => Outcome(() => state.ExitRequest(Text(p, "norenordno")), (_, t) => Replies.ExitAck(t), now),
            ["PlaceGTTOrder"] = (p, now) => Invalid(() => Json(Replies.GttAck("Oi created", state.PlaceGtt(p), now)), now),
            ["ModifyGTTOrder"] = (p, now) => Outcome(() => state.ModifyGtt(p), (id, t) => Replies.GttAck("Oi replaced", id, t), now),
            // The cancel word the test environment answers (contract §16 "GTT").
            ["CancelGTTOrder"] = (p, now) =>
                Outcome(() => state.CancelGtt(Text(p, "al_id")), (id, t) => Replies.GttAck("OI deleted", id, t), now),
            // OCO (§16): `Invalid Oi` with an `al_id` and no `emsg` for an unknown or cancelled alert.
            ["PlaceOCOOrder"] = (p, now) => Invalid(() => Json(Replies.GttAck("OI created", state.PlaceOco(p), now)), now),
            ["ModifyOCOOrder"] = (p, now) => Invalid(
                () => Json(Replies.GttAck(state.ModifyOco(p) ? "OI replaced" : "Invalid Oi", Text(p, "al_id"), now)), now),
            ["CancelOCOOrder"] = (p, now) =>
                Json(Replies.GttAck(state.CancelOco(Text(p, "al_id")) ? "OI deleted" : "Invalid Oi", Text(p, "al_id"), now)),
            ["GetPendingGTTOrder"] = (_, now) => PendingGtts(now),
            ["GetTrgOi"] = (_, now) => TriggeredGtts(now),
            ["GetEnabledGTTs"] = (_, now) => Json(Replies.EnabledGtts(now)),
            ["GetQuotes"] = Quote,
            ["SearchScrip"] = Search,
            ["GetSecurityInfo"] = SecurityInfo,
            ["GetOptionChain"] = OptionChain,
            ["TPSeries"] = TpSeries,
            ["EODChartData"] = Eod,
        };
    }

    // ------------------------------------------------------------------ entry

    /// <summary>Answers one request; the state's queued stream messages are delivered before this returns.</summary>
    public HttpReply Handle(HttpRequest request)
    {
        string path = request.Path;
        if (request.Method == "POST" && path.StartsWith(BasePath, StringComparison.Ordinal))
        {
            try
            {
                return Rest(path[BasePath.Length..], request.Body);
            }
            finally
            {
                _state.Drain();
            }
        }

        if (request.Method == "GET" && path.EndsWith(ZipSuffix, StringComparison.Ordinal) && path.Length > ZipSuffix.Length)
        {
            return ScriptMaster(path[1..^ZipSuffix.Length]);
        }

        return HttpReply.Text(404, "Not Found");
    }

    private HttpReply Rest(string endpoint, byte[] body)
    {
        DateTimeOffset now = BrokerState.Now();
        if (Decode(body) is not { } payload)
        {
            // The SDK never sends this; an armed drill stays armed.
            _state.Record(endpoint, new Dictionary<string, object?>());
            return NotOk("Invalid Input : jData is not a JSON object", now);
        }

        Drill? drill = _state.TakeDrill(endpoint);
        if (drill?.Kind == DrillKind.ConnectError)
        {
            return HttpReply.CutConnection; // nothing recorded, nothing applied
        }

        _state.Record(endpoint, payload);
        if (drill is null)
        {
            return Dispatch(endpoint, payload, now);
        }

        if (drill.Kind == DrillKind.TimeoutAfterSend)
        {
            Dispatch(endpoint, payload, now); // the call takes effect; the reply is lost
            return HttpReply.CutConnection;
        }

        return DrillReply(drill, now);
    }

    private HttpReply Dispatch(string endpoint, IReadOnlyDictionary<string, object?> payload, DateTimeOffset now)
    {
        lock (_state.Gate)
        {
            if (_state.FixedReplies.TryGetValue(endpoint, out object? fixedReply))
            {
                return Json(fixedReply);
            }

            return _routes.TryGetValue(endpoint, out Func<IReadOnlyDictionary<string, object?>, DateTimeOffset, HttpReply>? route)
                ? route(payload, now)
                : NotOk("OfflineBroker does not model " + endpoint + "; set a reply with broker.SetReply(...)", now);
        }
    }

    // ------------------------------------------------------------------ replies

    private static HttpReply Json(object? body, int status = 200) => HttpReply.Of(status, "application/json", Replies.JsonBytes(body));

    private static HttpReply NotOk(string message, DateTimeOffset now, int status = 200) => Json(Replies.NotOk(message, now), status);

    /// <summary>An HTML error page, as a gateway or proxy sends it (not JSON).</summary>
    private static HttpReply GatewayPage(int status, string heading) =>
        HttpReply.Of(status, "text/html", Encoding.UTF8.GetBytes("<html><body><h1>" + heading + "</h1></body></html>"));

    private static HttpReply DrillReply(Drill drill, DateTimeOffset now)
    {
        switch (drill.Kind)
        {
            case DrillKind.Reject:
                return NotOk(drill.Message.Length == 0 ? "Rejected by OfflineBroker" : drill.Message, now);
            case DrillKind.RateLimit:
                byte[] body = Replies.JsonBytes(Replies.NotOk("Too many requests", now));
                if (drill.RetryAfter is not { } wait)
                {
                    return HttpReply.Of(429, "application/json", body);
                }

                long seconds = (long)Math.Ceiling(wait.TotalSeconds);
                return HttpReply.Of(429, "application/json", body,
                    new KeyValuePair<string, string>("Retry-After", seconds.ToString(CultureInfo.InvariantCulture)));
            case DrillKind.ServerError:
                return drill.Json
                    ? NotOk("Internal Server Error", now, drill.Status)
                    : GatewayPage(drill.Status, drill.Status.ToString(CultureInfo.InvariantCulture) + " Server Error");
            case DrillKind.BadBody:
                return GatewayPage(200, "502 Bad Gateway");
            default: // SessionExpired (ConnectError and TimeoutAfterSend never get here)
                return NotOk(SessionExpired, now, 401);
        }
    }

    /// <summary>A book reply: the rows, or the documented "no data" <c>Not_Ok</c> when empty.</summary>
    private static HttpReply Rows(List<object> rows, DateTimeOffset now) =>
        rows.Count == 0 ? NotOk(NoData, now) : Json(rows);

    private static List<object> Copies(IEnumerable<IReadOnlyDictionary<string, object?>> rows) =>
        [.. rows.Select(row => (object)new OrderedDictionary<string, object?>(row, StringComparer.Ordinal))];

    private static string Text(IReadOnlyDictionary<string, object?> payload, string key) =>
        Replies.Text(payload.GetValueOrDefault(key));

    /// <summary>A bad request value as the documented <c>Invalid Input</c> refusal.</summary>
    private static HttpReply Invalid(Func<HttpReply> call, DateTimeOffset now)
    {
        try
        {
            return call();
        }
        catch (ArgumentException e)
        {
            return NotOk("Invalid Input : " + e.Message.Split(" (Parameter '")[0], now);
        }
    }

    private static HttpReply Outcome(
        Func<Outcome> call, Func<string, DateTimeOffset, OrderedDictionary<string, object?>> ack, DateTimeOffset now) =>
        Invalid(
            () =>
            {
                Outcome result = call();
                return result.Accepted ? Json(ack(result.Text, now)) : NotOk(result.Text, now);
            },
            now);

    // ------------------------------------------------------------------ login and account

    private HttpReply GenAcsTok(DateTimeOffset now)
    {
        string uid = _state.ClientId;
        string token = "offline-token-" + RandomHex();
        OrderedDictionary<string, object?> reply = Replies.Wire();
        reply["USERID"] = uid;
        reply["access_token"] = token;
        reply["expires_in"] = Expiry.Next(now).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        reply["refresh_token"] = "offline-refresh-" + RandomHex();
        reply["scope"] = "0";
        reply["actid"] = uid;
        reply["uname"] = Replies.Text(_state.User.GetValueOrDefault("uname"), "Offline User");
        reply["prarr"] = new List<object?>();
        reply["exch_prd"] = new List<object?>();
        reply["stat"] = "Ok";
        reply["susertoken"] = token;
        reply["uid"] = uid;
        reply["brnchid"] = "HO";
        reply["totp_set"] = "1";
        reply["orarr"] = new List<object?>();
        reply["exarr"] = Exchanges;
        reply["values"] = new List<object?>();
        reply["mws"] = Replies.Wire();
        reply["brkname"] = "OFFLINE";
        reply["lastaccesstime"] = Replies.Epoch(now);
        reply["lastpwdtime"] = "0";
        return Json(reply);
    }

    /// <summary>32 random hex digits, for a synthetic token.</summary>
    public static string RandomHex() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    // ------------------------------------------------------------------ orders

    private HttpReply OrderBook(DateTimeOffset now)
    {
        var rows = new List<object>();
        for (int i = _state.OrderList.Count - 1; i >= 0; i--) // newest first
        {
            rows.Add(Replies.OrderBookRow(_state.OrderList[i].History[0]));
        }

        return Rows(rows, now);
    }

    private HttpReply OrderHistory(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now)
    {
        string id = Text(payload, "norenordno");
        return Rows(Copies(_state.OrderList.Where(order => order.Id == id).SelectMany(order => order.History)), now);
    }

    // ------------------------------------------------------------------ GTT and OCO

    private OrderedDictionary<string, object?>? InstrumentOf(IReadOnlyDictionary<string, object?> alert) =>
        _state.FindInstrument(Text(alert, "exch"), Text(alert, "tsym"));

    private HttpReply PendingGtts(DateTimeOffset now) =>
        Rows([.. _state.Gtts.Select(g => (object)Replies.PendingGttRow(g, _state.ClientId, InstrumentOf(g)))], now);

    private HttpReply TriggeredGtts(DateTimeOffset now) =>
        Rows(
            [
                .. _state.TriggeredGtts.Select(g => (object)(BrokerState.IsOco(g)
                    ? Replies.CancelledOcoRow(g, _state.ClientId, InstrumentOf(g))
                    : Replies.TriggeredGttRow(g, _state.ClientId, InstrumentOf(g)))),
            ],
            now);

    // ------------------------------------------------------------------ market data

    private HttpReply Quote(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now) =>
        _state.Quote(Text(payload, "exch"), Text(payload, "token")) is { } reply ? Json(reply) : NotOk(NoData, now);

    private HttpReply Search(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now)
    {
        string needle = Text(payload, "stext");
        List<OrderedDictionary<string, object?>> rows = [.. _state.Instruments.Values.Where(
            row => Text(row, "tsym").Contains(needle, StringComparison.OrdinalIgnoreCase))];
        return rows.Count == 0
            ? NotOk("No Data :   ", now, 404) // documented: no match is HTTP 404
            : Json(Replies.SearchScrip(rows));
    }

    private HttpReply SecurityInfo(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now) =>
        _state.Instrument(Text(payload, "exch"), Text(payload, "token")) is { } row
            ? Json(Replies.SecurityInfo(row, now))
            : NotOk("Invalid Input :  Invalid Scrip token/exch", now, 400);

    /// <summary><c>cnt</c> strikes below the mid strike and <c>cnt</c> at or above it, CE and PE.</summary>
    private HttpReply OptionChain(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now)
    {
        string exchange = Text(payload, "exch");
        decimal? mid = Replies.ToDecimal(Text(payload, "strprc"));
        if (mid is null || !int.TryParse(Text(payload, "cnt").Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int count))
        {
            return NotOk("Invalid Input : strprc and cnt must be numbers", now);
        }

        count = Math.Max(count, 0);
        if (_state.FindInstrument(exchange, Text(payload, "tsym")) is not { } anchor)
        {
            return NotOk(NoData, now);
        }

        var options = new List<(decimal Strike, OrderedDictionary<string, object?> Row)>();
        foreach (OrderedDictionary<string, object?> row in _state.Instruments.Values)
        {
            if (exchange == Text(row, "exch") && Replies.ToDecimal(row.GetValueOrDefault("strprc")) is { } strike
                && Text(row, "optt") is "CE" or "PE"
                && Equals(row.GetValueOrDefault("symname"), anchor.GetValueOrDefault("symname"))
                && Equals(row.GetValueOrDefault("exd"), anchor.GetValueOrDefault("exd")))
            {
                options.Add((strike, row));
            }
        }

        decimal[] strikes = [.. options.Select(o => o.Strike).Distinct().Order()];
        var chosen = new HashSet<decimal>(strikes.Where(s => s < mid).TakeLast(count).Concat(strikes.Where(s => s >= mid).Take(count)));
        List<IReadOnlyDictionary<string, object?>> picked = [.. options
            .Where(o => chosen.Contains(o.Strike))
            .OrderBy(o => o.Strike)
            .ThenBy(o => Text(o.Row, "optt"), StringComparer.Ordinal)
            .Select(o => (IReadOnlyDictionary<string, object?>)o.Row)];
        return picked.Count == 0 ? NotOk(NoData, now) : Json(Replies.OptionChain(picked));
    }

    /// <summary>A range bound in epoch seconds (<see langword="null"/> when absent or blank).</summary>
    /// <exception cref="FormatException">It is not a whole number.</exception>
    private static long? Bound(object? value)
    {
        string raw = Replies.Text(value).Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        return long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long bound)
            ? bound
            : throw new FormatException("not a whole number");
    }

    /// <summary>A candle's <c>ssboe</c> in epoch seconds, or <see langword="null"/> when it has none (blank or 0).</summary>
    private static long? CandleEpoch(IReadOnlyDictionary<string, object?> row)
    {
        long at = (long)decimal.Truncate(Replies.ToDecimal(Text(row, "ssboe")) ?? 0m);
        return at == 0 ? null : at;
    }

    /// <summary>The day of a daily candle (its <c>ssboe</c> is 00:00 UTC of that day), or <see langword="null"/>.</summary>
    private static long? CandleDay(IReadOnlyDictionary<string, object?> row) =>
        CandleEpoch(row) is { } at ? (long)Math.Floor(at / (decimal)DaySeconds) : null;

    /// <summary>
    /// The rows whose moment is within <paramref name="first"/>..<paramref name="last"/> (both included;
    /// <see langword="null"/> is open), newest first; rows without a time are kept, after the others, in order.
    /// </summary>
    private static List<object> NewestFirst(
        IEnumerable<OrderedDictionary<string, object?>> rows, long? first, long? last,
        Func<IReadOnlyDictionary<string, object?>, long?> moment)
    {
        var timed = new List<(long At, int Index, OrderedDictionary<string, object?> Row)>();
        var untimed = new List<object>();
        int index = 0;
        foreach (OrderedDictionary<string, object?> row in rows)
        {
            long? at = moment(row);
            if (at is null)
            {
                untimed.Add(row);
            }
            else if ((first is null || at >= first) && (last is null || at <= last))
            {
                timed.Add((at.Value, index, row));
            }

            index++;
        }

        // Newest first; equal times keep their order.
        return [.. timed.OrderByDescending(t => t.At).ThenBy(t => t.Index).Select(t => (object)t.Row), .. untimed];
    }

    /// <summary>The candles from <c>st</c> to <c>et</c> (both included; all when absent), newest first.</summary>
    private HttpReply TpSeries(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now)
    {
        long? start;
        long? end;
        try
        {
            start = Bound(payload.GetValueOrDefault("st"));
            end = Bound(payload.GetValueOrDefault("et"));
        }
        catch (FormatException)
        {
            return NotOk("Invalid Input : st and et must be epoch seconds", now);
        }

        IEnumerable<OrderedDictionary<string, object?>> rows =
            _state.CandlesOf(Text(payload, "exch"), Text(payload, "token")).Select(Replies.CandleRow);
        return Rows(NewestFirst(rows, start, end, CandleEpoch), now);
    }

    /// <summary>The daily candles of the IST days <c>from</c> to <c>to</c> (both included).</summary>
    private HttpReply Eod(IReadOnlyDictionary<string, object?> payload, DateTimeOffset now)
    {
        long? start;
        long? end;
        try
        {
            start = Bound(payload.GetValueOrDefault("from"));
            end = Bound(payload.GetValueOrDefault("to"));
        }
        catch (FormatException)
        {
            return NotOk("Invalid Input : from and to must be epoch seconds", now);
        }

        string[] sym = Text(payload, "sym").Split(':', 2);
        if (sym.Length < 2 || _state.FindInstrument(sym[0], sym[1]) is not { } instrument)
        {
            return Json(new List<object?>()); // documented: no data is an empty list
        }

        IEnumerable<OrderedDictionary<string, object?>> records =
            _state.CandlesOf(sym[0], Text(instrument, "token")).Select(Replies.EodRecord);
        long? first = start is { } s ? (long)Math.Floor((s + IstSeconds) / (decimal)DaySeconds) : null;
        long? last = end is { } e ? (long)Math.Floor((e + IstSeconds) / (decimal)DaySeconds) : null;
        return Json(NewestFirst(records, first, last, CandleDay).Select(record => (object?)Replies.Json(record)).ToList());
    }

    // ------------------------------------------------------------------ script master

    private static string CsvCell(string value) =>
        value.AsSpan().IndexOfAny("\",\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    private HttpReply ScriptMaster(string code)
    {
        if (!Exchanges.Contains(code))
        {
            return HttpReply.Text(404, "Not Found");
        }

        var text = new StringBuilder();
        text.AppendJoin(',', Columns.Select(c => code == "BFO" && c.Column == "StrikePrice" ? "Strike" : c.Column)).Append('\n');
        lock (_state.Gate)
        {
            foreach (OrderedDictionary<string, object?> row in _state.Instruments.Values.Where(row => Text(row, "exch") == code))
            {
                text.AppendJoin(',', Columns.Select(c => CsvCell(Text(row, c.Key)))).Append('\n');
            }
        }

        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream entry = zip.CreateEntry(code + "_symbols.txt").Open();
            entry.Write(Encoding.UTF8.GetBytes(text.ToString()));
        }

        return HttpReply.Of(200, "application/zip", bytes.ToArray());
    }

    // ------------------------------------------------------------------ decoding

    /// <summary>The <c>jData</c> JSON object of a form body, or <see langword="null"/> when there is none.</summary>
    public static IReadOnlyDictionary<string, object?>? Decode(byte[] content)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        foreach (string part in text.Split('&'))
        {
            if (!part.StartsWith("jData=", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                return JsonReader.Parse(PercentDecode(part["jData=".Length..])) as IReadOnlyDictionary<string, object?>;
            }
            catch (Exception error) when (error is JsonParseException or FormatException or DecoderFallbackException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary><c>%XX</c> escapes decoded as UTF-8 bytes.</summary>
    /// <exception cref="FormatException">A bad escape.</exception>
    /// <exception cref="DecoderFallbackException">The bytes are not UTF-8.</exception>
    private static string PercentDecode(string text)
    {
        var output = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '%')
            {
                int end = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? i + 2 : i + 1;
                output.AddRange(Encoding.UTF8.GetBytes(text[i..end]));
                i = end - 1;
                continue;
            }

            if (i + 2 >= text.Length)
            {
                throw new FormatException("a truncated escape");
            }

            output.Add(byte.Parse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
            i += 2;
        }

        return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString([.. output]);
    }
}

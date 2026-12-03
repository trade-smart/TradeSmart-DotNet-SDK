using System.Globalization;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Testing;

namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>An order's values at one moment; a change makes a new one.</summary>
/// <param name="Id">The order id.</param>
/// <param name="Exchange">The exchange code.</param>
/// <param name="Symbol">The trading symbol.</param>
/// <param name="Side"><c>B</c> or <c>S</c>.</param>
/// <param name="Quantity">The order quantity.</param>
/// <param name="Price">The limit price, or <see langword="null"/>.</param>
/// <param name="TriggerPrice">The trigger price, or <see langword="null"/>.</param>
/// <param name="OrderType">The order type code.</param>
/// <param name="Product">The product code.</param>
/// <param name="Status">The status.</param>
/// <param name="FilledQuantity">The quantity filled.</param>
/// <param name="AveragePrice">The average fill price, or <see langword="null"/>.</param>
/// <param name="RejectReason">The reject reason, or <see langword="null"/>.</param>
/// <param name="Payload">The request as received, secrets masked.</param>
internal sealed record OrderState(
    string Id,
    string Exchange,
    string Symbol,
    string Side,
    long Quantity,
    decimal? Price,
    decimal? TriggerPrice,
    string OrderType,
    string Product,
    string Status,
    long FilledQuantity,
    decimal? AveragePrice,
    string? RejectReason,
    IReadOnlyDictionary<string, object?> Payload);

/// <summary>The outcome of a strategy call on the book.</summary>
/// <param name="Accepted">Whether it applied.</param>
/// <param name="Text">The order or alert id when accepted, else the refusal.</param>
internal readonly record struct Outcome(bool Accepted, string Text);

/// <summary>
/// Everything the offline broker knows (contract §16): what the test set, what the strategy sent, the order
/// lifecycle, the GTT and OCO lists and the armed drills; no I/O.
/// </summary>
/// <remarks>
/// Every method that reads or changes the state holds <see cref="Gate"/> (the REST routes run a whole call under it).
/// Every order or position change queues a wire stream message (<c>om</c>, <c>pm</c>); <see cref="Drain"/> delivers
/// them to the listeners in order, outside the gate, and the caller of a change runs it once the gate is released.
/// Every change is computed and checked first and applied last, so a failure changes nothing.
/// </remarks>
internal sealed class BrokerState
{
    /// <summary>How a new order is booked.</summary>
    public static readonly string[] PlaceModes = ["open", "pending", "reject"];

    /// <summary>Why a <c>PlaceGTTOrder</c> / <c>ModifyGTTOrder</c> with an OCO alert type is refused.</summary>
    public const string OcoOnGttPath = "ai_t must not be an OCO alert type; use PlaceOCOOrder";

    /// <summary>What <c>TriggerGtt</c> says for an OCO alert (contract §16 "OCO").</summary>
    public const string OcoNeverTriggered =
        "OCO alerts are never triggered by the offline broker: no fired OCO has been observed, so the fired row and"
        + " order shapes would be invented";

    /// <summary>The states in which an order can still change.</summary>
    private static readonly string[] OpenStates = ["PENDING", "OPEN", "TRIGGER_PENDING"];

    private static readonly string[] Fillable = ["OPEN", "TRIGGER_PENDING"];
    private static readonly string[] NoPrice = ["MKT", "SL-MKT"];

    /// <summary><c>ExitSNOOrder</c> applies to cover and bracket orders only (documented).</summary>
    private static readonly string[] Exitable = ["H", "B"];

    /// <summary>The documented required fields of <c>PlaceGTTOrder</c> / <c>ModifyGTTOrder</c>.</summary>
    private static readonly string[] GttFields =
        ["exch", "tsym", "ai_t", "d", "validity", "remarks", "trantype", "prctyp", "prd", "ret", "qty", "prc"];

    private static readonly string[] OcoFields = ["exch", "tsym", "ai_t", "validity"];
    private static readonly string[] OcoLegs = ["place_order_params", "place_order_params_leg2"];
    private static readonly string[] OcoLegFields = ["trantype", "prctyp", "prd", "ret", "qty", "prc"];
    private static readonly string[] OcoAlertTypes = ["LMT_BOS_O", "LMT_SOB_O"];
    private const string NoTriggers = "oivariable required: one trigger each for x and y";

    /// <summary>The order fields a triggered GTT places (its order row also gets <c>add_ord_id</c>).</summary>
    private static readonly string[] GttOrderFields =
        ["exch", "tsym", "trantype", "prctyp", "prd", "ret", "qty", "prc", "trgprc", "dscqty", "remarks"];

    private static readonly string[] CarriedKeys = ["cfbuyqty", "cfsellqty", "daybuyqty", "daysellqty"];

    private readonly List<OfflineOrder> _orders = [];
    private readonly List<OfflineRequest> _requests = [];
    private readonly Dictionary<string, Queue<Drill>> _drills = new(StringComparer.Ordinal);
    private readonly List<Action<IReadOnlyDictionary<string, object?>>> _listeners = [];
    private readonly Queue<IReadOnlyDictionary<string, object?>> _outbox = new();
    private readonly Lock _drainLock = new();
    private readonly Dictionary<string, decimal> _filledValue = new(StringComparer.Ordinal);
    private readonly string _day;
    private string _defaultPlace = "open";
    private string _defaultRejectMessage = "RMS:Rejected by OfflineBroker";
    private long _orderSeq;
    private long _fillSeq;
    private long _gttSeq;

    /// <summary>An empty broker state for the account <paramref name="clientId"/>.</summary>
    public BrokerState(string clientId)
    {
        ClientId = clientId;
        _day = Replies.IdDay(Now());
    }

    /// <summary>The lock every read and change holds.</summary>
    public Lock Gate { get; } = new();

    /// <summary>The account id.</summary>
    public string ClientId { get; }

    /// <summary>The trade-book rows (under <see cref="Gate"/>).</summary>
    public List<OrderedDictionary<string, object?>> Trades { get; } = [];

    /// <summary>The position rows (under <see cref="Gate"/>).</summary>
    public List<OrderedDictionary<string, object?>> Positions { get; private set; } = [];

    /// <summary>The instruments by <c>exchange|token</c>, in the order added (under <see cref="Gate"/>).</summary>
    public OrderedDictionary<string, OrderedDictionary<string, object?>> Instruments { get; } = new(StringComparer.Ordinal);

    /// <summary>The <c>Limits</c> fields the test set (under <see cref="Gate"/>).</summary>
    public OrderedDictionary<string, object?> Funds { get; } = Replies.Wire();

    /// <summary>The <c>Holdings</c> records the test set (under <see cref="Gate"/>).</summary>
    public List<OrderedDictionary<string, object?>> Holdings { get; private set; } = [];

    /// <summary>The <c>UserDetails</c> fields the test set (under <see cref="Gate"/>).</summary>
    public OrderedDictionary<string, object?> User { get; } = Replies.Wire();

    /// <summary>The fixed replies by endpoint (under <see cref="Gate"/>).</summary>
    public Dictionary<string, object?> FixedReplies { get; } = new(StringComparer.Ordinal);

    /// <summary>Pending GTTs and OCOs (wire payloads plus <c>al_id</c>), in placement order (under <see cref="Gate"/>).</summary>
    public List<OrderedDictionary<string, object?>> Gtts { get; } = [];

    /// <summary>
    /// The alerts that left the pending list, in that order (<c>GetTrgOi</c>, one list as the reference broker keeps it):
    /// fired GTTs with the time they fired (<c>norentm</c>, a <see cref="DateTimeOffset"/>) and cancelled OCOs (an OCO
    /// never fires, so an OCO here is a cancelled one, listed with the row <c>stat</c> <c>CANCELLED</c>).
    /// </summary>
    public List<OrderedDictionary<string, object?>> TriggeredGtts { get; } = [];

    /// <summary>The orders, oldest first (under <see cref="Gate"/>).</summary>
    public List<OfflineOrder> OrderList => _orders;

    /// <summary>Now.</summary>
    public static DateTimeOffset Now() => DateTimeOffset.UtcNow;

    /// <summary>How a new order is booked: <c>open</c>, <c>pending</c> or <c>reject</c>.</summary>
    /// <exception cref="ArgumentException">Another mode.</exception>
    public string DefaultPlace
    {
        get
        {
            lock (Gate)
            {
                return _defaultPlace;
            }
        }

        set
        {
            if (!PlaceModes.Contains(value))
            {
                throw new ArgumentException(
                    "DefaultPlace must be 'open', 'pending' or 'reject', not '" + value + "'", nameof(value));
            }

            lock (Gate)
            {
                _defaultPlace = value;
            }
        }
    }

    /// <summary>The reason given to orders rejected by the <c>reject</c> mode.</summary>
    public string DefaultRejectMessage
    {
        get
        {
            lock (Gate)
            {
                return _defaultRejectMessage;
            }
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (Gate)
            {
                _defaultRejectMessage = value;
            }
        }
    }

    // ------------------------------------------------------------------ values

    /// <summary><paramref name="value"/> as a decimal (<see langword="null"/> when absent or blank text).</summary>
    /// <exception cref="ArgumentException">It is not a number; the message names the field only.</exception>
    public static decimal? NumberOf(object? value, string name)
    {
        if (value is null || (value is string text && string.IsNullOrWhiteSpace(text)))
        {
            return null;
        }

        return Replies.ToDecimal(value) ?? throw new ArgumentException(name + " must be a number", name);
    }

    /// <summary><paramref name="value"/> as a whole number; whole-number text such as <c>10.0</c> is accepted.</summary>
    /// <exception cref="ArgumentException">It is not a whole number.</exception>
    public static long Whole(object? value, string name)
    {
        decimal? number = NumberOf(value, name);
        if (number is null)
        {
            return 0;
        }

        if (number != decimal.Truncate(number.Value) || number < long.MinValue || number > long.MaxValue)
        {
            throw new ArgumentException(name + " must be a whole number", name);
        }

        return (long)number.Value;
    }

    private static decimal? OrderPrice(string orderType, object? value) =>
        NoPrice.Contains(orderType) ? null : NumberOf(value, "prc");

    private static string WorkingStatus(string orderType) =>
        orderType.StartsWith("SL", StringComparison.Ordinal) ? "TRIGGER_PENDING" : "OPEN";

    private static bool Blank(object? value) => string.IsNullOrWhiteSpace(Replies.Text(value));

    private static IReadOnlyDictionary<string, object?> Mask(IReadOnlyDictionary<string, object?> payload) =>
        Redactor.RedactMap(payload);

    /// <summary>Whether a stored alert is an OCO (by its alert type).</summary>
    public static bool IsOco(IReadOnlyDictionary<string, object?> alert) =>
        OcoAlertTypes.Contains(Replies.Text(alert.GetValueOrDefault("ai_t")));

    /// <summary><paramref name="fields"/> with friendly names mapped to wire keys and values as wire text.</summary>
    /// <exception cref="ArgumentException">
    /// An unknown name, or a value that must be a number and is not, so a typo in a test fails at once instead of being
    /// served and ignored.
    /// </exception>
    public static OrderedDictionary<string, object?> Checked(
        IReadOnlyDictionary<string, object?> fields,
        OrderedDictionary<string, string> friendly,
        IReadOnlyDictionary<string, bool> known,
        string what)
    {
        OrderedDictionary<string, object?> wire = Replies.Wire();
        foreach (KeyValuePair<string, object?> entry in fields)
        {
            string key = friendly.GetValueOrDefault(entry.Key, entry.Key);
            if (!known.TryGetValue(key, out bool numeric))
            {
                throw new ArgumentException(
                    "unknown " + what + " field '" + entry.Key + "'; use " + string.Join(", ", friendly.Keys)
                    + " or the API's names",
                    nameof(fields));
            }

            if (numeric)
            {
                NumberOf(entry.Value, entry.Key);
            }

            wire[key] = Replies.WireValue(entry.Value);
        }

        return wire;
    }

    private static string Key(string exchange, string token) => exchange + "|" + token;

    // ------------------------------------------------------------------ positions

    private static void RecomputePosition(OrderedDictionary<string, object?> row)
    {
        long dayBuy = Whole(row.GetValueOrDefault("daybuyqty"), "daybuyqty");
        long daySell = Whole(row.GetValueOrDefault("daysellqty"), "daysellqty");
        long cfBuy = Whole(row.GetValueOrDefault("cfbuyqty"), "cfbuyqty");
        long cfSell = Whole(row.GetValueOrDefault("cfsellqty"), "cfsellqty");
        decimal dayBuyAmount = Amount(row, "daybuyamt");
        decimal daySellAmount = Amount(row, "daysellamt");
        decimal cfBuyAmount = Amount(row, "cfbuyamt");
        decimal cfSellAmount = Amount(row, "cfsellamt");
        long buyQty = cfBuy + dayBuy;
        long sellQty = cfSell + daySell;
        decimal buyAmount = cfBuyAmount + dayBuyAmount;
        decimal sellAmount = cfSellAmount + daySellAmount;
        decimal buyAverage = Average(buyAmount, buyQty);
        decimal sellAverage = Average(sellAmount, sellQty);
        long net = buyQty - sellQty;
        decimal netAverage = net > 0 ? buyAverage : net < 0 ? sellAverage : 0m;
        row["netqty"] = net.ToString(CultureInfo.InvariantCulture);
        row["netavgprc"] = Replies.AverageText(netAverage);
        row["dayavgprc"] = Replies.AverageText(netAverage);
        row["bep"] = Replies.AverageText(netAverage);
        row["daybuyavgprc"] = Replies.AverageText(Average(dayBuyAmount, dayBuy));
        row["daysellavgprc"] = Replies.AverageText(Average(daySellAmount, daySell));
        row["cfbuyavgprc"] = Replies.AverageText(Average(cfBuyAmount, cfBuy));
        row["cfsellavgprc"] = Replies.AverageText(Average(cfSellAmount, cfSell));
        row["totbuyamt"] = Replies.PriceText(buyAmount);
        row["totsellamt"] = Replies.PriceText(sellAmount);
        row["totbuyavgprc"] = Replies.AverageText(buyAverage);
        row["totsellavgprc"] = Replies.AverageText(sellAverage);
        row["rpnl"] = Replies.PriceText((sellAverage - buyAverage) * Math.Min(buyQty, sellQty));
    }

    private static decimal Amount(OrderedDictionary<string, object?> row, string key) =>
        NumberOf(row.GetValueOrDefault(key), key) ?? 0m;

    private static decimal Average(decimal total, long count) => count > 0 ? total / count : 0m;

    /// <summary>The API's product code for a product name (<c>MIS</c>) or a code (<c>I</c>).</summary>
    /// <exception cref="ArgumentException">An unknown product.</exception>
    private static string ProductCode(object? value)
    {
        string given = Replies.Text(value);
        var product = Product.Of(given);
        return product.IsKnown
            ? product.Wire
            : throw new ArgumentException(
                "unknown product '" + given + "'; use CNC, MIS, NRML, CO, BO, MTF or the API's code", nameof(value));
    }

    private static void NormalisePosition(OrderedDictionary<string, object?> values)
    {
        if (values.TryGetValue("prd", out object? product))
        {
            values["prd"] = ProductCode(product);
        }

        foreach (string key in Replies.PositionQuantities.Where(values.ContainsKey))
        {
            values[key] = Whole(values[key], key).ToString(CultureInfo.InvariantCulture);
        }

        foreach (string key in Replies.PositionAmounts.Where(values.ContainsKey))
        {
            NumberOf(values[key], key);
        }
    }

    private static OrderedDictionary<string, object?> WireRecord(IReadOnlyDictionary<string, object?> given)
    {
        OrderedDictionary<string, object?> values = Replies.Wire();
        foreach (KeyValuePair<string, object?> entry in given)
        {
            values[entry.Key] = Replies.WireValue(entry.Value);
        }

        return values;
    }

    // ------------------------------------------------------------------ set by the test

    /// <summary>Adds (or replaces) an instrument row.</summary>
    /// <returns>The row it replaced, or <see langword="null"/>.</returns>
    public OrderedDictionary<string, object?>? AddInstrument(string exchange, string token, OrderedDictionary<string, object?> row)
    {
        lock (Gate)
        {
            string key = Key(exchange, token);
            OrderedDictionary<string, object?>? previous = Instruments.GetValueOrDefault(key);
            Instruments[key] = row;
            return previous;
        }
    }

    /// <summary>
    /// Undoes <see cref="AddInstrument"/>: puts <paramref name="previous"/> back (or removes the instrument), unless another
    /// add has replaced <paramref name="row"/> since.
    /// </summary>
    public void UndoAddInstrument(
        string exchange, string token, OrderedDictionary<string, object?> row, OrderedDictionary<string, object?>? previous)
    {
        lock (Gate)
        {
            string key = Key(exchange, token);
            if (!ReferenceEquals(Instruments.GetValueOrDefault(key), row))
            {
                return;
            }

            if (previous is null)
            {
                Instruments.Remove(key);
            }
            else
            {
                Instruments[key] = previous;
            }
        }
    }

    /// <summary>The instrument row with this trading symbol, or <see langword="null"/>.</summary>
    public OrderedDictionary<string, object?>? FindInstrument(string exchange, string symbol)
    {
        lock (Gate)
        {
            foreach (OrderedDictionary<string, object?> row in Instruments.Values)
            {
                if (exchange == row.GetValueOrDefault("exch") as string && symbol == row.GetValueOrDefault("tsym") as string)
                {
                    return row;
                }
            }

            return null;
        }
    }

    /// <summary>The instrument row of <c>exchange|token</c>, or <see langword="null"/>.</summary>
    public OrderedDictionary<string, object?>? Instrument(string exchange, string token)
    {
        lock (Gate)
        {
            return Instruments.GetValueOrDefault(Key(exchange, token));
        }
    }

    /// <summary>The quote fields by <c>exchange|token</c> (under <see cref="Gate"/>).</summary>
    public Dictionary<string, OrderedDictionary<string, object?>> Quotes { get; } = new(StringComparer.Ordinal);

    /// <summary>The candles by <c>exchange|token</c> (under <see cref="Gate"/>).</summary>
    public Dictionary<string, List<OrderedDictionary<string, object?>>> Candles { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets quote fields (friendly names or wire keys).</summary>
    /// <exception cref="ArgumentException">An unknown field or a non-numeric value (nothing changes).</exception>
    public void SetQuote(string exchange, string token, IReadOnlyDictionary<string, object?> fields)
    {
        OrderedDictionary<string, object?> wire = Checked(fields, Replies.QuoteFields, Replies.QuoteWire, "quote");
        lock (Gate)
        {
            string key = Key(exchange, token);
            if (!Quotes.TryGetValue(key, out OrderedDictionary<string, object?>? quote))
            {
                quote = Replies.Wire();
                Quotes[key] = quote;
            }

            foreach (KeyValuePair<string, object?> entry in wire)
            {
                quote[entry.Key] = entry.Value;
            }
        }
    }

    /// <summary>
    /// Updates the quote and queues the change as a touchline (<c>tf</c>) and a depth (<c>df</c>) feed (the caller
    /// drains).
    /// </summary>
    /// <exception cref="ArgumentException">An unknown field or a non-numeric value (nothing changes).</exception>
    public void Tick(string exchange, string token, IReadOnlyDictionary<string, object?> fields)
    {
        OrderedDictionary<string, object?> wire = Checked(fields, Replies.QuoteFields, Replies.QuoteWire, "quote");
        DateTimeOffset now = Now();
        lock (Gate)
        {
            string key = Key(exchange, token);
            if (!Quotes.TryGetValue(key, out OrderedDictionary<string, object?>? quote))
            {
                quote = Replies.Wire();
                Quotes[key] = quote;
            }

            foreach (KeyValuePair<string, object?> entry in wire)
            {
                quote[entry.Key] = entry.Value;
            }

            _outbox.Enqueue(Replies.Feed("tf", exchange, token, wire, now));
            _outbox.Enqueue(Replies.Feed("df", exchange, token, wire, now));
        }
    }

    /// <summary>The acknowledgement of a touchline (<c>tk</c>) or depth (<c>dk</c>) subscription, with the instrument and its current quote.</summary>
    public OrderedDictionary<string, object?> SubscriptionAck(string kind, string exchange, string token)
    {
        lock (Gate)
        {
            string key = Key(exchange, token);
            IReadOnlyDictionary<string, object?> fields = Quotes.TryGetValue(key, out OrderedDictionary<string, object?>? quote)
                ? quote
                : Replies.Wire();
            return Replies.Snapshot(kind, exchange, token, Instruments.GetValueOrDefault(key), fields, Now());
        }
    }

    /// <summary>The <c>GetQuotes</c> reply for an instrument, or <see langword="null"/> when no quote was set.</summary>
    public OrderedDictionary<string, object?>? Quote(string exchange, string token)
    {
        lock (Gate)
        {
            return Quotes.TryGetValue(Key(exchange, token), out OrderedDictionary<string, object?>? fields)
                ? Replies.Quote(exchange, token, Instruments.GetValueOrDefault(Key(exchange, token)), fields, Now())
                : null;
        }
    }

    /// <summary>Sets the candles of an instrument.</summary>
    /// <exception cref="ArgumentException">An unknown field, a non-numeric value or an unsupported time (nothing changes).</exception>
    public void SetCandles(string exchange, string token, IEnumerable<IReadOnlyDictionary<string, object?>> given)
    {
        var rows = new List<OrderedDictionary<string, object?>>();
        foreach (IReadOnlyDictionary<string, object?> candle in given)
        {
            OrderedDictionary<string, object?> row = Replies.Wire();
            var rest = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> entry in candle)
            {
                if (entry.Key == "time")
                {
                    if (entry.Value is not null and not string && !Replies.IsTime(entry.Value))
                    {
                        throw new ArgumentException(
                            "candle time must be a DateTimeOffset, a UTC DateTime, a DateOnly or text, not a "
                            + (entry.Value is DateTime ? "DateTime of kind " + ((DateTime)entry.Value).Kind : entry.Value.GetType().Name),
                            nameof(given));
                    }

                    row["time"] = entry.Value;
                }
                else
                {
                    rest[entry.Key] = entry.Value;
                    row[entry.Key] = Replies.WireValue(entry.Value);
                }
            }

            Checked(rest, Replies.CandleFields, Replies.CandleWire, "candle");
            rows.Add(row);
        }

        lock (Gate)
        {
            Candles[Key(exchange, token)] = rows;
        }
    }

    /// <summary>The candles of an instrument, as set (the same row objects; the routes copy them).</summary>
    public List<OrderedDictionary<string, object?>> CandlesOf(string exchange, string token)
    {
        lock (Gate)
        {
            return Candles.GetValueOrDefault(Key(exchange, token)) ?? [];
        }
    }

    /// <summary>Sets <c>Limits</c> fields (wire keys).</summary>
    public void SetFunds(IReadOnlyDictionary<string, object?> wire)
    {
        OrderedDictionary<string, object?> values = WireRecord(wire);
        lock (Gate)
        {
            foreach (KeyValuePair<string, object?> entry in values)
            {
                Funds[entry.Key] = entry.Value;
            }
        }
    }

    /// <summary>Sets the <c>Holdings</c> records (wire keys).</summary>
    public void SetHoldings(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        List<OrderedDictionary<string, object?>> copy = [.. rows.Select(WireRecord)];
        lock (Gate)
        {
            Holdings = copy;
        }
    }

    /// <summary>
    /// Sets the starting positions (wire keys; at least <c>exch</c>, <c>tsym</c>, <c>prd</c>). A row with only
    /// <c>netqty</c> / <c>netavgprc</c> is carried forward as a buy or a sell.
    /// </summary>
    /// <exception cref="ArgumentException">An unknown product or a bad number (nothing changes).</exception>
    public void SetPositions(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        lock (Gate)
        {
            var result = new List<OrderedDictionary<string, object?>>();
            foreach (IReadOnlyDictionary<string, object?> given in rows)
            {
                OrderedDictionary<string, object?> values = WireRecord(given);
                NormalisePosition(values);
                OrderedDictionary<string, object?> row = NewPosition(
                    Replies.Text(values.GetValueOrDefault("exch")),
                    Replies.Text(values.GetValueOrDefault("tsym")),
                    Replies.Text(values.GetValueOrDefault("prd")));
                foreach (KeyValuePair<string, object?> entry in values)
                {
                    row[entry.Key] = entry.Value;
                }

                long net = Whole(values.GetValueOrDefault("netqty"), "netqty");
                if (net != 0 && !CarriedKeys.Any(values.ContainsKey))
                {
                    string side = net > 0 ? "buy" : "sell";
                    decimal average = NumberOf(values.GetValueOrDefault("netavgprc"), "netavgprc") ?? 0m;
                    row["cf" + side + "qty"] = Math.Abs(net).ToString(CultureInfo.InvariantCulture);
                    row["cf" + side + "amt"] = Replies.PriceText(average * Math.Abs(net));
                }

                RecomputePosition(row);
                result.Add(row);
            }

            Positions = result;
        }
    }

    /// <summary>Sets <c>UserDetails</c> fields (wire keys).</summary>
    public void SetUser(IReadOnlyDictionary<string, object?> wire)
    {
        OrderedDictionary<string, object?> values = WireRecord(wire);
        lock (Gate)
        {
            foreach (KeyValuePair<string, object?> entry in values)
            {
                User[entry.Key] = entry.Value;
            }
        }
    }

    /// <summary>Answers <paramref name="endpoint"/> with this body from now on.</summary>
    /// <exception cref="ArgumentException">The body is not a record or a list, or holds another type.</exception>
    public void SetReply(string endpoint, object body)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (body is string || body is not (System.Collections.IDictionary or IReadOnlyDictionary<string, object?>
            or System.Collections.IEnumerable))
        {
            throw new ArgumentException("a reply body is a record (a dictionary) or a list", nameof(body));
        }

        object? copy = Replies.JsonValue(body);
        lock (Gate)
        {
            FixedReplies[endpoint] = copy;
        }
    }

    // ------------------------------------------------------------------ requests and drills

    /// <summary>Records a REST call (secrets masked).</summary>
    public void Record(string endpoint, IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            _requests.Add(new OfflineRequest(endpoint, Mask(payload)));
        }
    }

    /// <summary>The REST calls received, oldest first (a snapshot).</summary>
    public IReadOnlyList<OfflineRequest> Requests()
    {
        lock (Gate)
        {
            return _requests.ToArray().AsReadOnly();
        }
    }

    /// <summary>The orders, oldest first (a snapshot list of live orders).</summary>
    public IReadOnlyList<OfflineOrder> Orders()
    {
        lock (Gate)
        {
            return _orders.ToArray().AsReadOnly();
        }
    }

    /// <summary>Arms <paramref name="drill"/> for the next call of <paramref name="endpoint"/> (drills queue up per endpoint).</summary>
    public void FailNext(string endpoint, Drill drill)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(drill);
        lock (Gate)
        {
            if (!_drills.TryGetValue(endpoint, out Queue<Drill>? queue))
            {
                queue = new Queue<Drill>();
                _drills[endpoint] = queue;
            }

            queue.Enqueue(drill);
        }
    }

    /// <summary>The next drill armed for <paramref name="endpoint"/>, removed, or <see langword="null"/>.</summary>
    public Drill? TakeDrill(string endpoint)
    {
        lock (Gate)
        {
            return _drills.TryGetValue(endpoint, out Queue<Drill>? queue) && queue.TryDequeue(out Drill? drill) ? drill : null;
        }
    }

    // ------------------------------------------------------------------ events

    /// <summary>Calls <paramref name="listener"/> with every stream message (<c>om</c>, <c>pm</c>, <c>tf</c>, <c>df</c>); the stream server's seam.</summary>
    /// <param name="listener">The listener; one that throws is skipped and the others still run.</param>
    public void AddListener(Action<IReadOnlyDictionary<string, object?>> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (Gate)
        {
            _listeners.Add(listener);
        }
    }

    /// <summary>
    /// Delivers the queued messages one by one, in the order the changes were made, outside <see cref="Gate"/> and
    /// never interleaved between threads. A change a listener makes is queued behind the waiting messages: a nested
    /// call returns at once and the running one delivers it.
    /// </summary>
    public void Drain()
    {
        if (_drainLock.IsHeldByCurrentThread)
        {
            return;
        }

        lock (_drainLock)
        {
            while (true)
            {
                IReadOnlyDictionary<string, object?>? message;
                Action<IReadOnlyDictionary<string, object?>>[] listeners;
                lock (Gate)
                {
                    if (!_outbox.TryDequeue(out message))
                    {
                        return;
                    }

                    listeners = [.. _listeners];
                }

                foreach (Action<IReadOnlyDictionary<string, object?>> listener in listeners)
                {
                    try
                    {
                        listener(message);
                    }
#pragma warning disable CA1031 // a failing listener (a stream gone away) never stops the others or the test
                    catch (Exception)
#pragma warning restore CA1031
                    {
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ orders: strategy side

    /// <summary>Books a new order as the place mode says (the caller drains).</summary>
    /// <exception cref="ArgumentException">A bad number in the payload (nothing changes).</exception>
    public OfflineOrder Place(IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            string orderType = Replies.Text(payload.GetValueOrDefault("prctyp"));
            foreach (string leg in (string[])["blprc", "bpprc", "trailprc"])
            {
                NumberOf(payload.GetValueOrDefault(leg), leg);
            }

            long quantity = Whole(payload.GetValueOrDefault("qty"), "qty");
            decimal? price = OrderPrice(orderType, payload.GetValueOrDefault("prc"));
            decimal? trigger = NumberOf(payload.GetValueOrDefault("trgprc"), "trgprc");
            string id = _day + (_orderSeq + 1).ToString("D8", CultureInfo.InvariantCulture);
            var order = new OrderState(
                id,
                Replies.Text(payload.GetValueOrDefault("exch")),
                Replies.Text(payload.GetValueOrDefault("tsym")),
                Replies.Text(payload.GetValueOrDefault("trantype")),
                quantity,
                price,
                trigger,
                orderType,
                Replies.Text(payload.GetValueOrDefault("prd")),
                "PENDING",
                0,
                null,
                null,
                Mask(payload));
            DateTimeOffset now = Now();
            string placed = Replies.Epoch(now);
            var live = new OfflineOrder(order, placed);
            var steps = new List<(OrderState State, string Report)> { (order, "NewAck") };
            if (_defaultPlace == "open")
            {
                steps.Add((order with { Status = WorkingStatus(orderType) }, "New"));
            }
            else if (_defaultPlace == "reject")
            {
                steps.Add((order with { Status = "REJECTED", RejectReason = _defaultRejectMessage }, "Rejected"));
            }

            var rows = steps.Select(step => HistoryRow(step.State, placed, now, step.Report)).ToList();
            var messages = steps.Select(step => Replies.OrderUpdate(step.State, ClientId, now, step.Report, null)).ToList();
            _orderSeq++;
            for (int i = 0; i < steps.Count; i++)
            {
                live.Apply(steps[i].State, rows[i]);
            }

            _orders.Add(live);
            foreach (OrderedDictionary<string, object?> message in messages)
            {
                _outbox.Enqueue(message);
            }

            return live;
        }
    }

    /// <summary>Applies a <c>ModifyOrder</c> (the caller drains).</summary>
    /// <exception cref="ArgumentException">A bad number (nothing changes).</exception>
    public Outcome Modify(IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            string orderId = Replies.Text(payload.GetValueOrDefault("norenordno"));
            if (Find(orderId) is not { } live)
            {
                return new Outcome(false, "Order not found to Modify");
            }

            OrderState order = live.State;
            if (!OpenStates.Contains(order.Status))
            {
                return new Outcome(false, "order is not open to modify");
            }

            string orderType = Replies.Text(payload.GetValueOrDefault("prctyp"), order.OrderType);
            long quantity = order.Quantity;
            if (payload.ContainsKey("qty"))
            {
                quantity = Whole(payload["qty"], "qty");
                if (quantity <= order.FilledQuantity)
                {
                    return new Outcome(
                        false,
                        "quantity must be more than the filled quantity " + order.FilledQuantity.ToString(CultureInfo.InvariantCulture));
                }
            }

            decimal? price = order.Price;
            if (payload.ContainsKey("prc") || NoPrice.Contains(orderType))
            {
                price = OrderPrice(orderType, payload.GetValueOrDefault("prc"));
            }

            decimal? trigger = order.TriggerPrice;
            if (payload.ContainsKey("trgprc"))
            {
                trigger = NumberOf(payload["trgprc"], "trgprc");
            }
            else if (!orderType.StartsWith("SL", StringComparison.Ordinal))
            {
                trigger = null;
            }

            string status = order.Status;
            if (orderType != order.OrderType && status != "PENDING")
            {
                status = WorkingStatus(orderType);
            }

            Update(live, "Replaced", order with
            {
                Quantity = quantity,
                Price = price,
                TriggerPrice = trigger,
                OrderType = orderType,
                Status = status,
            });
            return new Outcome(true, orderId);
        }
    }

    /// <summary>Applies a <c>CancelOrder</c> (the caller drains).</summary>
    public Outcome CancelRequest(string orderId)
    {
        lock (Gate)
        {
            if (Find(orderId) is not { } live)
            {
                return new Outcome(false, "Order not found to Cancel");
            }

            if (!OpenStates.Contains(live.State.Status))
            {
                return new Outcome(false, "order is not open to cancel");
            }

            Update(live, "Canceled", live.State with { Status = "CANCELED" });
            return new Outcome(true, orderId);
        }
    }

    /// <summary>
    /// Applies an <c>ExitSNOOrder</c> (the caller drains). Only a cover (<c>H</c>) or bracket (<c>B</c>) order can be
    /// exited (documented); the broker cancels the whole order (assumed: it models no SNO legs, so the test fills any
    /// square-off itself).
    /// </summary>
    public Outcome ExitRequest(string orderId)
    {
        lock (Gate)
        {
            if (Find(orderId) is not { } live)
            {
                return new Outcome(false, "Order not found to Exit");
            }

            if (!Exitable.Contains(live.State.Product))
            {
                return new Outcome(false, "order is not a cover or bracket order");
            }

            if (!OpenStates.Contains(live.State.Status))
            {
                return new Outcome(false, "order is not open to exit");
            }

            Update(live, "Canceled", live.State with { Status = "CANCELED" });
            return new Outcome(true, orderId);
        }
    }

    // ------------------------------------------------------------------ GTT

    private static OrderedDictionary<string, object?> Stored(IReadOnlyDictionary<string, object?> payload)
    {
        var fields = new OrderedDictionary<string, object?>(Mask(payload), StringComparer.Ordinal);
        fields.Remove("uid");
        fields.Remove("al_id");
        return fields;
    }

    private static OrderedDictionary<string, object?> GttFieldsOf(IReadOnlyDictionary<string, object?> payload)
    {
        string[] missing = [.. GttFields.Where(key => Blank(payload.GetValueOrDefault(key)))];
        if (missing.Length > 0)
        {
            throw new ArgumentException(string.Join(", ", missing) + " required", nameof(payload));
        }

        if (OcoAlertTypes.Contains(Replies.Text(payload.GetValueOrDefault("ai_t"))))
        {
            // Stored as a GTT, it would be listed as an OCO row: refused like any other bad field.
            throw new ArgumentException(OcoOnGttPath, nameof(payload));
        }

        NumberOf(payload.GetValueOrDefault("d"), "d");
        NumberOf(payload.GetValueOrDefault("prc"), "prc");
        NumberOf(payload.GetValueOrDefault("trgprc"), "trgprc");
        Whole(payload.GetValueOrDefault("qty"), "qty");
        return Stored(payload);
    }

    private string NextAlertId()
    {
        _gttSeq++;
        return _day + _gttSeq.ToString("D8", CultureInfo.InvariantCulture);
    }

    private static OrderedDictionary<string, object?> WithId(string alertId, OrderedDictionary<string, object?> fields)
    {
        OrderedDictionary<string, object?> alert = Replies.Wire();
        alert["al_id"] = alertId;
        foreach (KeyValuePair<string, object?> entry in fields)
        {
            alert[entry.Key] = entry.Value;
        }

        return alert;
    }

    /// <summary>Stores a <c>PlaceGTTOrder</c> as a pending GTT.</summary>
    /// <returns>Its alert id.</returns>
    /// <exception cref="ArgumentException">A missing or bad field (nothing changes).</exception>
    public string PlaceGtt(IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            OrderedDictionary<string, object?> fields = GttFieldsOf(payload);
            string alertId = NextAlertId();
            Gtts.Add(WithId(alertId, fields));
            return alertId;
        }
    }

    /// <summary>Applies a <c>ModifyGTTOrder</c>.</summary>
    /// <exception cref="ArgumentException">A missing or bad field (nothing changes).</exception>
    public Outcome ModifyGtt(IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            string alertId = Replies.Text(payload.GetValueOrDefault("al_id"));
            OrderedDictionary<string, object?> fields = GttFieldsOf(payload);
            OrderedDictionary<string, object?>? gtt = PendingAlert(alertId);
            if (gtt is null || IsOco(gtt))
            {
                return new Outcome(false, "GTT not found to Modify");
            }

            if (!Equals(fields.GetValueOrDefault("ai_t"), gtt.GetValueOrDefault("ai_t")))
            {
                return new Outcome(false, "ai_t cannot be modified"); // documented
            }

            Gtts[Gtts.IndexOf(gtt)] = WithId(alertId, fields);
            return new Outcome(true, alertId);
        }
    }

    /// <summary>Applies a <c>CancelGTTOrder</c>.</summary>
    public Outcome CancelGtt(string alertId)
    {
        lock (Gate)
        {
            OrderedDictionary<string, object?>? gtt = PendingAlert(alertId);
            if (gtt is null || IsOco(gtt))
            {
                return new Outcome(false, "GTT not found to Cancel");
            }

            Gtts.Remove(gtt);
            return new Outcome(true, alertId);
        }
    }

    /// <summary>
    /// Fires a pending GTT: places its order as <see cref="Place"/> does (<c>add_ord_id</c> = the alert id) and lists
    /// the GTT as triggered (the caller drains).
    /// </summary>
    /// <returns>The new order id.</returns>
    /// <exception cref="ArgumentException">No GTT with that id is pending.</exception>
    /// <exception cref="InvalidOperationException">An OCO alert: OCO alerts are never triggered.</exception>
    public string TriggerGtt(string alertId)
    {
        lock (Gate)
        {
            OrderedDictionary<string, object?> gtt = PendingAlert(alertId)
                ?? throw new ArgumentException("no pending GTT with alert id '" + alertId + "'", nameof(alertId));
            if (IsOco(gtt))
            {
                throw new InvalidOperationException(OcoNeverTriggered);
            }

            OrderedDictionary<string, object?> payload = Replies.Wire();
            foreach (string field in GttOrderFields.Where(gtt.ContainsKey))
            {
                payload[field] = gtt[field];
            }

            payload["uid"] = ClientId;
            payload["actid"] = ClientId;
            payload["add_ord_id"] = alertId;
            OfflineOrder order = Place(payload); // checks first: a failure changes nothing
            Gtts.Remove(gtt);
            var fired = new OrderedDictionary<string, object?>(gtt, StringComparer.Ordinal) { ["norentm"] = Now() };
            TriggeredGtts.Add(fired);
            return order.Id;
        }
    }

    // ------------------------------------------------------------------ OCO (stored with the GTTs)

    /// <summary>The OCO's fields; the reference broker's checks and messages, one problem at a time.</summary>
    private static OrderedDictionary<string, object?> OcoFieldsOf(IReadOnlyDictionary<string, object?> payload)
    {
        string[] missing = [.. OcoFields.Where(key => Blank(payload.GetValueOrDefault(key)))];
        if (missing.Length > 0)
        {
            throw new ArgumentException(string.Join(", ", missing) + " required", nameof(payload));
        }

        if (!OcoAlertTypes.Contains(Replies.Text(payload.GetValueOrDefault("ai_t"))))
        {
            throw new ArgumentException("ai_t must be one of " + string.Join(", ", OcoAlertTypes), nameof(payload));
        }

        if (payload.GetValueOrDefault("oivariable") is not IReadOnlyList<object?> { Count: 2 } triggers)
        {
            throw new ArgumentException(NoTriggers, nameof(payload));
        }

        var seen = new List<string>();
        foreach (object? item in triggers)
        {
            if (item is not IReadOnlyDictionary<string, object?> slot)
            {
                throw new ArgumentException(NoTriggers, nameof(payload));
            }

            string? name = slot.GetValueOrDefault("var_name") as string;
            decimal? number = NumberOf(slot.GetValueOrDefault("d"), "d");
            if (name is not ("x" or "y") || seen.Contains(name) || number is null)
            {
                throw new ArgumentException(NoTriggers, nameof(payload));
            }

            seen.Add(name);
        }

        foreach (string key in OcoLegs)
        {
            if (payload.GetValueOrDefault(key) is not IReadOnlyDictionary<string, object?> leg)
            {
                throw new ArgumentException(key + " required", nameof(payload));
            }

            string[] absent = [.. OcoLegFields.Where(field => Blank(leg.GetValueOrDefault(field)))];
            if (absent.Length > 0)
            {
                throw new ArgumentException(key + ": " + string.Join(", ", absent) + " required", nameof(payload));
            }

            NumberOf(leg.GetValueOrDefault("prc"), "prc");
            NumberOf(leg.GetValueOrDefault("trgprc"), "trgprc");
            Whole(leg.GetValueOrDefault("qty"), "qty");
        }

        return Stored(payload);
    }

    /// <summary>Stores a <c>PlaceOCOOrder</c> as a pending OCO.</summary>
    /// <returns>Its alert id.</returns>
    /// <exception cref="ArgumentException">A missing or bad field (nothing changes).</exception>
    public string PlaceOco(IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            OrderedDictionary<string, object?> fields = OcoFieldsOf(payload);
            string alertId = NextAlertId();
            OrderedDictionary<string, object?> oco = WithId(alertId, fields);
            oco["norentm"] = Now();
            Gtts.Add(oco);
            return alertId;
        }
    }

    /// <summary>Applies a <c>ModifyOCOOrder</c>.</summary>
    /// <returns>Whether the alert is a pending OCO.</returns>
    /// <exception cref="ArgumentException">A missing or bad field (nothing changes).</exception>
    public bool ModifyOco(IReadOnlyDictionary<string, object?> payload)
    {
        lock (Gate)
        {
            string alertId = Replies.Text(payload.GetValueOrDefault("al_id"));
            OrderedDictionary<string, object?> fields = OcoFieldsOf(payload);
            OrderedDictionary<string, object?>? oco = PendingAlert(alertId);
            if (oco is null || !IsOco(oco))
            {
                return false;
            }

            OrderedDictionary<string, object?> next = WithId(alertId, fields);
            next["norentm"] = oco.GetValueOrDefault("norentm");
            Gtts[Gtts.IndexOf(oco)] = next;
            return true;
        }
    }

    /// <summary>Applies a <c>CancelOCOOrder</c>.</summary>
    /// <returns>Whether the alert is a pending OCO.</returns>
    public bool CancelOco(string alertId)
    {
        lock (Gate)
        {
            OrderedDictionary<string, object?>? oco = PendingAlert(alertId);
            if (oco is null || !IsOco(oco))
            {
                return false;
            }

            Gtts.Remove(oco);
            TriggeredGtts.Add(oco);
            return true;
        }
    }

    private OrderedDictionary<string, object?>? PendingAlert(string alertId) =>
        Gtts.FirstOrDefault(gtt => alertId == gtt.GetValueOrDefault("al_id") as string);

    // ------------------------------------------------------------------ orders: test side

    /// <summary><c>PENDING</c> to working (the caller drains).</summary>
    public void Accept(string orderId)
    {
        lock (Gate)
        {
            OfflineOrder live = Require(orderId, ["PENDING"], "accept");
            Update(live, "New", live.State with { Status = WorkingStatus(live.State.OrderType) });
        }
    }

    /// <summary>Rejects an open order (the caller drains).</summary>
    public void Reject(string orderId, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (Gate)
        {
            OfflineOrder live = Require(orderId, OpenStates, "reject");
            Update(live, "Rejected", live.State with { Status = "REJECTED", RejectReason = message });
        }
    }

    /// <summary>Cancels an open order, as the exchange would (the caller drains).</summary>
    public void Cancel(string orderId)
    {
        lock (Gate)
        {
            OfflineOrder live = Require(orderId, OpenStates, "cancel");
            Update(live, "Canceled", live.State with { Status = "CANCELED" });
        }
    }

    /// <summary><c>TRIGGER_PENDING</c> to <c>OPEN</c> (the caller drains).</summary>
    public void Trigger(string orderId)
    {
        lock (Gate)
        {
            OfflineOrder live = Require(orderId, ["TRIGGER_PENDING"], "trigger");
            Update(live, "New", live.State with { Status = "OPEN" });
        }
    }

    /// <summary>
    /// Fills <paramref name="quantity"/> (all that is open when <see langword="null"/>) at <paramref name="price"/>;
    /// partial fills accumulate (the caller drains).
    /// </summary>
    /// <exception cref="ArgumentException">An unknown order, a bad quantity or a price that is not a number.</exception>
    /// <exception cref="InvalidOperationException">The order is not <c>OPEN</c> or <c>TRIGGER_PENDING</c>.</exception>
    public void Fill(string orderId, PriceInput price, long? quantity)
    {
        lock (Gate)
        {
            OfflineOrder live = Require(orderId, Fillable, "fill");
            OrderState order = live.State;
            long remaining = order.Quantity - order.FilledQuantity;
            long count = quantity ?? remaining;
            if (count < 1 || count > remaining)
            {
                throw new ArgumentException(
                    "fill quantity must be 1 to " + remaining.ToString(CultureInfo.InvariantCulture) + ", got "
                    + count.ToString(CultureInfo.InvariantCulture),
                    nameof(quantity));
            }

            decimal fillPrice = Replies.ToDecimal(price) ?? throw new ArgumentException("price must be a number", nameof(price));
            long filled = order.FilledQuantity + count;
            decimal value = _filledValue.GetValueOrDefault(order.Id) + (fillPrice * count);
            OrderState next = order with
            {
                FilledQuantity = filled,
                AveragePrice = value / filled,
                Status = filled == order.Quantity ? "COMPLETE" : "OPEN",
            };
            string fillId = (_fillSeq + 1).ToString(CultureInfo.InvariantCulture);
            DateTimeOffset now = Now();
            OrderedDictionary<string, object?> row = HistoryRow(next, live.Placed, now, "Fill");
            OrderedDictionary<string, object?> om = Replies.OrderUpdate(next, ClientId, now, "Fill", (fillId, count, fillPrice));
            OrderedDictionary<string, object?> trade = Replies.TradeRow(
                next, ClientId, FindInstrument(order.Exchange, order.Symbol), now, fillId, count, fillPrice);
            OrderedDictionary<string, object?>? existing = PositionOf(order);
            OrderedDictionary<string, object?> position = existing is null
                ? NewPosition(order.Exchange, order.Symbol, order.Product)
                : new OrderedDictionary<string, object?>(existing, StringComparer.Ordinal);
            string side = order.Side == "B" ? "buy" : "sell";
            string quantityKey = "day" + side + "qty";
            string amountKey = "day" + side + "amt";
            position[quantityKey] = (Whole(position.GetValueOrDefault(quantityKey), quantityKey) + count)
                .ToString(CultureInfo.InvariantCulture);
            position[amountKey] = Replies.PriceText(Amount(position, amountKey) + (fillPrice * count));
            RecomputePosition(position);
            OrderedDictionary<string, object?> pm = Replies.PositionUpdate(position);

            // Everything is computed: apply it.
            _fillSeq++;
            _filledValue[order.Id] = value;
            live.Apply(next, Replies.ReadOnly(row));
            Trades.Add(trade);
            if (existing is null)
            {
                Positions.Add(position);
            }
            else
            {
                Positions[Positions.IndexOf(existing)] = position;
            }

            _outbox.Enqueue(om);
            _outbox.Enqueue(pm);
        }
    }

    // ------------------------------------------------------------------ helpers

    private OfflineOrder? Find(string orderId) => _orders.FirstOrDefault(order => order.Id == orderId);

    private OfflineOrder Require(string orderId, string[] states, string action)
    {
        OfflineOrder live = Find(orderId) ?? throw new ArgumentException("no order with id '" + orderId + "'", nameof(orderId));
        string status = live.State.Status;
        if (!states.Contains(status))
        {
            throw new InvalidOperationException(
                "cannot " + action + " order " + orderId + ": it is " + status + ", not " + string.Join(" or ", states));
        }

        return live;
    }

    private OrderedDictionary<string, object?> HistoryRow(OrderState order, string placed, DateTimeOffset when, string report) =>
        Replies.HistoryRow(order, placed, ClientId, FindInstrument(order.Exchange, order.Symbol), when, report);

    /// <summary>Builds the row and the <c>om</c> for <paramref name="next"/> first, then applies them.</summary>
    private void Update(OfflineOrder live, string report, OrderState next)
    {
        DateTimeOffset now = Now();
        OrderedDictionary<string, object?> row = HistoryRow(next, live.Placed, now, report);
        OrderedDictionary<string, object?> message = Replies.OrderUpdate(next, ClientId, now, report, null);
        live.Apply(next, Replies.ReadOnly(row));
        _outbox.Enqueue(message);
    }

    private OrderedDictionary<string, object?> NewPosition(string exchange, string symbol, string product)
    {
        OrderedDictionary<string, object?>? instrument = FindInstrument(exchange, symbol);
        string token = instrument?.GetValueOrDefault("token") as string ?? "";
        return Replies.PositionRow(ClientId, exchange, token, symbol, product, instrument);
    }

    private OrderedDictionary<string, object?>? PositionOf(OrderState order) =>
        Positions.FirstOrDefault(row => order.Exchange == row.GetValueOrDefault("exch") as string
            && order.Symbol == row.GetValueOrDefault("tsym") as string
            && order.Product == row.GetValueOrDefault("prd") as string);

    /// <summary>The account only.</summary>
    public override string ToString() => "BrokerState(clientId=" + ClientId + ")";
}

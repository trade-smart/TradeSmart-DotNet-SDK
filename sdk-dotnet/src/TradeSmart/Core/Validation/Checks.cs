using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Validation;

/// <summary>A checked price: its wire text and its value (for the sign and side rules).</summary>
/// <param name="Text">The wire text (<see cref="PriceText"/>).</param>
/// <param name="Value">The value; <see cref="decimal"/> holds every accepted price exactly.</param>
internal readonly record struct CheckedPrice(string Text, decimal Value)
{
    /// <summary>The placeholder of a failed required price; never sent (the call throws first).</summary>
    public static readonly CheckedPrice Failed = new("", 0m);

    /// <summary>The price <c>0</c> of a market order sent without one.</summary>
    public static readonly CheckedPrice Zero = new("0", 0m);

    /// <summary>The text and value only, never shown.</summary>
    public override string ToString() => "CheckedPrice";
}

/// <summary>
/// Collects the failed field checks of one call (contract §2.4, §2.8, §2.9; Python's request models, Java
/// <c>OrderValidation.Checks</c>): every field is checked and each failure is one <see cref="FieldError"/> on its wire
/// key, in check order; a required value left unset is <c>missing</c>. A failed required check returns a placeholder
/// (<c>""</c>, <c>0</c>, <see cref="CheckedPrice.Failed"/>) that is never sent: the caller throws with
/// <see cref="ThrowIfInvalid"/> before it builds a payload. Messages never contain a value.
/// </summary>
internal sealed class Checks
{
    /// <summary><c>MKT</c> and <c>SL-MKT</c>: no price needed (<c>prc</c> is sent as <c>0</c>).</summary>
    public static readonly IReadOnlySet<string> MarketTypes =
        new HashSet<string>(StringComparer.Ordinal) { Enums.OrderType.MARKET.Wire, Enums.OrderType.SL_M.Wire };

    /// <summary><c>SL-LMT</c> and <c>SL-MKT</c>: a trigger price is required.</summary>
    public static readonly IReadOnlySet<string> StopTypes =
        new HashSet<string>(StringComparer.Ordinal) { Enums.OrderType.SL.Wire, Enums.OrderType.SL_M.Wire };

    private readonly List<FieldError> _errors = [];
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);

    /// <summary>The failed checks so far, in order.</summary>
    public IReadOnlyList<FieldError> Errors => _errors;

    /// <summary>A failed cross-field rule: an empty <c>loc</c>, named by its message (Python).</summary>
    public static RequestValidationException Rule(string message) =>
        new([new FieldError([], message, "value_error")]);

    /// <summary>Records a failed check of <paramref name="key"/>; returns the placeholder text.</summary>
    public string Fail(string key, string type, string msg)
    {
        _failed.Add(key);
        _errors.Add(new FieldError([key], msg, type));
        return "";
    }

    /// <summary>Whether no check of <paramref name="key"/> failed.</summary>
    public bool Ok(string key) => !_failed.Contains(key);

    /// <summary>Throws the collected failures, if any.</summary>
    /// <exception cref="RequestValidationException">A check failed.</exception>
    public void ThrowIfInvalid()
    {
        if (_errors.Count > 0)
        {
            throw new RequestValidationException(_errors);
        }
    }

    // The enum checks: unset is missing, a value that is not a member (or default) is "enum" on the wire key.

    public string Exchange(Exchange? value) =>
        value is not { } v ? Missing("exch") : v.IsKnown ? v.Wire : Fail("exch", "enum", "unknown exchange");

    public string Product(Product? value) =>
        value is not { } v ? Missing("prd") : v.IsKnown ? v.Wire : Fail("prd", "enum", "unknown product");

    public string OrderType(OrderType? value) =>
        value is not { } v ? Missing("prctyp") : v.IsKnown ? v.Wire : Fail("prctyp", "enum", "unknown order type");

    public string TransactionType(TransactionType? value) =>
        value is not { } v
            ? Missing("trantype")
            : v.IsKnown ? v.Wire : Fail("trantype", "enum", "unknown transaction type");

    public string Validity(Validity? value) =>
        value is not { } v ? Missing("ret") : v.IsKnown ? v.Wire : Fail("ret", "enum", "unknown validity");

    public string GttValidity(GttValidity? value) =>
        value is not { } v
            ? Missing("validity")
            : v.IsKnown ? v.Wire : Fail("validity", "enum", "unknown GTT validity");

    /// <summary>A known alert type that is not an OCO code (contract §2.8, §2.9).</summary>
    public string AlertType(GttAlertType? value)
    {
        if (value is not { } v)
        {
            return Missing("ai_t");
        }

        if (!v.IsKnown)
        {
            return Fail("ai_t", "enum", "unknown alert type");
        }

        return v == GttAlertType.OCO_BUY || v == GttAlertType.OCO_SELL
            ? Fail(
                "ai_t",
                "value_error",
                "an OCO alert type is placed and changed with PlaceOco / ModifyOco, not PlaceGtt / ModifyGtt")
            : v.Wire;
    }

    /// <summary>A required string, any text (an empty one included).</summary>
    public string Text(string? value, string key) => value ?? Missing(key);

    /// <summary>A required non-empty string (order ids).</summary>
    public string NonEmpty(string? value, string key) =>
        value is null ? Missing(key) : value.Length == 0 ? Fail(key, "string_too_short", "must not be empty") : value;

    /// <summary>A required string with a non-whitespace character (GTT tag, alert id, algo id).</summary>
    public string NonBlank(string? value, string key) =>
        value is null
            ? Missing(key)
            : Whitespace.IsBlank(value) ? Fail(key, "string_pattern_mismatch", "must not be blank") : value;

    /// <summary>The algo id when one is given (per call or configured): a non-blank string.</summary>
    public string? AlgoId(string? value) => value is null ? null : NonBlank(value, "algo_id");

    /// <summary>A required whole number of at least <paramref name="min"/>.</summary>
    public long Quantity(long? value, string key, long min)
    {
        if (value is null)
        {
            Missing(key);
            return 0;
        }

        return OptionalQuantity(value, key, min) ?? 0;
    }

    /// <summary>An optional whole number of at least <paramref name="min"/>: <see langword="null"/> when not given.</summary>
    public long? OptionalQuantity(long? value, string key, long min)
    {
        if (value < min)
        {
            Fail(
                key,
                "greater_than_equal",
                "must be greater than or equal to " + min.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return null;
        }

        return value;
    }

    /// <summary>
    /// An optional price (Python <c>Money</c>, at least 0): <see langword="null"/> when not given. Blank text counts as
    /// not given (Python <c>_parse_price</c>); a blank required price is still refused.
    /// </summary>
    public CheckedPrice? Price(PriceInput? value, string key)
    {
        if (value is null || (value.Value.Kind == PriceInput.Form.Text && Whitespace.IsBlank(value.Value.Text!)))
        {
            return null;
        }

        return RequiredPrice(value, key);
    }

    /// <summary>A required price: a finite decimal, at least 0.</summary>
    public CheckedPrice RequiredPrice(PriceInput? value, string key)
    {
        CheckedPrice price = SignedPrice(value, key);
        if (Ok(key) && price.Value < 0)
        {
            Fail(key, "greater_than_equal", "must be greater than or equal to 0");
            return CheckedPrice.Failed;
        }

        return price;
    }

    /// <summary>A required finite decimal of any sign (the GTT trigger value).</summary>
    public CheckedPrice SignedPrice(PriceInput? value, string key)
    {
        if (value is null)
        {
            Missing(key);
            return CheckedPrice.Failed;
        }

        string text;
        try
        {
            text = PriceText.Of(value.Value, key);
        }
        catch (RequestValidationException error)
        {
            _failed.Add(key);
            _errors.AddRange(error.Errors);
            return CheckedPrice.Failed;
        }

        // A double's text can be beyond decimal's range or scale: refused, never rounded.
        if (!Decimals.TryParse(text, out decimal number))
        {
            Fail(key, "decimal_parsing", "expected a number that a decimal holds exactly");
            return CheckedPrice.Failed;
        }

        return new CheckedPrice(text, number);
    }

    /// <summary>
    /// The order price: as given, or <c>0</c> for a <c>MKT</c> / <c>SL-MKT</c> order without one (Python
    /// <c>_default_market_price</c>); otherwise required.
    /// </summary>
    public CheckedPrice OrderPrice(PriceInput? value, string orderType) =>
        value is null && MarketTypes.Contains(orderType) ? CheckedPrice.Zero : RequiredPrice(value, "prc");

    private string Missing(string key) => Fail(key, "missing", "is required");
}

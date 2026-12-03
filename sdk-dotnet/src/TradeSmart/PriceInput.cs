using System.ComponentModel;

namespace TradeSmartOnline.Sdk;

/// <summary>
/// A price passed to a request, such as an order's price or trigger price. Pass a <see cref="decimal"/> (sent with its
/// scale: <c>101.10m</c> is <c>"101.10"</c>), decimal text as a <see cref="string"/> (checked, then sent with its own
/// digits: <c>"101.10"</c>), an integer as a <see cref="long"/> or <see cref="int"/> (<c>2000</c> is <c>"2000"</c>), or
/// a <see cref="double"/> (sent as its shortest round-trip text: <c>101.1</c> is <c>"101.1"</c>); each converts
/// implicitly.
/// </summary>
/// <remarks>
/// <para>
/// The wire text never depends on the machine's culture (never <c>101,10</c>) and never has an exponent. Text follows
/// the contract's decimal grammar: an optional sign, ASCII digits with an optional point and fraction, an optional
/// exponent, surrounding whitespace ignored; no <c>_</c> separators, other digits, <c>NaN</c> or <c>Infinity</c>, and
/// no value a <see cref="decimal"/> cannot hold exactly. An exponent is written out (<c>"1e2"</c> is sent as
/// <c>"100"</c>), as are a <c>+</c> sign and leading zeros dropped (<c>"+007.50"</c> is <c>"7.50"</c>).
/// </para>
/// <para>
/// A <see cref="double"/> is binary: <c>0.1 + 0.2</c> is sent as <c>"0.30000000000000004"</c>. Use a
/// <see cref="decimal"/>, or <see cref="Prices.RoundToTick(double, double)"/> first. NaN and the infinities, text
/// outside the grammar and <c>default(PriceInput)</c> are refused with a <see cref="Errors.RequestValidationException"/>
/// on the field when the request is made, and nothing is sent. There is no conversion from <see cref="float"/>: its
/// widening to <see cref="double"/> would send digits the caller never wrote (<c>1.1f</c> is
/// <c>1.100000023841858</c>).
/// </para>
/// </remarks>
public readonly struct PriceInput
{
    private PriceInput(Form kind, decimal number, string? text, long integer, double binary)
    {
        Kind = kind;
        Number = number;
        Text = text;
        Integer = integer;
        Binary = binary;
    }

    /// <summary>Which value the price holds.</summary>
    internal enum Form
    {
        None,
        Decimal,
        Text,
        Integer,
        Double,
    }

    internal Form Kind { get; }

    internal decimal Number { get; }

    internal string? Text { get; }

    internal long Integer { get; }

    internal double Binary { get; }

    /// <summary>A decimal, sent as plain text with its scale (<c>101.10m</c> is <c>"101.10"</c>).</summary>
    /// <param name="value">The price.</param>
    public static implicit operator PriceInput(decimal value) => new(Form.Decimal, value, null, 0, 0);

    /// <summary>
    /// Decimal text, checked against the contract's grammar when the request is made and sent with its own digits; a
    /// <see langword="null"/> is refused like <c>default(PriceInput)</c>.
    /// </summary>
    /// <param name="value">The price as text, such as <c>"101.10"</c>.</param>
    public static implicit operator PriceInput(string? value) =>
        value is null ? default : new(Form.Text, 0, value, 0, 0);

    /// <summary>An integer price, sent as its digits.</summary>
    /// <param name="value">The price.</param>
    public static implicit operator PriceInput(long value) => new(Form.Integer, 0, null, value, 0);

    /// <summary>An integer price, sent as its digits.</summary>
    /// <param name="value">The price.</param>
    public static implicit operator PriceInput(int value) => new(Form.Integer, 0, null, value, 0);

    /// <summary>
    /// A binary floating-point price, sent as its shortest round-trip text without an exponent (<c>1e-7</c> is
    /// <c>"0.0000001"</c>); NaN and the infinities are refused when the request is made.
    /// </summary>
    /// <param name="value">The price.</param>
    public static implicit operator PriceInput(double value) => new(Form.Double, 0, null, 0, value);

    /// <summary>
    /// Not supported: a <see cref="float"/> widened to <see cref="double"/> carries digits the caller never wrote. Use a
    /// <see cref="decimal"/> (<c>1.1m</c>) or a <see cref="double"/> (<c>1.1</c>).
    /// </summary>
    /// <param name="value">Not used: a caller that gets past the compile error (another language, reflection) gets
    /// <c>default(PriceInput)</c>, which is refused when the request is made.</param>
    [Obsolete("A float price would be sent with digits never written (1.1f is 1.100000023841858): use a decimal such as 1.1m.", error: true)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PriceInput(float value) => default;
}

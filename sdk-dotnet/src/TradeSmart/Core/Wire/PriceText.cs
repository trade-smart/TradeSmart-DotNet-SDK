using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Wire;

/// <summary>
/// The wire text of a <see cref="PriceInput"/> (contract §7.3): always plain decimal text in the invariant culture,
/// never an exponent and never a binary expansion.
/// <list type="bullet">
/// <item><see cref="decimal"/>: <see cref="Decimals.Plain"/>, its scale kept (<c>101.10m</c> → <c>"101.10"</c>).</item>
/// <item>
/// <see cref="string"/>: surrounding whitespace ignored, checked with <see cref="Decimals.TryParse"/> (the contract's
/// grammar, and a value <see cref="decimal"/> holds exactly), then sent with its own digits as Python writes
/// <c>format(Decimal(text.strip()), "f")</c>: trailing zeros and the sign of a negative zero kept (<c>"-0.00"</c>),
/// an exponent written out (<c>"1e2"</c> → <c>"100"</c>), a <c>+</c> sign and leading zeros dropped.
/// </item>
/// <item><see cref="long"/>/<see cref="int"/>: the integer's digits (<c>2000</c> → <c>"2000"</c>).</item>
/// <item>
/// <see cref="double"/>: its shortest round-trip text (<c>"R"</c>, invariant culture), the exponent written out
/// (<c>1e-7</c> → <c>"0.0000001"</c>, <c>1e23</c> → <c>"100000000000000000000000"</c>); a zero is <c>"0"</c>.
/// </item>
/// </list>
/// Anything else is a <see cref="RequestValidationException"/> on the field; its message never contains the value.
/// Range rules (a price ≥ 0, &gt; 0 for a limit order) are the caller's.
/// </summary>
internal static class PriceText
{
    /// <summary>The wire text of <paramref name="input"/>.</summary>
    /// <param name="input">The price.</param>
    /// <param name="field">The wire key an error names, such as <c>prc</c>.</param>
    /// <returns>Plain decimal text.</returns>
    /// <exception cref="RequestValidationException">
    /// <paramref name="input"/> is <c>default</c> or <see langword="null"/> text (<c>decimal_type</c>), text outside
    /// the grammar or <see cref="decimal"/>'s range (<c>decimal_parsing</c>), or a NaN or infinite double
    /// (<c>finite_number</c>).
    /// </exception>
    public static string Of(PriceInput input, string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        switch (input.Kind)
        {
            case PriceInput.Form.Decimal:
                return Decimals.Plain(input.Number);
            case PriceInput.Form.Text:
                return OfText(input.Text!, field);
            case PriceInput.Form.Integer:
                return input.Integer.ToString(CultureInfo.InvariantCulture);
            case PriceInput.Form.Double:
                if (!double.IsFinite(input.Binary))
                {
                    throw RequestValidationException.Of(field, "finite_number", "expected a finite number");
                }

                if (input.Binary == 0)
                {
                    return "0";
                }

                return Plain(input.Binary.ToString("R", CultureInfo.InvariantCulture));
            default:
                throw RequestValidationException.Of(
                    field, "decimal_type", "expected a decimal, decimal text, an integer or a finite double");
        }
    }

    private static string OfText(string text, string field)
    {
        string stripped = Whitespace.Strip(text);
        if (!Decimals.TryParse(stripped, out _))
        {
            throw RequestValidationException.Of(
                field, "decimal_parsing", "expected decimal text that a decimal holds exactly");
        }

        return Plain(stripped);
    }

    /// <summary>
    /// Text already in the contract's grammar (or a double's <c>"R"</c> text, which is) written as Python's
    /// <c>format(Decimal(text), "f")</c>: the coefficient's digits without leading zeros, the exponent applied, the
    /// sign kept (also on zero) and a <c>+</c> dropped; a zero with a positive exponent is <c>0</c>.
    /// </summary>
    private static string Plain(string text)
    {
        ReadOnlySpan<char> s = text;
        bool negative = s[0] == '-';
        if (s[0] is '+' or '-')
        {
            s = s[1..];
        }

        long exponent = 0;
        int e = s.IndexOfAny('e', 'E');
        if (e >= 0)
        {
            exponent = long.Parse(s[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            s = s[..e];
        }

        int point = s.IndexOf('.');
        string digits;
        if (point >= 0)
        {
            digits = string.Concat(s[..point], s[(point + 1)..]);
            exponent -= s.Length - point - 1;
        }
        else
        {
            digits = s.ToString();
        }

        string coefficient = digits.TrimStart('0');
        if (coefficient.Length == 0)
        {
            coefficient = "0";
            exponent = Math.Min(exponent, 0);
        }

        // The grammar check bounds the exponent (±1000, and decimal's range), so these lengths are small.
        var plain = new StringBuilder(coefficient.Length + (int)Math.Abs(exponent) + 3);
        if (negative)
        {
            plain.Append('-');
        }

        if (exponent >= 0)
        {
            plain.Append(coefficient).Append('0', (int)exponent);
        }
        else
        {
            int pointAt = coefficient.Length + (int)exponent;
            if (pointAt <= 0)
            {
                plain.Append("0.").Append('0', -pointAt).Append(coefficient);
            }
            else
            {
                plain.Append(coefficient, 0, pointAt).Append('.').Append(coefficient, pointAt, coefficient.Length - pointAt);
            }
        }

        return plain.ToString();
    }
}

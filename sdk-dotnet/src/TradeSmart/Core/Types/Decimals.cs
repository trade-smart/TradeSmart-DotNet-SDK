using System.Globalization;

namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>The contract's decimal (price) grammar, read into <see cref="decimal"/> exactly, and plain decimal text.</summary>
internal static class Decimals
{
    /// <summary>The largest magnitude of the value's exponent (exponent minus fraction digits) accepted.</summary>
    public const int MaxExponent = 1000;

    private const int MaxScale = 28;
    private const int MaxDigits = 29;

    /// <summary>The largest <see cref="decimal"/> coefficient, 2^96 - 1.</summary>
    private static readonly UInt128 MaxCoefficient = (UInt128.One << 96) - 1;

    /// <summary>
    /// Reads <paramref name="text"/> in the contract's grammar: an optional sign, ASCII digits with an optional
    /// fraction (either side of the point may be empty, not both) and an optional exponent of at most 9 digits; the
    /// value's exponent within ±<see cref="MaxExponent"/>. No whitespace (the caller strips it), no <c>_</c>, no
    /// non-ASCII digits, no <c>NaN</c> or <c>Infinity</c>.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> for text outside the grammar and for a value <see cref="decimal"/> cannot hold exactly
    /// (beyond its range, or more significant digits than it keeps): the value is never rounded. Trailing zeros
    /// beyond decimal's 28 fraction digits are dropped (the value is unchanged), and zero is never negative.
    /// </returns>
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        ReadOnlySpan<char> s = text;
        int pos = 0;
        bool negative = false;
        if (s[0] is '+' or '-')
        {
            negative = s[0] == '-';
            pos++;
        }

        int integerStart = pos;
        pos = SkipDigits(s, pos);
        ReadOnlySpan<char> integerDigits = s[integerStart..pos];
        ReadOnlySpan<char> fractionDigits = [];
        if (pos < s.Length && s[pos] == '.')
        {
            int fractionStart = ++pos;
            pos = SkipDigits(s, pos);
            fractionDigits = s[fractionStart..pos];
        }

        if (integerDigits.IsEmpty && fractionDigits.IsEmpty)
        {
            return false;
        }

        long exponent = 0;
        if (pos < s.Length && s[pos] is 'e' or 'E')
        {
            pos++;
            bool negativeExponent = false;
            if (pos < s.Length && s[pos] is '+' or '-')
            {
                negativeExponent = s[pos] == '-';
                pos++;
            }

            int exponentStart = pos;
            pos = SkipDigits(s, pos);
            int exponentLength = pos - exponentStart;
            if (exponentLength is 0 or > 9)
            {
                return false;
            }

            exponent = long.Parse(s[exponentStart..pos], NumberStyles.None, CultureInfo.InvariantCulture);
            if (negativeExponent)
            {
                exponent = -exponent;
            }
        }

        if (pos != s.Length)
        {
            return false;
        }

        long valueExponent = exponent - fractionDigits.Length;
        if (Math.Abs(valueExponent) > MaxExponent)
        {
            return false;
        }

        string digits = string.Concat(integerDigits, fractionDigits);
        return TryBuild(negative, digits, (int)valueExponent, out value);
    }

    /// <summary>
    /// The plain text of <paramref name="value"/>: invariant culture, no exponent, its scale kept (<c>101.10</c>), and
    /// no sign on zero (<c>-0</c> is <c>"0"</c>).
    /// </summary>
    public static string Plain(decimal value)
    {
        if (value == 0m)
        {
            value = decimal.Abs(value);
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static int SkipDigits(ReadOnlySpan<char> s, int pos)
    {
        while (pos < s.Length && char.IsAsciiDigit(s[pos]))
        {
            pos++;
        }

        return pos;
    }

    /// <summary>The decimal <c>digits × 10^exponent</c>, when it is exactly representable.</summary>
    private static bool TryBuild(bool negative, string digits, int exponent, out decimal value)
    {
        value = 0m;
        ReadOnlySpan<char> coefficient = digits.AsSpan().TrimStart('0');
        if (coefficient.IsEmpty)
        {
            // Zero keeps its scale (0.00), within decimal's 28 places, and is never negative.
            value = new decimal(0, 0, 0, isNegative: false, (byte)Math.Clamp(-exponent, 0, MaxScale));
            return true;
        }

        string text = coefficient.ToString();
        if (exponent > 0)
        {
            if (text.Length + exponent > MaxDigits)
            {
                return false;
            }

            text += new string('0', exponent);
            exponent = 0;
        }

        int scale = -exponent;
        // Trailing fraction zeros may go (the value is the same) when decimal cannot hold the text as written.
        while (!Fits(text, scale) && scale > 0 && text[^1] == '0')
        {
            text = text[..^1];
            scale--;
        }

        if (!Fits(text, scale))
        {
            return false;
        }

        var magnitude = UInt128.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        value = new decimal(
            (int)(uint)magnitude,
            (int)(uint)(magnitude >> 32),
            (int)(uint)(magnitude >> 64),
            negative,
            (byte)scale);
        return true;
    }

    private static bool Fits(string digits, int scale) =>
        scale <= MaxScale
        && digits.Length <= MaxDigits
        && (digits.Length < MaxDigits
            || UInt128.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) <= MaxCoefficient);
}

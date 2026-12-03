using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>
/// The response field types of contract §7.1. Each parser takes a wire value as <see cref="JsonReader"/> produces it
/// and returns the typed value, <see langword="null"/> for an absent or blank value, or throws
/// <see cref="FieldParseException"/> (whose message never holds the value).
/// </summary>
/// <remarks>
/// Number-like inputs are <see cref="string"/>, <see cref="JsonNumber"/>, <see cref="decimal"/>, <see cref="long"/>
/// and <see cref="int"/>. A <see cref="bool"/> is always refused, and so is a <see cref="double"/>/<see cref="float"/>:
/// no wire number passes through binary floating point. Nothing here depends on the machine's culture.
/// </remarks>
internal static partial class FieldTypes
{
    /// <summary>IST is a fixed UTC+05:30 (no daylight saving, no time-zone database lookup).</summary>
    public static readonly TimeSpan Ist = new(5, 30, 0);

    /// <summary>The stream "price not set" sentinel (an unsigned 32-bit value / 100): ATO, not a price.</summary>
    private const decimal AtoPrice = 42949672.95m;

    /// <summary>Epoch seconds of 0001-01-01T00:00:00Z and 9999-12-31T23:59:59Z (Python's datetime range).</summary>
    private const long MinEpoch = -62135596800L;

    private const long MaxEpoch = 253402300799L;

    /// <summary>The longest shape reported, in code points (as Python's <c>[:40]</c>).</summary>
    private const int MaxShapeLength = 40;

    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jan"] = 1,
        ["feb"] = 2,
        ["mar"] = 3,
        ["apr"] = 4,
        ["may"] = 5,
        ["jun"] = 6,
        ["jul"] = 7,
        ["aug"] = 8,
        ["sep"] = 9,
        ["oct"] = 10,
        ["nov"] = 11,
        ["dec"] = 12,
    };

    /// <summary>A price, money amount or other decimal: blank is <see langword="null"/>; text outside the grammar,
    /// a bool or a value outside <see cref="decimal"/>'s range fails.</summary>
    public static decimal? Price(object? value) => IsBlank(value) ? null : ToDecimal(value, "price");

    /// <summary>A stream price: as <see cref="Price"/>, and the ATO sentinel <c>42949672.95</c> is <see langword="null"/>.</summary>
    public static decimal? StreamPrice(object? value)
    {
        decimal? price = Price(value);
        return price == AtoPrice ? null : price;
    }

    /// <summary>A volume or open interest: as <see cref="Price"/>.</summary>
    public static decimal? Volume(object? value) => Price(value);

    /// <summary>
    /// A quantity: an integral value (<c>"65.0"</c> is 65; <c>"65.5"</c>, a bool or a value outside <see cref="long"/>
    /// fails); blank is <see langword="null"/>.
    /// </summary>
    public static long? Quantity(object? value)
    {
        switch (value)
        {
            case long whole:
                return whole;
            case int small:
                return small;
        }

        if (IsBlank(value))
        {
            return null;
        }

        decimal number = ToDecimal(value, "quantity");
        if (number != decimal.Truncate(number) || number < long.MinValue || number > long.MaxValue)
        {
            throw new FieldParseException("quantity");
        }

        return (long)number;
    }

    /// <summary>
    /// An id or text: a JSON number keeps its exact text; a string is kept as is (blank included);
    /// <see langword="null"/> is <see langword="null"/>; a bool or a container fails.
    /// </summary>
    public static string? Str(object? value) => value switch
    {
        null => null,
        string text => text,
        JsonNumber number => number.Text,
        decimal number => Decimals.Plain(number),
        long number => number.ToString(CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        _ => throw new FieldParseException("string"),
    };

    /// <summary>
    /// Epoch seconds (text or number; a fraction is truncated toward zero) as an instant at <c>+00:00</c>;
    /// <c>0</c> and blank are <see langword="null"/>; non-numeric text or a time outside the years 1-9999 fails.
    /// </summary>
    public static DateTimeOffset? EpochTime(object? value)
    {
        if (IsBlank(value))
        {
            return null;
        }

        decimal seconds = decimal.Truncate(ToDecimal(value, "epoch time"));
        if (seconds == 0m)
        {
            return null;
        }

        if (seconds < MinEpoch || seconds > MaxEpoch)
        {
            throw new FieldParseException("epoch time");
        }

        return DateTimeOffset.FromUnixTimeSeconds((long)seconds);
    }

    /// <summary>
    /// IST text in one of the five documented formats (<c>HH:MM:SS DD-MM-YYYY</c>, <c>DD-MM-YYYY HH:MM:SS</c>,
    /// <c>DD/MM/YYYY HH:MM:SS</c>, <c>DD-MM-YYYY</c>, <c>DD-Mon-YYYY</c>; ASCII digits; surrounding whitespace ignored)
    /// as an instant at <c>+05:30</c>. Blank, non-string and unrecognised values are <see langword="null"/>; an
    /// unrecognised text's shape (digits as <c>9</c>, at most 40 code points, never the value) goes to
    /// <paramref name="onUnknownShape"/> once per shape, for at most <see cref="UnknownShapes.MaxShapes"/> shapes per
    /// process.
    /// </summary>
    public static DateTimeOffset? IstDateTime(object? value, Action<string> onUnknownShape) =>
        IstDateTime(value, UnknownShapes.Default, onUnknownShape);

    /// <summary>As <see cref="IstDateTime(object?, Action{string})"/>, with the given registry of reported shapes.</summary>
    public static DateTimeOffset? IstDateTime(object? value, UnknownShapes shapes, Action<string> onUnknownShape)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentNullException.ThrowIfNull(onUnknownShape);
        if (value is not string raw)
        {
            return null;
        }

        string text = Whitespace.Strip(raw);
        if (text.Length == 0)
        {
            return null;
        }

        DateTimeOffset? parsed = ParseIst(text);
        if (parsed is null)
        {
            string shape = Shape(text);
            if (shapes.FirstReport(shape))
            {
                onUnknownShape(shape);
            }
        }

        return parsed;
    }

    private static DateTimeOffset? ParseIst(string text)
    {
        Match m = TimeFirst().Match(text);
        if (m.Success)
        {
            return MakeIst(N(m, 6), N(m, 5), N(m, 4), N(m, 1), N(m, 2), N(m, 3));
        }

        m = DateFirst().Match(text);
        if (!m.Success)
        {
            m = SlashDateFirst().Match(text);
        }

        if (m.Success)
        {
            return MakeIst(N(m, 3), N(m, 2), N(m, 1), N(m, 4), N(m, 5), N(m, 6));
        }

        m = DateWithoutTime().Match(text);
        if (m.Success)
        {
            return MakeIst(N(m, 3), N(m, 2), N(m, 1), 0, 0, 0);
        }

        m = MonthName().Match(text);
        if (m.Success && Months.TryGetValue(m.Groups[2].Value, out int month))
        {
            return MakeIst(N(m, 3), month, N(m, 1), 0, 0, 0);
        }

        return null;
    }

    private static int N(Match m, int group) =>
        int.Parse(m.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The IST instant of a wall-clock time (Gregorian), or <see langword="null"/> when it does not exist.</summary>
    private static DateTimeOffset? MakeIst(int year, int month, int day, int hour, int minute, int second)
    {
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, second, Ist);
        }
        catch (ArgumentOutOfRangeException)
        {
            // 0001-01-01 before 05:30 IST is before DateTimeOffset's first UTC instant.
            return null;
        }
    }

    /// <summary>Digits (of any script, as Python's <c>\d</c>) as <c>9</c>, cut to 40 code points.</summary>
    private static string Shape(string text)
    {
        var shape = new StringBuilder(MaxShapeLength);
        int count = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (count++ == MaxShapeLength)
            {
                break;
            }

            if (Rune.IsDigit(rune))
            {
                shape.Append('9');
            }
            else
            {
                shape.Append(rune.ToString());
            }
        }

        return shape.ToString();
    }

    private static bool IsBlank(object? value) => value is null || (value is string text && Whitespace.IsBlank(text));

    /// <summary>A number-like value as a <see cref="decimal"/>; anything else fails as <paramref name="reason"/>.</summary>
    private static decimal ToDecimal(object? value, string reason)
    {
        string text;
        switch (value)
        {
            case decimal number:
                return number;
            case long number:
                return number;
            case int number:
                return number;
            case string s:
                text = Whitespace.Strip(s);
                break;
            case JsonNumber number:
                text = number.Text;
                break;
            default:
                throw new FieldParseException(reason);
        }

        return Decimals.TryParse(text, out decimal result) ? result : throw new FieldParseException(reason);
    }

    // The five documented IST formats, tried in this order; [0-9] is ASCII only.
    [GeneratedRegex(@"\A([0-9]{1,2}):([0-9]{1,2}):([0-9]{1,2}) ([0-9]{1,2})-([0-9]{1,2})-([0-9]{4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimeFirst();

    [GeneratedRegex(@"\A([0-9]{1,2})-([0-9]{1,2})-([0-9]{4}) ([0-9]{1,2}):([0-9]{1,2}):([0-9]{1,2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex DateFirst();

    [GeneratedRegex(@"\A([0-9]{1,2})/([0-9]{1,2})/([0-9]{4}) ([0-9]{1,2}):([0-9]{1,2}):([0-9]{1,2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlashDateFirst();

    [GeneratedRegex(@"\A([0-9]{1,2})-([0-9]{1,2})-([0-9]{4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex DateWithoutTime();

    [GeneratedRegex(@"\A([0-9]{1,2})-([A-Za-z]{3})-([0-9]{4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex MonthName();
}

using System.Globalization;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk;

/// <summary>Price helpers.</summary>
public static class Prices
{
    /// <summary>
    /// Rounds <paramref name="price"/> to the nearest multiple of <paramref name="tickSize"/>. A half-way price rounds
    /// away from zero (<c>-100.025</c> at tick <c>0.05</c> gives <c>-100.05</c>), and the result has the tick's decimal
    /// places, the tick's trailing zeros ignored (<c>100.04</c> at tick <c>0.10</c> gives <c>100.0</c>; at tick
    /// <c>1</c>, <c>1234.5</c> gives <c>1235</c>). A negative price that rounds to zero gives zero.
    /// </summary>
    /// <param name="price">The price.</param>
    /// <param name="tickSize">The tick size, greater than zero.</param>
    /// <returns>The rounded price.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="tickSize"/> is zero or below, or the result is beyond <see cref="decimal"/>'s range; the message
    /// never contains a value.
    /// </exception>
    public static decimal RoundToTick(decimal price, decimal tickSize)
    {
        if (tickSize <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(tickSize), "tickSize must be greater than 0");
        }

        // The tick's places without its trailing zeros (dividing by 1.000... with 28 places normalises the scale).
        int places = (tickSize / 1.0000000000000000000000000000m).Scale;
        decimal rounded;
        try
        {
            decimal ticks = decimal.Round(price / tickSize, 0, MidpointRounding.AwayFromZero);
            rounded = ticks * tickSize;
        }
        catch (OverflowException)
        {
            throw new ArgumentOutOfRangeException(nameof(price), "the rounded price is beyond the range of decimal");
        }

        // ticks × tick has the tick's scale (fewer places only when decimal's 29 digits cannot hold them); round off
        // the tick's trailing zeros (0.10 → one place).
        rounded = decimal.Round(rounded, places, MidpointRounding.ToEven);
        return rounded == 0m ? decimal.Abs(rounded) : rounded;
    }

    /// <summary>
    /// <see cref="RoundToTick(decimal, decimal)"/> for <see cref="double"/> values, each read through its shortest
    /// round-trip text (never its binary expansion), so <c>RoundToTick(1584.45 * 1.001, 0.05)</c> is <c>1586.05</c>.
    /// </summary>
    /// <param name="price">The price.</param>
    /// <param name="tickSize">The tick size, greater than zero.</param>
    /// <returns>The rounded price.</returns>
    /// <exception cref="ArgumentException">Either value is NaN or infinite.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="tickSize"/> is zero or below, or a value or the result is beyond <see cref="decimal"/>'s range.
    /// </exception>
    public static decimal RoundToTick(double price, double tickSize)
    {
        decimal tick = FromDouble(tickSize, nameof(tickSize));
        return RoundToTick(FromDouble(price, nameof(price)), tick);
    }

    /// <summary>
    /// <see cref="RoundToTick(decimal, decimal)"/> for whole numbers, so integer arguments such as
    /// <c>RoundToTick(1234, 5)</c> compile (they would be ambiguous between the decimal and double overloads); each is
    /// converted to <see cref="decimal"/> exactly.
    /// </summary>
    /// <param name="price">The price.</param>
    /// <param name="tickSize">The tick size, greater than zero.</param>
    /// <returns>The rounded price.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tickSize"/> is zero or below.</exception>
    public static decimal RoundToTick(long price, long tickSize) => RoundToTick((decimal)price, (decimal)tickSize);

    /// <summary>
    /// <see cref="RoundToTick(decimal, decimal)"/> for decimal text in the invariant culture (surrounding whitespace
    /// ignored; the contract's decimal grammar: no <c>NaN</c>, <c>Infinity</c>, <c>_</c> separators or non-ASCII
    /// digits).
    /// </summary>
    /// <param name="price">The price as decimal text, such as <c>"100.03"</c>.</param>
    /// <param name="tickSize">The tick size as decimal text, such as <c>"0.05"</c>, greater than zero.</param>
    /// <returns>The rounded price.</returns>
    /// <exception cref="ArgumentNullException">Either text is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Either text is not decimal text that a <see cref="decimal"/> holds exactly; the message never contains the text.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tickSize"/> is zero or below.</exception>
    public static decimal RoundToTick(string price, string tickSize)
    {
        ArgumentNullException.ThrowIfNull(price);
        ArgumentNullException.ThrowIfNull(tickSize);
        decimal tick = FromText(tickSize, nameof(tickSize));
        return RoundToTick(FromText(price, nameof(price)), tick);
    }

    private static decimal FromDouble(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException(name + " must be a finite number", name);
        }

        return Decimals.TryParse(value.ToString("R", CultureInfo.InvariantCulture), out decimal exact)
            ? exact
            : throw new ArgumentOutOfRangeException(name, name + " is beyond the range of decimal");
    }

    private static decimal FromText(string text, string name) =>
        Decimals.TryParse(Whitespace.Strip(text), out decimal value)
            ? value
            : throw new ArgumentException(name + " must be decimal text that a decimal holds exactly", name);

}

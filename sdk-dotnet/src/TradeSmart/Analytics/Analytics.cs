using System.Globalization;
using System.Numerics;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Analytics;

/// <summary>
/// Option-chain analytics (contract §11.1-11.3): the put-call ratio, max pain and the open-interest buildup
/// classification. Static functions only; every value is a <see cref="decimal"/>.
/// </summary>
/// <remarks>
/// The put-call ratio is divided as the Python SDK's decimal context does: 28 significant digits, half-even, and an
/// exact quotient keeps the scale Python gives it, so ratios of 0.1 and above match digit for digit (<c>1 / 3</c> is
/// <c>0.3333333333333333333333333333</c>, <c>4 / 3</c> is <c>1.333333333333333333333333333</c>, <c>1.50 / 1</c> is
/// <c>1.50</c>). A smaller ratio is rounded (half-even) to the 28 decimal places a <see cref="decimal"/> holds, so it
/// keeps fewer significant digits than Python's (<c>1 / 30</c> is <c>0.0333333333333333333333333333</c>, where Python
/// has one more 3).
/// </remarks>
public static class Analytics
{
    /// <summary>The <see cref="BuildupReading.Basis"/> of the <c>BuildupFromSnapshot</c> overloads.</summary>
    private const string SnapshotBasis = "previous_close_and_previous_oi";

    /// <summary>Significant digits of a quotient: the Python SDK's default decimal context.</summary>
    private const int Precision = 28;

    /// <summary>The largest scale a <see cref="decimal"/> holds.</summary>
    private const int MaxScale = 28;

    /// <summary>The largest <see cref="decimal"/> coefficient, 2^96 - 1.</summary>
    private static readonly BigInteger MaxCoefficient = (BigInteger.One << 96) - 1;

    /// <summary>
    /// The put-call ratio (contract §11.1): Σ PE / Σ CE of the rows' open interest (<paramref name="by"/>
    /// <c>"oi"</c>) or volume (<c>"volume"</c>). A missing value counts as zero; only the option types <c>CE</c> and
    /// <c>PE</c>, exactly in upper case, count.
    /// </summary>
    /// <param name="rows">The chain rows.</param>
    /// <param name="by"><c>"oi"</c> (the default) or <c>"volume"</c>, exactly.</param>
    /// <returns>The ratio, or <see langword="null"/> when Σ CE is zero.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or a row is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="by"/> is neither <c>"oi"</c> nor <c>"volume"</c>.</exception>
    /// <exception cref="OverflowException">A sum, or the ratio, is beyond the range of <see cref="decimal"/>.</exception>
    public static decimal? Pcr(IReadOnlyList<ChainRow> rows, string by = "oi")
    {
        bool oi = by == "oi";
        if (!oi && by != "volume")
        {
            throw new ArgumentException(
                "by must be 'oi' or 'volume', not " + (by is null ? "null" : "'" + by + "'"), nameof(by));
        }

        ArgumentNullException.ThrowIfNull(rows);
        decimal puts = 0m;
        decimal calls = 0m;
        foreach (ChainRow row in rows)
        {
            ArgumentNullException.ThrowIfNull(row, nameof(rows));
            decimal amount = (oi ? row.OpenInterest : row.Volume) ?? 0m;
            if (row.OptionType == "PE")
            {
                puts += amount;
            }
            else if (row.OptionType == "CE")
            {
                calls += amount;
            }
        }

        return calls == 0m ? null : Divide(puts, calls);
    }

    /// <summary>
    /// The max pain (contract §11.2): of the distinct strikes of the rows (numerically equal strikes are one
    /// candidate, kept as first seen), the one with the least total payout to option buyers,
    /// Σ CE <c>oi · max(0, s − K)</c> + Σ PE <c>oi · max(0, K − s)</c>, a missing open interest counting as zero (a row
    /// of another option type adds nothing but its strike is a candidate). Ties go to the lowest strike.
    /// </summary>
    /// <param name="rows">The chain rows.</param>
    /// <returns>
    /// The strike and every candidate's payout, or <see langword="null"/> when no row has an open interest (open
    /// interest present but zero everywhere still gives the lowest strike).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or a row is <see langword="null"/>.</exception>
    /// <exception cref="OverflowException">A payout is beyond the range of <see cref="decimal"/>.</exception>
    public static MaxPain? MaxPain(IReadOnlyList<ChainRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (ChainRow row in rows)
        {
            ArgumentNullException.ThrowIfNull(row, nameof(rows));
        }

        if (rows.All(r => r.OpenInterest is null))
        {
            return null;
        }

        var strikes = new SortedSet<decimal>();
        foreach (ChainRow row in rows)
        {
            strikes.Add(row.Strike); // a numerically equal strike already present stays
        }

        var payouts = new Dictionary<decimal, decimal>();
        decimal best = 0m;
        decimal? bestPayout = null;
        foreach (decimal s in strikes)
        {
            // Ascending, so the first minimum is the lowest strike.
            decimal total = 0m;
            foreach (ChainRow row in rows)
            {
                decimal open = row.OpenInterest ?? 0m;
                if (row.OptionType == "CE")
                {
                    total += open * Math.Max(0m, s - row.Strike);
                }
                else if (row.OptionType == "PE")
                {
                    total += open * Math.Max(0m, row.Strike - s);
                }
            }

            payouts[s] = total;
            if (bestPayout is null || total < bestPayout)
            {
                best = s;
                bestPayout = total;
            }
        }

        return new MaxPain(best, payouts);
    }

    /// <summary>
    /// Classifies a price and open-interest move (contract §11.3): price up with OI up is
    /// <see cref="Buildup.LONG_BUILDUP"/>, price up with OI down <see cref="Buildup.SHORT_COVERING"/>, price down with
    /// OI up <see cref="Buildup.SHORT_BUILDUP"/>, price down with OI down <see cref="Buildup.LONG_UNWINDING"/>; a zero or
    /// missing value in either is <see cref="Buildup.NEUTRAL"/>.
    /// </summary>
    /// <param name="priceChange">The price change, or <see langword="null"/>.</param>
    /// <param name="oiChange">The open-interest change, or <see langword="null"/>.</param>
    /// <returns>The buildup state.</returns>
    public static Buildup ClassifyBuildup(decimal? priceChange, decimal? oiChange) =>
        Classify(priceChange is { } p ? Math.Sign(p) : 0, oiChange is { } o ? Math.Sign(o) : 0);

    /// <summary>
    /// Classifies a price and open-interest move given in any number type (contract §11.3, §11.5: integers and floats
    /// too), such as <see cref="double"/> changes from your own maths: the same table as
    /// <see cref="ClassifyBuildup(decimal?, decimal?)"/>, and a NaN or infinite change is <see cref="Buildup.NEUTRAL"/>.
    /// Both changes are of one type (C# infers it from the arguments).
    /// </summary>
    /// <typeparam name="T">
    /// The number type, such as <see cref="double"/>, <see cref="float"/>, <see cref="int"/> or <see cref="long"/>.
    /// </typeparam>
    /// <param name="priceChange">The price change.</param>
    /// <param name="oiChange">The open-interest change.</param>
    /// <returns>The buildup state.</returns>
    public static Buildup ClassifyBuildup<T>(T priceChange, T oiChange)
        where T : struct, INumber<T> =>
        Classify(Sign<T>(priceChange), Sign<T>(oiChange));

    /// <summary>
    /// Classifies a price and open-interest move given as nullable changes of any number type, such as
    /// <see cref="double"/><c>?</c>: as <see cref="ClassifyBuildup{T}(T, T)"/>, and a missing change is
    /// <see cref="Buildup.NEUTRAL"/>. <see cref="decimal"/><c>?</c> arguments bind to
    /// <see cref="ClassifyBuildup(decimal?, decimal?)"/>.
    /// </summary>
    /// <typeparam name="T">
    /// The number type, such as <see cref="double"/>, <see cref="float"/>, <see cref="int"/> or <see cref="long"/>.
    /// </typeparam>
    /// <param name="priceChange">The price change, or <see langword="null"/>.</param>
    /// <param name="oiChange">The open-interest change, or <see langword="null"/>.</param>
    /// <returns>The buildup state.</returns>
    public static Buildup ClassifyBuildup<T>(T? priceChange, T? oiChange)
        where T : struct, INumber<T> =>
        Classify(Sign(priceChange), Sign(oiChange));

    /// <summary>The sign of a finite change; 0 for a missing, zero, NaN or infinite one.</summary>
    private static int Sign<T>(T? change)
        where T : struct, INumber<T> =>
        change is { } value && T.IsFinite(value) ? T.Sign(value) : 0;

    /// <summary>The sign table of §11.3 on the signs of the two changes.</summary>
    private static Buildup Classify(int price, int oi)
    {
        if (price == 0 || oi == 0)
        {
            return Buildup.NEUTRAL;
        }

        if (price > 0)
        {
            return oi > 0 ? Buildup.LONG_BUILDUP : Buildup.SHORT_COVERING;
        }

        return oi > 0 ? Buildup.SHORT_BUILDUP : Buildup.LONG_UNWINDING;
    }

    /// <summary>
    /// Classifies a stream snapshot (contract §11.3, <c>TradeSmartStream.Snapshot</c>): price change <c>lp − c</c>,
    /// open-interest change <c>oi − poi</c>, basis <c>previous_close_and_previous_oi</c>. A value that is absent,
    /// <see langword="null"/>, blank or not a number in the SDK's decimal grammar (surrounding white space ignored;
    /// <c>NaN</c> and <c>Infinity</c> are not numbers) counts as missing, and a change with a missing side, or one
    /// beyond the range of <see cref="decimal"/>, is <see langword="null"/>; other keys are ignored.
    /// </summary>
    /// <param name="snapshot">
    /// The snapshot, text by wire key: the stream's <c>Snapshot(key)</c> as it is (a <see langword="null"/> value in a
    /// caller's own dictionary counts as missing).
    /// </param>
    /// <returns>The reading.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="snapshot"/> is <see langword="null"/> (the stream's <c>Snapshot(key)</c> is until the key's first
    /// tick: skip the reading, or pass an empty dictionary for an all-missing <c>NEUTRAL</c> reading).
    /// </exception>
    public static BuildupReading BuildupFromSnapshot(IReadOnlyDictionary<string, string> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        decimal? priceChange = Difference(Value(snapshot, "lp"), Value(snapshot, "c"));
        decimal? oiChange = Difference(Value(snapshot, "oi"), Value(snapshot, "poi"));
        return new BuildupReading(ClassifyBuildup(priceChange, oiChange), priceChange, oiChange, SnapshotBasis);
    }

    /// <summary>
    /// Classifies a snapshot whose values are numbers or text (contract §11.3, §11.5), such as one built from parsed
    /// JSON: the same reading as <see cref="BuildupFromSnapshot(IReadOnlyDictionary{string, string})"/>. A
    /// <see cref="decimal"/> is used as it is, another number is read from its invariant text (a <see cref="double"/>
    /// from its shortest round-trip text, as Python's <c>str(float)</c>), and text in the SDK's decimal grammar. A
    /// <see cref="bool"/>, <see langword="null"/>, NaN, an infinity or a value beyond the range of
    /// <see cref="decimal"/> counts as missing; other keys are ignored.
    /// </summary>
    /// <param name="snapshot">The snapshot, values by wire key (<c>lp</c>, <c>c</c>, <c>oi</c>, <c>poi</c>).</param>
    /// <returns>The reading.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is <see langword="null"/>.</exception>
    public static BuildupReading BuildupFromSnapshot(IReadOnlyDictionary<string, object?> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        decimal? priceChange = Difference(Value(snapshot, "lp"), Value(snapshot, "c"));
        decimal? oiChange = Difference(Value(snapshot, "oi"), Value(snapshot, "poi"));
        return new BuildupReading(ClassifyBuildup(priceChange, oiChange), priceChange, oiChange, SnapshotBasis);
    }

    /// <summary>A snapshot value as a decimal, or <see langword="null"/> when it is missing or unparseable.</summary>
    private static decimal? Value(IReadOnlyDictionary<string, string> snapshot, string key) =>
        snapshot.TryGetValue(key, out string? text) && text is not null ? Parse(text) : null;

    /// <summary>
    /// A snapshot value as a decimal: a <see cref="decimal"/> as it is, a <see cref="bool"/> or <see langword="null"/>
    /// as missing, anything else from its invariant text.
    /// </summary>
    private static decimal? Value(IReadOnlyDictionary<string, object?> snapshot, string key) =>
        snapshot.TryGetValue(key, out object? value)
            ? value switch
            {
                null or bool => null,
                decimal exact => exact,
                _ => Parse(Convert.ToString(value, CultureInfo.InvariantCulture)),
            }
            : null;

    /// <summary>Text in the SDK's decimal grammar (surrounding white space ignored), else <see langword="null"/>.</summary>
    private static decimal? Parse(string? text) =>
        text is not null && Decimals.TryParse(Whitespace.Strip(text), out decimal value) ? value : null;

    /// <summary><c>a − b</c>, or <see langword="null"/> when either is missing or the difference overflows.</summary>
    private static decimal? Difference(decimal? a, decimal? b)
    {
        if (a is not { } left || b is not { } right)
        {
            return null;
        }

        try
        {
            return left - right;
        }
        catch (OverflowException)
        {
            return null; // beyond decimal's range: unusable, so missing
        }
    }

    /// <summary>
    /// <paramref name="dividend"/> / <paramref name="divisor"/> as Python's <c>Decimal.__truediv__</c> in the default
    /// context (28 digits, half-even): an exact quotient keeps the scale nearest the ideal
    /// <c>scale(divisor) − scale(dividend)</c> rule; an inexact one is rounded once, correctly, to 28 significant
    /// digits (then to <see cref="decimal"/>'s 28 places when it is that small).
    /// </summary>
    private static decimal Divide(decimal dividend, decimal divisor)
    {
        bool negative = (dividend < 0m) != (divisor < 0m);
        (BigInteger p, int dividendExponent) = Split(dividend);
        (BigInteger c, int divisorExponent) = Split(divisor);
        int ideal = dividendExponent - divisorExponent;
        if (p.IsZero)
        {
            return ToDecimal(false, BigInteger.Zero, ideal);
        }

        int shift = Digits(c) - Digits(p) + Precision + 1;
        int exponent = ideal - shift;
        BigInteger remainder;
        BigInteger coefficient = shift >= 0
            ? BigInteger.DivRem(p * BigInteger.Pow(10, shift), c, out remainder)
            : BigInteger.DivRem(p, c * BigInteger.Pow(10, -shift), out remainder);
        if (!remainder.IsZero)
        {
            if (coefficient % 5 == 0)
            {
                coefficient += 1; // a sticky digit: an inexact quotient never rounds as an exact half
            }
        }
        else
        {
            while (exponent < ideal && coefficient % 10 == 0)
            {
                coefficient /= 10;
                exponent++;
            }
        }

        int excess = Digits(coefficient) - Precision;
        if (excess > 0)
        {
            coefficient = RoundHalfEven(coefficient, excess);
            exponent += excess;
            if (Digits(coefficient) > Precision)
            {
                coefficient /= 10; // 99...9 rounded up to 100...0: the dropped digit is a zero
                exponent++;
            }
        }

        return ToDecimal(negative, coefficient, exponent);
    }

    /// <summary>The magnitude of <paramref name="value"/>'s coefficient and its exponent (minus its scale).</summary>
    private static (BigInteger Coefficient, int Exponent) Split(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        _ = decimal.GetBits(value, bits);
        BigInteger magnitude = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        return (magnitude, -value.Scale);
    }

    /// <summary>The number of decimal digits of a non-negative integer (1 for zero, as Python's <c>len(str(n))</c>).</summary>
    private static int Digits(BigInteger value) => value.IsZero ? 1 : value.ToString(CultureInfo.InvariantCulture).Length;

    /// <summary><paramref name="value"/> without its last <paramref name="digits"/> digits, rounded half-even.</summary>
    private static BigInteger RoundHalfEven(BigInteger value, int digits)
    {
        var unit = BigInteger.Pow(10, digits);
        var quotient = BigInteger.DivRem(value, unit, out BigInteger remainder);
        BigInteger twice = remainder * 2;
        if (twice > unit || (twice == unit && !quotient.IsEven))
        {
            quotient += 1;
        }

        return quotient;
    }

    /// <summary>The decimal <c>±coefficient × 10^exponent</c>, rounded half-even to 28 places when smaller.</summary>
    private static decimal ToDecimal(bool negative, BigInteger coefficient, int exponent)
    {
        if (exponent < -MaxScale)
        {
            coefficient = RoundHalfEven(coefficient, -MaxScale - exponent);
            exponent = -MaxScale;
        }

        if (exponent > 0)
        {
            coefficient *= BigInteger.Pow(10, exponent);
            exponent = 0;
        }

        if (coefficient > MaxCoefficient)
        {
            throw new OverflowException("The ratio is beyond the range of decimal.");
        }

        return new decimal(
            (int)(uint)(coefficient & uint.MaxValue),
            (int)(uint)((coefficient >> 32) & uint.MaxValue),
            (int)(uint)(coefficient >> 64),
            negative && !coefficient.IsZero,
            (byte)-exponent);
    }
}

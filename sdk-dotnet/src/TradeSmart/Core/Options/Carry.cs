using System.Globalization;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Options;

/// <summary>
/// The cost-of-carry forward and the year fractions it uses (contract §10.2, §10.3; Python
/// <c>_option_contracts.py</c>): pure functions, no I/O. Expiry instants come from the live option chain's
/// <see cref="ExpiryInstants"/> (the same §10.2 rule). Uses <see cref="double"/>: an input of the Greeks, which take
/// and return doubles.
/// </summary>
internal static class Carry
{
    /// <summary>The seconds of a 365-day year.</summary>
    private const double SecondsPerYear = 365 * 86_400;

    /// <summary>Exchanges whose options are written on the future itself (Black-76 on it, no carry).</summary>
    private static readonly string[] OptionsOnFutures = ["MCX"];

    /// <summary>The forward an option's Black-76 price uses, and whether the future expires with the option.</summary>
    /// <param name="Value">The forward; not finite when the inputs are not (the caller maps that to null).</param>
    /// <param name="SameExpiryFuture">Whether the future's expiry date is the option's.</param>
    internal readonly record struct Forward(double Value, bool SameExpiryFuture);

    /// <summary>The year fraction from <paramref name="start"/> to <paramref name="end"/> on a 365-day basis; negative when <paramref name="end"/> is earlier.</summary>
    /// <param name="start">The start (any offset).</param>
    /// <param name="end">The end (any offset).</param>
    /// <returns>The years.</returns>
    public static double YearsBetween(DateTimeOffset start, DateTimeOffset end) => (end - start).TotalSeconds / SecondsPerYear;

    /// <summary>
    /// A future's price brought to the option's expiry: <c>F · exp(−(r − q)(Tf − To))</c>. A factor that underflows
    /// to 0 gives 0 (so does an exponent of −∞); NaN inputs give NaN; an exponent of +∞ (from an infinite
    /// rate, yield or year count) is refused like an overflowing one; a product that overflows gives an infinity. An
    /// infinite rate or yield with <paramref name="futureYears"/> equal to <paramref name="optionYears"/> makes the
    /// exponent ∞ · 0 = NaN, which is not refused: the result is NaN (the caller maps a non-finite forward to null).
    /// </summary>
    /// <param name="futurePrice">The future's price <c>F</c>.</param>
    /// <param name="rate">The risk-free rate <c>r</c> (annual, continuous).</param>
    /// <param name="futureYears">Years to the future's expiry <c>Tf</c>.</param>
    /// <param name="optionYears">Years to the option's expiry <c>To</c>.</param>
    /// <param name="dividendYield">The index's dividend yield, or the foreign rate of a currency pair, <c>q</c>.</param>
    /// <returns>The forward.</returns>
    /// <exception cref="ArgumentException">
    /// The carry factor overflows a double (an absurd but finite rate or yield, §10.3 "Rate and yield range").
    /// </exception>
    public static double AdjustedForward(double futurePrice, double rate, double futureYears, double optionYears, double dividendYield)
    {
        double factor = Math.Exp(-(rate - dividendYield) * (futureYears - optionYears));
        if (double.IsPositiveInfinity(factor))
        {
            throw new ArgumentException(
                "rate - dividendYield is out of range: exp(-(rate - dividendYield) * (futureYears - optionYears)) overflows"
                + " a float (rate=" + Text(rate) + ", dividendYield=" + Text(dividendYield) + ", futureYears="
                + Text(futureYears) + ", optionYears=" + Text(optionYears) + ")",
                nameof(rate));
        }

        return futurePrice * factor;
    }

    /// <summary>
    /// The Black-76 forward of an option from a future's price: carried to the option's expiry
    /// (<see cref="AdjustedForward"/>) on every exchange except MCX (options on the future itself), and used as is for a
    /// future of the option's own expiry, whatever the dividend yield.
    /// </summary>
    /// <param name="exchange">The exchange code (trimmed, any case).</param>
    /// <param name="optionExpiry">The option's expiry date.</param>
    /// <param name="futureExpiry">The future's expiry date.</param>
    /// <param name="futurePrice">The future's price.</param>
    /// <param name="rate">The risk-free rate.</param>
    /// <param name="dividendYield">The dividend yield (or the foreign rate).</param>
    /// <param name="now">The instant the year fractions start from (read once from the caller's clock).</param>
    /// <param name="expiryTime">The IST time that overrides the exchange close for both expiries, or <see langword="null"/>.</param>
    /// <returns>The forward.</returns>
    /// <exception cref="ArgumentException">As <see cref="AdjustedForward"/> and <see cref="ExpiryInstants.Instant"/>.</exception>
    public static Forward OptionForward(
        string exchange,
        DateOnly optionExpiry,
        DateOnly futureExpiry,
        double futurePrice,
        double rate,
        double dividendYield,
        DateTimeOffset now,
        TimeOnly? expiryTime)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        bool sameExpiry = futureExpiry == optionExpiry;
        if (sameExpiry || OptionsOnFutures.Contains(Whitespace.Strip(exchange).ToUpperInvariant(), StringComparer.Ordinal))
        {
            return new Forward(futurePrice, sameExpiry);
        }

        double optionYears = YearsBetween(now, ExpiryInstants.Instant(exchange, optionExpiry, expiryTime));
        double futureYears = YearsBetween(now, ExpiryInstants.Instant(exchange, futureExpiry, expiryTime));
        return new Forward(AdjustedForward(futurePrice, rate, futureYears, optionYears, dividendYield), SameExpiryFuture: false);
    }

    /// <summary>The shortest round-trip text of <paramref name="value"/>, whatever the machine's culture.</summary>
    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

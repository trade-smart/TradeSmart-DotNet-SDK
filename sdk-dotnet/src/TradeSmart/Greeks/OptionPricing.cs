using System.Globalization;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Greeks;

/// <summary>
/// Option Greeks and implied volatility, estimates computed by the SDK (contract §10.1, §10.5, §10.6, §10.8). Two
/// European models: <b>Black-76</b> on the underlying future's price (the default; the dividend yield does not enter
/// it) and <b>Black-Scholes-Merton</b> on spot with a continuous annual dividend yield.
/// </summary>
/// <remarks>
/// <para>
/// Conventions: <c>years</c> is calendar time in years of 365 days; <c>rate</c> and <c>dividendYield</c> are annual and
/// continuously compounded (<c>0.065</c> = 6.5 %); <see cref="Greeks.Theta"/> is per calendar day,
/// <see cref="Greeks.Vega"/> per 0.01 volatility and <see cref="Greeks.Rho"/> per 0.01 rate. Black-76 rho holds the
/// future price fixed (<c>−years · price</c>).
/// </para>
/// <para>
/// Expiry-day safety: time to expiry is floored at one minute (<see cref="MinYears"/>) inside the formulas
/// (<see cref="Greeks.YearsToExpiry"/> still reports the real value), <c>d1</c> and <c>d2</c> are clamped to
/// [−40, 40], and every non-finite value is <see langword="null"/>: a result never holds NaN or infinity. Every
/// result carries a <see cref="Greeks.Status"/>: <c>ok</c>, <c>near_expiry</c> (under 30 minutes left),
/// <c>expired</c>, <c>no_price</c> or <c>price_at_or_below_intrinsic</c> (which also covers a price above what any
/// volatility up to 500 % gives, typically a stale last price on expiry day; <see cref="Greeks.Iv"/> is
/// <see langword="null"/> in both cases).
/// </para>
/// <para>
/// <c>optionType</c> is <c>CE</c>, <c>CALL</c>, <c>PE</c> or <c>PUT</c> and <c>model</c> <c>black76</c> or <c>bsm</c>,
/// letter case and surrounding white space ignored. An invalid argument is an <see cref="ArgumentException"/> naming
/// the parameter (never carrying a price). These are model estimates; they may differ from other platforms and must
/// not be the sole basis of risk decisions.
/// </para>
/// </remarks>
public static class OptionPricing
{
    /// <summary>The default risk-free rate: 6.5 % a year, continuously compounded.</summary>
    public const double DefaultRate = 0.065;

    /// <summary>
    /// The default dividend yield (annual, continuous): used by Black-Scholes-Merton (and by the carry of
    /// <c>OptionGreeks</c>); the Black-76 formulas ignore it.
    /// </summary>
    public const double DefaultDividendYield = 0.0;

    /// <summary>One minute in years of 365 days: the floor applied to the time to expiry inside the formulas.</summary>
    public const double MinYears = 1.0 / (365 * 24 * 60);

    /// <summary>Thirty minutes in years of 365 days: below this a live result is <c>near_expiry</c>.</summary>
    public const double NearExpiryYears = 30.0 / (365 * 24 * 60);

    private const string Ok = "ok";
    private const string NearExpiry = "near_expiry";
    private const string Expired = "expired";
    private const string NoPrice = "no_price";
    private const string AtOrBelowIntrinsic = "price_at_or_below_intrinsic";
    private const string Black76Model = "black76";
    private const double DaysPerYear = 365.0;
    private const double DClamp = 40.0;
    private const double IvLow = 1e-4;
    private const double IvHigh = 5.0;
    private const double IvPriceTolerance = 1e-8;
    private const int IvMaxIterations = 200;

    /// <summary>
    /// Black-76 price and Greeks for a European option on a future (<paramref name="forward"/> = the future's price).
    /// Delta and gamma are with respect to the future price; rho holds it fixed. <c>years ≤ 0</c> returns the
    /// at-expiry result (<c>expired</c>).
    /// </summary>
    /// <param name="forward">The future's price (positive, finite).</param>
    /// <param name="strike">The strike (positive, finite).</param>
    /// <param name="years">The time to expiry in years of 365 days (finite; may be negative).</param>
    /// <param name="rate">The annual continuously compounded rate (finite).</param>
    /// <param name="volatility">The annual volatility (positive, finite).</param>
    /// <param name="optionType"><c>CE</c>, <c>CALL</c>, <c>PE</c> or <c>PUT</c>.</param>
    /// <returns>The price and Greeks; <see cref="Greeks.Iv"/> is <paramref name="volatility"/>.</returns>
    /// <exception cref="ArgumentException">
    /// An argument is invalid, or <c>exp(−rate · years)</c> overflows a double.
    /// </exception>
    public static Greeks Black76(double forward, double strike, double years, double rate, double volatility, string optionType)
    {
        bool call = IsCall(optionType);
        RequirePositive(nameof(forward), forward);
        RequirePositive(nameof(strike), strike);
        RequireFinite(nameof(years), years);
        RequireFinite(nameof(rate), rate);
        RequirePositive(nameof(volatility), volatility);
        return ModelGreeks(forward, strike, years, rate, volatility, call, 0.0, bsm: false);
    }

    /// <summary>
    /// Black-Scholes-Merton price and Greeks on spot with a continuous <paramref name="dividendYield"/>.
    /// <c>years ≤ 0</c> returns the at-expiry result (<c>expired</c>).
    /// </summary>
    /// <param name="spot">The spot price (positive, finite).</param>
    /// <param name="strike">The strike (positive, finite).</param>
    /// <param name="years">The time to expiry in years of 365 days (finite; may be negative).</param>
    /// <param name="rate">The annual continuously compounded rate (finite).</param>
    /// <param name="volatility">The annual volatility (positive, finite).</param>
    /// <param name="optionType"><c>CE</c>, <c>CALL</c>, <c>PE</c> or <c>PUT</c>.</param>
    /// <param name="dividendYield">The annual continuous dividend yield (finite).</param>
    /// <returns>The price and Greeks; <see cref="Greeks.Iv"/> is <paramref name="volatility"/>.</returns>
    /// <exception cref="ArgumentException">
    /// An argument is invalid, or <c>exp(−rate · years)</c> or <c>exp(−dividendYield · years)</c> overflows a double.
    /// </exception>
    public static Greeks BlackScholes(
        double spot,
        double strike,
        double years,
        double rate,
        double volatility,
        string optionType,
        double dividendYield = DefaultDividendYield)
    {
        bool call = IsCall(optionType);
        RequirePositive(nameof(spot), spot);
        RequirePositive(nameof(strike), strike);
        RequireFinite(nameof(years), years);
        RequireFinite(nameof(rate), rate);
        RequireFinite(nameof(dividendYield), dividendYield);
        RequirePositive(nameof(volatility), volatility);
        return ModelGreeks(spot, strike, years, rate, volatility, call, dividendYield, bsm: true);
    }

    /// <summary>
    /// The volatility (0.01 % to 500 %) that reproduces <paramref name="optionPrice"/> within 1e-8, else
    /// <see langword="null"/> (contract §10.6): also <see langword="null"/> for a non-positive or non-finite price, an
    /// expired option (<c>years ≤ 0</c>), or a price no volatility in range reproduces (at or below intrinsic value, or
    /// above what 500 % gives).
    /// </summary>
    /// <param name="optionPrice">The traded option price.</param>
    /// <param name="underlying">The future's price for <c>black76</c>, the spot for <c>bsm</c> (positive, finite).</param>
    /// <param name="strike">The strike (positive, finite).</param>
    /// <param name="years">The time to expiry in years of 365 days (finite).</param>
    /// <param name="rate">The annual continuously compounded rate (finite).</param>
    /// <param name="optionType"><c>CE</c>, <c>CALL</c>, <c>PE</c> or <c>PUT</c>.</param>
    /// <param name="model"><c>black76</c> (the default) or <c>bsm</c>.</param>
    /// <param name="dividendYield">The annual continuous dividend yield, used by <c>bsm</c> (finite).</param>
    /// <returns>The implied volatility, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentException">An argument is invalid, or a discount factor overflows a double.</exception>
    public static double? ImpliedVolatility(
        double optionPrice,
        double underlying,
        double strike,
        double years,
        double rate,
        string optionType,
        string model = Black76Model,
        double dividendYield = DefaultDividendYield)
    {
        bool call = IsCall(optionType);
        bool bsm = IsBsm(model);
        RequirePositive(nameof(underlying), underlying);
        RequirePositive(nameof(strike), strike);
        RequireFinite(nameof(years), years);
        RequireFinite(nameof(rate), rate);
        RequireFinite(nameof(dividendYield), dividendYield);
        return Solve(optionPrice, underlying, strike, years, rate, call, dividendYield, bsm);
    }

    /// <summary>
    /// The implied volatility and Greeks of a traded option price, with the expiry-day rules (contract §10.5), in this
    /// order: no (or a non-finite or non-positive) underlying price is <c>no_price</c> with every value
    /// <see langword="null"/>; <c>years ≤ 0</c> is <c>expired</c> (the intrinsic value, at-expiry Greeks); no (or a
    /// non-finite or non-positive) option price is <c>no_price</c>; a price at or below the model's discounted
    /// intrinsic value plus half a tick, or one no volatility reproduces, is <c>price_at_or_below_intrinsic</c>
    /// (<see cref="Greeks.Iv"/> <see langword="null"/>, at-expiry Greeks); otherwise <c>near_expiry</c> (under 30
    /// minutes) or <c>ok</c>, with the Greeks at the solved volatility and the traded price.
    /// </summary>
    /// <param name="optionPrice">The traded option price, or <see langword="null"/>.</param>
    /// <param name="underlying">
    /// The future's price for <c>black76</c>, the spot for <c>bsm</c>, or <see langword="null"/>.
    /// </param>
    /// <param name="strike">The strike (positive, finite).</param>
    /// <param name="years">The time to expiry in years of 365 days (finite).</param>
    /// <param name="rate">The annual continuously compounded rate (finite).</param>
    /// <param name="optionType"><c>CE</c>, <c>CALL</c>, <c>PE</c> or <c>PUT</c>.</param>
    /// <param name="model"><c>black76</c> (the default) or <c>bsm</c>.</param>
    /// <param name="dividendYield">The annual continuous dividend yield, used by <c>bsm</c> (finite).</param>
    /// <param name="tickSize">The option's tick size (finite; 0 if unknown, a negative one counts as 0).</param>
    /// <returns>The Greeks with their status.</returns>
    /// <exception cref="ArgumentException">An argument is invalid, or a discount factor overflows a double.</exception>
    public static Greeks GreeksFromPrice(
        double? optionPrice,
        double? underlying,
        double strike,
        double years,
        double rate,
        string optionType,
        string model = Black76Model,
        double dividendYield = DefaultDividendYield,
        double tickSize = 0.0)
    {
        bool call = IsCall(optionType);
        bool bsm = IsBsm(model);
        RequirePositive(nameof(strike), strike);
        RequireFinite(nameof(years), years);
        RequireFinite(nameof(rate), rate);
        RequireFinite(nameof(dividendYield), dividendYield);
        RequireFinite(nameof(tickSize), tickSize);

        if (underlying is not { } u || !(double.IsFinite(u) && u > 0))
        {
            return NoPriceResult(years);
        }

        if (years <= 0)
        {
            return ExpiredResult(u, strike, call, years);
        }

        if (optionPrice is not { } price || !(double.IsFinite(price) && price > 0))
        {
            return NoPriceResult(years);
        }

        double t = Math.Max(years, MinYears);
        double discK = Discount(nameof(rate), rate, t);
        double discU = bsm ? Discount(nameof(dividendYield), dividendYield, t) : discK;
        double forwardValue = (u * discU) - (strike * discK);
        double intrinsic = call ? Math.Max(forwardValue, 0.0) : Math.Max(-forwardValue, 0.0);

        double? iv = null;
        if (price > intrinsic + (Math.Max(tickSize, 0.0) / 2.0))
        {
            iv = Solve(price, u, strike, years, rate, call, dividendYield, bsm);
        }

        if (iv is not { } volatility)
        {
            return AtExpiry(u, strike, call, years, price, AtOrBelowIntrinsic);
        }

        Greeks result = ModelGreeks(u, strike, years, rate, volatility, call, dividendYield, bsm);
        return new Greeks(price, result.Iv, result.Delta, result.Gamma, result.Theta, result.Vega, result.Rho, result.Status, years);
    }

    // ---- checks ----

    /// <summary>A <see langword="null"/> option type is refused like any other invalid value.</summary>
    private static bool IsCall(string? optionType) =>
        (optionType is null ? "" : Whitespace.Strip(optionType).ToUpperInvariant()) switch
        {
            "CE" or "CALL" => true,
            "PE" or "PUT" => false,
            _ => throw new ArgumentException("optionType must be 'CE'/'CALL' or 'PE'/'PUT'", nameof(optionType)),
        };

    /// <summary>A <see langword="null"/> model is refused like any other invalid value.</summary>
    private static bool IsBsm(string? model) =>
        (model is null ? "" : Whitespace.Strip(model).ToLowerInvariant()) switch
        {
            "bsm" => true,
            Black76Model => false,
            _ => throw new ArgumentException("model must be 'black76' or 'bsm'", nameof(model)),
        };

    /// <summary>A price-like argument: the message names it but never carries its value.</summary>
    private static void RequirePositive(string name, double value)
    {
        if (!(double.IsFinite(value) && value > 0))
        {
            throw new ArgumentException(name + " must be a positive finite number", name);
        }
    }

    private static void RequireFinite(string name, double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException(name + " must be a finite number, got " + Text(value), name);
        }
    }

    /// <summary>
    /// <c>exp(−value · years)</c>; a factor too large for a double (an absurd but finite rate or yield) is an
    /// <see cref="ArgumentException"/> (contract §10.3). One that underflows to 0 is kept.
    /// </summary>
    private static double Discount(string name, double value, double years)
    {
        double factor = Math.Exp(-value * years);
        if (double.IsPositiveInfinity(factor))
        {
            throw new ArgumentException(
                name + " is out of range: exp(-" + name + " * years) overflows a float (" + name + "=" + Text(value)
                + ", years=" + Text(years) + ")",
                name);
        }

        return factor;
    }

    /// <summary>The shortest round-trip text of <paramref name="value"/>, whatever the machine's culture.</summary>
    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    // ---- results ----

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    private static string LiveStatus(double years) => years < NearExpiryYears ? NearExpiry : Ok;

    private static Greeks NoPriceResult(double years) => new(null, null, null, null, null, null, null, NoPrice, years);

    /// <summary>At-expiry values: delta 1/0 (call) or 0/−1 (put) by moneyness, ±0.5 at the money.</summary>
    private static Greeks AtExpiry(double underlying, double strike, bool call, double years, double price, string status)
    {
        double delta = underlying > strike ? (call ? 1.0 : 0.0)
            : underlying < strike ? (call ? 0.0 : -1.0)
            : (call ? 0.5 : -0.5);
        return new Greeks(Finite(price), null, delta, 0.0, 0.0, 0.0, 0.0, status, years);
    }

    private static Greeks ExpiredResult(double underlying, double strike, bool call, double years)
    {
        double intrinsic = call ? Math.Max(underlying - strike, 0.0) : Math.Max(strike - underlying, 0.0);
        return AtExpiry(underlying, strike, call, years, intrinsic, Expired);
    }

    private static Greeks ModelGreeks(
        double underlying, double strike, double years, double rate, double vol, bool call, double q, bool bsm)
    {
        if (years <= 0)
        {
            return ExpiredResult(underlying, strike, call, years);
        }

        double t = Math.Max(years, MinYears);
        Valuation v = Value(underlying, strike, t, rate, vol, call, q, bsm);
        return new Greeks(
            Finite(v.Price),
            Finite(vol),
            Finite(v.Delta),
            Finite(v.Gamma),
            Finite(v.Theta / DaysPerYear),
            Finite(v.Vega * 0.01),
            Finite(v.Rho * 0.01),
            LiveStatus(years),
            years);
    }

    // ---- core maths ----

    /// <summary>Price, delta, gamma, annual theta, raw vega (per 1.00) and raw rho (per 1.00).</summary>
    private readonly record struct Valuation(double Price, double Delta, double Gamma, double Theta, double Vega, double Rho);

    /// <summary>
    /// The model at the already floored <paramref name="t"/> &gt; 0. Black-76 is BSM with the carry equal to zero (the
    /// underlying is discounted at <paramref name="rate"/>) and rho holding the future fixed. Should <c>σ√t</c>
    /// underflow to 0, <c>d1</c> takes its limit (±40, or 0) and, if <c>U·σ√t</c> is 0, gamma is NaN (reported as
    /// <see langword="null"/>): never a division error.
    /// </summary>
    private static Valuation Value(
        double underlying, double strike, double t, double rate, double vol, bool call, double q, bool bsm)
    {
        double sqrtT = Math.Sqrt(t);
        double sigT = vol * sqrtT;
        double discK = Discount(nameof(rate), rate, t);
        double yieldRate = bsm ? q : rate;
        double discU = bsm ? Discount("dividendYield", q, t) : discK;
        double drift = Math.Log(underlying / strike) + ((rate - yieldRate + (0.5 * vol * vol)) * t);
        double limit = drift != 0 ? SignClamp(drift) : 0.0;
        double d1 = sigT > 0 ? Clamp(drift / sigT) : limit;
        double d2 = Clamp(d1 - sigT);
        double pdfD1 = NormalLaw.Pdf(d1);
        double uDisc = underlying * discU;
        double kDisc = strike * discK;
        double decay = -uDisc * pdfD1 * vol / (2.0 * sqrtT);
        double price;
        double delta;
        double theta;
        double rho;
        if (call)
        {
            double nd1 = NormalLaw.Cdf(d1);
            double nd2 = NormalLaw.Cdf(d2);
            price = (uDisc * nd1) - (kDisc * nd2);
            delta = discU * nd1;
            theta = decay - (rate * kDisc * nd2) + (yieldRate * uDisc * nd1);
            rho = kDisc * t * nd2;
        }
        else
        {
            double nmd1 = NormalLaw.Cdf(-d1);
            double nmd2 = NormalLaw.Cdf(-d2);
            price = (kDisc * nmd2) - (uDisc * nmd1);
            delta = -discU * nmd1;
            theta = decay + (rate * kDisc * nmd2) - (yieldRate * uDisc * nmd1);
            rho = -kDisc * t * nmd2;
        }

        if (!bsm)
        {
            rho = -t * price;
        }

        price = Math.Max(price, 0.0);
        double gammaDenominator = underlying * sigT;
        double gamma = gammaDenominator > 0 ? discU * pdfD1 / gammaDenominator : double.NaN;
        double vega = uDisc * pdfD1 * sqrtT;
        return new Valuation(price, delta, gamma, theta, vega, rho);
    }

    /// <summary>Python's <c>max(-40, min(40, d))</c>: a NaN <paramref name="d"/> becomes +40.</summary>
    private static double Clamp(double d)
    {
        double upper = d < DClamp ? d : DClamp;
        return upper > -DClamp ? upper : -DClamp;
    }

    /// <summary>Python's <c>copysign(40, x)</c>: the sign bit decides, a NaN included.</summary>
    private static double SignClamp(double x) => BitConverter.DoubleToInt64Bits(x) < 0 ? -DClamp : DClamp;

    // ---- the solver ----

    private static double? Solve(
        double price, double underlying, double strike, double years, double rate, bool call, double q, bool bsm)
    {
        if (!(double.IsFinite(price) && price > 0) || years <= 0)
        {
            return null;
        }

        double t = Math.Max(years, MinYears);
        double? sigma = SolveIv(price, vol => Value(underlying, strike, t, rate, vol, call, q, bsm));
        return sigma is { } s ? Finite(s) : null;
    }

    /// <summary>
    /// Bracketed Newton with a bisection fallback on [1e-4, 5.0] (contract §10.6); the price increases with
    /// volatility.
    /// </summary>
    private static double? SolveIv(double target, Func<double, Valuation> model)
    {
        double lo = IvLow;
        double hi = IvHigh;
        double fLo = model(lo).Price - target;
        if (fLo > IvPriceTolerance)
        {
            return null; // below the cheapest price any volatility in range gives
        }

        if (Math.Abs(fLo) <= IvPriceTolerance)
        {
            return lo;
        }

        double fHi = model(hi).Price - target;
        if (fHi < -IvPriceTolerance)
        {
            return null; // above the dearest price any volatility in range gives
        }

        if (Math.Abs(fHi) <= IvPriceTolerance)
        {
            return hi;
        }

        double sigma = 0.3;
        for (int i = 0; i < IvMaxIterations; i++)
        {
            Valuation v = model(sigma);
            double diff = v.Price - target;
            if (diff > 0)
            {
                hi = sigma;
            }
            else
            {
                lo = sigma;
            }

            double newton = v.Vega > 0 ? sigma - (diff / v.Vega) : double.NaN;
            bool converged = Math.Abs(diff) <= IvPriceTolerance;
            bool inside = lo < newton && newton < hi;
            if (converged && !inside)
            {
                return sigma;
            }

            if (inside)
            {
                if (converged)
                {
                    // One polishing Newton step, kept only if it still re-prices within tolerance.
                    double polished = model(newton).Price - target;
                    return Math.Abs(polished) <= IvPriceTolerance ? newton : sigma;
                }

                sigma = newton;
            }
            else
            {
                sigma = 0.5 * (lo + hi);
            }

            if (hi - lo <= 1e-15 * hi)
            {
                break;
            }
        }

        double last = model(sigma).Price - target;
        return Math.Abs(last) <= IvPriceTolerance ? sigma : null;
    }
}

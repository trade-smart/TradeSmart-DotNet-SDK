using System.Globalization;
using TradeSmartOnline.Sdk.Greeks;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// <see cref="OptionPricing"/> at the edges (contract §10.1, §10.3, §10.5): years of a few
/// seconds or <c>1e-9</c>, a strike <c>1e-6</c> or <c>1e6</c> times the underlying, volatility <c>4.999</c>, rate
/// <c>±1e300</c>. Every field is a finite number or <see langword="null"/>, never NaN or infinity, and nothing throws
/// except <see cref="ArgumentException"/>, which names the parameter and never carries a price.
/// </summary>
public sealed class GreeksEdgesTests
{
    private const double U = 100.0;
    private const double Second = 1.0 / (365 * 86_400);
    private static readonly double[] Years =
        [Second, 5 * Second, 1e-9, OptionPricing.MinYears, OptionPricing.NearExpiryYears, 0.25, 1e6, 0];
    private static readonly double[] Strikes = [U * 1e-6, U, U * 1e6];
    private static readonly double[] Vols = [double.Epsilon, 1e-310, 1e-300, 1e-4, 0.2, 4.999];
    private static readonly double[] Rates = [0.065, 0.0, -0.5, 1e300, -1e300];
    private static readonly double[] Yields = [0.0, 0.5, 1e300, -1e300];
    private static readonly double[] Ticks = [0.05, 0.0, -0.05];
    private static readonly string[] Types = ["CE", "PE"];
    private static readonly double?[] Prices =
        [null, double.NaN, double.PositiveInfinity, -1.0, 1e-300, 1e-6, 0.05, 5.0, 99.0, 1e6, 1e300];
    private static readonly string[] Statuses = ["ok", "near_expiry", "expired", "no_price", "price_at_or_below_intrinsic"];

    /// <summary>What a grid run saw: calls made, refusals, and the problems found.</summary>
    private sealed class Tally
    {
        public int Calls { get; private set; }

        public int Refused { get; private set; }

        /// <summary>The parameter names of the refusals seen.</summary>
        public HashSet<string?> RefusedParameters { get; } = [];

        public List<string> Problems { get; } = [];

        /// <summary>Runs <paramref name="call"/>; only an <see cref="ArgumentException"/> may escape, and only when allowed.</summary>
        public Greeks.Greeks? Run(string what, bool mayRefuse, Func<Greeks.Greeks> call)
        {
            Calls++;
            try
            {
                Greeks.Greeks g = call();
                Check(what, g);
                return g;
            }
            catch (ArgumentException e)
            {
                Refused++;
                RefusedParameters.Add(e.ParamName);
                if (!mayRefuse)
                {
                    Problems.Add(what + ": refused " + e.Message);
                }
            }
#pragma warning disable CA1031 // the grid records any other exception as a problem
            catch (Exception e)
#pragma warning restore CA1031
            {
                Problems.Add(what + ": threw " + e);
            }

            return null;
        }

        private void Check(string what, Greeks.Greeks g)
        {
            double?[] values = [g.Price, g.Iv, g.Delta, g.Gamma, g.Theta, g.Vega, g.Rho];
            if (values.Any(v => v is not null && !double.IsFinite(v.Value)))
            {
                Problems.Add(what + ": non-finite value in " + g);
            }

            if (!double.IsFinite(g.YearsToExpiry))
            {
                Problems.Add(what + ": non-finite YearsToExpiry in " + g);
            }

            if (!Statuses.Contains(g.Status))
            {
                Problems.Add(what + ": unknown status " + g.Status);
            }
        }
    }

    [Fact]
    public void TheModelsGiveOnlyFiniteOrNullValuesAcrossTheEdgeGrid()
    {
        var tally = new Tally();
        foreach (double years in Years)
        {
            foreach (double strike in Strikes)
            {
                foreach (double vol in Vols)
                {
                    foreach (double rate in Rates)
                    {
                        foreach (string type in Types)
                        {
                            // Only a rate whose discount factor overflows (§10.3) may be refused.
                            bool mayRefuse = Overflows(rate, years);
                            string what = Text($"black76 {type} K={strike} t={years} v={vol} r={rate}");
                            tally.Run(what, mayRefuse, () => OptionPricing.Black76(U, strike, years, rate, vol, type));
                            foreach (double q in Yields)
                            {
                                tally.Run(
                                    Text($"bsm q={q} ") + what,
                                    mayRefuse || Overflows(q, years),
                                    () => OptionPricing.BlackScholes(U, strike, years, rate, vol, type, q));
                            }
                        }
                    }
                }
            }
        }

        Assert.Empty(tally.Problems);
        Assert.True(tally.Calls - tally.Refused > 1000, "calls that returned: " + (tally.Calls - tally.Refused));
        Assert.Contains("rate", tally.RefusedParameters);
        Assert.Contains("dividendYield", tally.RefusedParameters);
    }

    [Fact]
    public void ImpliedVolatilityAndGreeksFromPriceAreFiniteOrNullAcrossTheEdgeGrid()
    {
        var tally = new Tally();
        var ivProblems = new List<string>();
        foreach (double years in Years)
        {
            foreach (double strike in Strikes)
            {
                foreach (double rate in Rates)
                {
                    foreach (string model in new[] { "black76", "bsm" })
                    {
                        foreach (string type in Types)
                        {
                            foreach (double q in Yields)
                            {
                                foreach (double? price in Prices)
                                {
                                    // Black-76 ignores the dividend yield; BSM discounts the spot at it (§10.3).
                                    bool mayRefuse = Overflows(rate, years) || (model == "bsm" && Overflows(q, years));
                                    string what = Text($"{model} {type} K={strike} t={years} r={rate} q={q} p={price}");
                                    foreach (double tick in Ticks)
                                    {
                                        Greeks.Greeks? g = tally.Run(
                                            Text($"{what} tick={tick}"),
                                            mayRefuse,
                                            () => OptionPricing.GreeksFromPrice(price, U, strike, years, rate, type, model, q, tick));
                                        if (g is { Status: "no_price" } && g.Price is not null)
                                        {
                                            ivProblems.Add(Text($"{what} tick={tick}") + ": no_price with a price");
                                        }
                                    }

                                    if (price is null)
                                    {
                                        continue;
                                    }

                                    try
                                    {
                                        double? iv = OptionPricing.ImpliedVolatility(price.Value, U, strike, years, rate, type, model, q);
                                        if (iv is not null && !(iv >= 1e-4 && iv <= 5.0))
                                        {
                                            ivProblems.Add(what + ": iv out of the bracket " + iv);
                                        }
                                    }
                                    catch (ArgumentException) when (mayRefuse)
                                    {
                                    }
                                    catch (ArgumentException e)
                                    {
                                        ivProblems.Add(what + ": iv refused " + e.Message);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        Assert.Empty(tally.Problems);
        Assert.Empty(ivProblems);

        // Both discount-factor refusals of GreeksFromPrice are reached by the grid (rate, and BSM's dividend yield).
        Assert.Contains("rate", tally.RefusedParameters);
        Assert.Contains("dividendYield", tally.RefusedParameters);
    }

    [Fact]
    public void AMissingOrNonFiniteUnderlyingIsNoPriceWithEveryValueNull()
    {
        foreach (double? underlying in new double?[] { null, double.NaN, -1.0, 0.0, double.PositiveInfinity })
        {
            Greeks.Greeks g = OptionPricing.GreeksFromPrice(5.0, underlying, 100.0, 0.25, 0.065, "CE");
            Assert.Equal(new Greeks.Greeks(null, null, null, null, null, null, null, "no_price", 0.25), g);
        }
    }

    [Fact]
    public void AMissingOrNonPositiveOptionPriceIsNoPriceButAnExpiredOneIsExpired()
    {
        foreach (double? price in new double?[] { null, double.NaN, double.NegativeInfinity, -1.0, 0.0 })
        {
            Assert.Equal("no_price", OptionPricing.GreeksFromPrice(price, 100.0, 100.0, 0.25, 0.065, "PE").Status);
            Greeks.Greeks expired = OptionPricing.GreeksFromPrice(price, 95.0, 100.0, 0.0, 0.065, "PE");
            Assert.Equal(new Greeks.Greeks(5.0, null, -1.0, 0.0, 0.0, 0.0, 0.0, "expired", 0.0), expired);
        }
    }

    [Fact]
    public void APriceAboveWhatAnyVolatilityGivesHasNoIvButAtExpiryGreeks()
    {
        Greeks.Greeks g = OptionPricing.GreeksFromPrice(99.0, 100.0, 100.0, 0.01, 0.065, "CE");

        Assert.Equal("price_at_or_below_intrinsic", g.Status);
        Assert.Null(g.Iv);
        Assert.Equal(99.0, g.Price);
        Assert.Equal(0.5, g.Delta);
        Assert.Null(OptionPricing.ImpliedVolatility(99.0, 100.0, 100.0, 0.01, 0.065, "CE"));
    }

    [Fact]
    public void ImpliedVolatilityOfANonPositivePriceOrAnExpiredOptionIsNull()
    {
        Assert.Null(OptionPricing.ImpliedVolatility(0.0, 100.0, 100.0, 0.25, 0.065, "CE"));
        Assert.Null(OptionPricing.ImpliedVolatility(double.NaN, 100.0, 100.0, 0.25, 0.065, "CE"));
        Assert.Null(OptionPricing.ImpliedVolatility(double.PositiveInfinity, 100.0, 100.0, 0.25, 0.065, "CE"));
        Assert.Null(OptionPricing.ImpliedVolatility(5.0, 100.0, 100.0, 0.0, 0.065, "CE"));
        Assert.Null(OptionPricing.ImpliedVolatility(5.0, 100.0, 100.0, -1.0, -1e300, "CE"));
    }

    [Fact]
    public void InvalidArgumentsNameTheParameterAndNeverCarryAPrice()
    {
        AssertRefused(() => OptionPricing.Black76(100.0, -7.77, 0.25, 0.065, 0.2, "CE"), "strike", "7.77");
        AssertRefused(() => OptionPricing.Black76(-123.45, 100.0, 0.25, 0.065, 0.2, "CE"), "forward", "123.45");
        AssertRefused(() => OptionPricing.BlackScholes(-123.45, 100.0, 0.25, 0.065, 0.2, "CE"), "spot", "123.45");
        AssertRefused(() => OptionPricing.ImpliedVolatility(5.0, -123.45, 100.0, 0.25, 0.065, "CE"), "underlying", "123.45");
        AssertRefused(() => OptionPricing.GreeksFromPrice(5.0, 100.0, -123.45, 0.25, 0.065, "CE"), "strike", "123.45");
        AssertRefused(() => OptionPricing.Black76(100.0, 100.0, 0.25, 0.065, 0.0, "CE"), "volatility", null);
        AssertRefused(() => OptionPricing.Black76(100.0, 100.0, 0.25, 0.065, double.NaN, "CE"), "volatility", null);
        AssertRefused(() => OptionPricing.Black76(100.0, 100.0, double.NaN, 0.065, 0.2, "CE"), "years", null);
        AssertRefused(() => OptionPricing.Black76(100.0, 100.0, 0.25, double.PositiveInfinity, 0.2, "CE"), "rate", null);
        AssertRefused(() => OptionPricing.BlackScholes(100.0, 100.0, 0.25, 0.065, 0.2, "CE", double.NaN), "dividendYield", null);
        AssertRefused(() => OptionPricing.ImpliedVolatility(5.0, 100.0, 100.0, 0.25, 0.065, "CE", "black76", double.NaN), "dividendYield", null);
        AssertRefused(() => OptionPricing.Black76(100.0, 100.0, 0.25, 0.065, 0.2, "XX"), "optionType", null);
        AssertRefused(() => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, 0.25, 0.065, "CE", "heston"), "model", null);
        AssertRefused(() => OptionPricing.ImpliedVolatility(5.0, 100.0, 100.0, 0.25, 0.065, "CE", "heston"), "model", null);
        AssertRefused(
            () => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, 0.25, 0.065, "CE", "bsm", 0, double.PositiveInfinity),
            "tickSize",
            null);
        AssertRefused(
            () => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, double.NegativeInfinity, 0.065, "CE"), "years", null);
        AssertRefused(() => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, 0.25, double.NaN, "CE"), "rate", null);
        AssertRefused(
            () => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, 0.25, 0.065, "CE", "bsm", double.NaN), "dividendYield", null);
    }

    [Fact]
    public void TheOptionTypeIsCheckedBeforeAMissingUnderlying() =>
        AssertRefused(() => OptionPricing.GreeksFromPrice(5.0, null, 100.0, 0.25, 0.065, "XX"), "optionType", null);

    [Fact]
    public void AnOverflowingDiscountFactorIsRefusedWithTheContractMessage()
    {
        AssertMessage(
            () => OptionPricing.Black76(100.0, 100.0, 0.25, -1e6, 0.2, "CE"),
            "rate",
            "rate is out of range: exp(-rate * years) overflows a float (rate=-1000000, years=0.25)");
        AssertMessage(
            () => OptionPricing.BlackScholes(100.0, 100.0, 0.25, 0.065, 0.2, "CE", -1e6),
            "dividendYield",
            "dividendYield is out of range: exp(-dividendYield * years) overflows a float (dividendYield=-1000000, years=0.25)");
        AssertMessage(
            () => OptionPricing.Black76(100.0, 100.0, 0.25, -1e23, 0.2, "CE"),
            "rate",
            "rate is out of range: exp(-rate * years) overflows a float (rate=-1E+23, years=0.25)");

        // The floored time is the one printed; an expired option never computes the factor.
        AssertMessage(
            () => OptionPricing.Black76(100.0, 100.0, 1e-12, -1e300, 0.2, "PE"),
            "rate",
            "rate is out of range: exp(-rate * years) overflows a float (rate=-1E+300, years=1.902587519025875E-06)");
        Assert.Equal("expired", OptionPricing.Black76(100.0, 90.0, -0.01, -1e300, 0.2, "CE").Status);
        Assert.Equal("expired", OptionPricing.GreeksFromPrice(3.0, 100.0, 90.0, -0.01, -1e300, "CE").Status);
        AssertMessage(
            () => OptionPricing.GreeksFromPrice(3.0, 100.0, 100.0, 0.25, -1e6, "CE"),
            "rate",
            "rate is out of range: exp(-rate * years) overflows a float (rate=-1000000, years=0.25)");
        AssertMessage(
            () => OptionPricing.ImpliedVolatility(3.0, 100.0, 100.0, 0.25, 0.065, "CE", "bsm", -1e6),
            "dividendYield",
            "dividendYield is out of range: exp(-dividendYield * years) overflows a float (dividendYield=-1000000, years=0.25)");
    }

    [Fact]
    public void AnUnderflowingDiscountFactorIsNotAnError()
    {
        Greeks.Greeks g = OptionPricing.BlackScholes(100.0, 100.0, 0.25, 1e300, 0.2, "CE", 1e300);

        Assert.Equal("ok", g.Status);
        Assert.Equal(0.0, g.Price);
    }

    [Fact]
    public void ANullOptionTypeOrModelIsRefusedLikeAnyOtherInvalidValue()
    {
        AssertRefused(() => OptionPricing.Black76(100.0, 100.0, 0.25, 0.065, 0.2, null!), "optionType", null);
        AssertRefused(() => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, 0.25, 0.065, null!), "optionType", null);
        AssertRefused(() => OptionPricing.ImpliedVolatility(5.0, 100.0, 100.0, 0.25, 0.065, "CE", null!, 0.0), "model", null);
        AssertRefused(() => OptionPricing.GreeksFromPrice(5.0, 100.0, 100.0, 0.25, 0.065, "PE", null!, 0.0, 0.0), "model", null);
    }

    [Fact]
    public void OptionTypeAndModelIgnoreLetterCaseAndSurroundingWhiteSpace()
    {
        Greeks.Greeks call = OptionPricing.Black76(100.0, 95.0, 0.25, 0.065, 0.2, "CE");
        Assert.Equal(call, OptionPricing.Black76(100.0, 95.0, 0.25, 0.065, 0.2, " ce "));
        Assert.Equal(call, OptionPricing.Black76(100.0, 95.0, 0.25, 0.065, 0.2, "Call"));
        Greeks.Greeks put = OptionPricing.Black76(100.0, 95.0, 0.25, 0.065, 0.2, "PE");
        Assert.Equal(put, OptionPricing.Black76(100.0, 95.0, 0.25, 0.065, 0.2, "\tput"));
        Greeks.Greeks bsm = OptionPricing.GreeksFromPrice(7.0, 100.0, 95.0, 0.25, 0.065, "CE", "bsm", 0, 0);
        Assert.Equal(bsm, OptionPricing.GreeksFromPrice(7.0, 100.0, 95.0, 0.25, 0.065, "CE", " BSM ", 0, 0));
        Assert.Equal(
            OptionPricing.GreeksFromPrice(7.0, 100.0, 95.0, 0.25, 0.065, "CE"),
            OptionPricing.GreeksFromPrice(7.0, 100.0, 95.0, 0.25, 0.065, "CE", "Black76", 0, 0));

        // White space as Python's str.strip() has it, including U+0085, U+00A0, U+2007 and U+202F.
        Assert.Equal(put, OptionPricing.Black76(100.0, 95.0, 0.25, 0.065, 0.2, "\u0085Put "));
        Assert.Equal(bsm, OptionPricing.GreeksFromPrice(7.0, 100.0, 95.0, 0.25, 0.065, " CE", " bsm ", 0, 0));
    }

    [Fact]
    public void TheConstantsAreTheContractValues()
    {
        Assert.Equal(0.065, OptionPricing.DefaultRate);
        Assert.Equal(0.0, OptionPricing.DefaultDividendYield);
        Assert.Equal(1.0 / 525_600, OptionPricing.MinYears);
        Assert.Equal(30.0 / 525_600, OptionPricing.NearExpiryYears);
        Greeks.Greeks nearExpiry = OptionPricing.Black76(100.0, 100.0, 29.0 / 525_600, 0.065, 0.2, "CE");
        Assert.Equal("near_expiry", nearExpiry.Status);
        Assert.Equal(29.0 / 525_600, nearExpiry.YearsToExpiry);
        Assert.Equal("ok", OptionPricing.Black76(100.0, 100.0, 30.0 / 525_600, 0.065, 0.2, "CE").Status);
    }

    [Fact]
    public void TheDefaultsAreTheContractDefaults()
    {
        Assert.Equal(
            OptionPricing.BlackScholes(100.0, 95.0, 0.25, 0.065, 0.2, "PE", 0.0),
            OptionPricing.BlackScholes(100.0, 95.0, 0.25, 0.065, 0.2, "PE"));
        Assert.Equal(
            OptionPricing.ImpliedVolatility(3.0, 100.0, 100.0, 0.25, 0.065, "CE", "black76", 0.0),
            OptionPricing.ImpliedVolatility(3.0, 100.0, 100.0, 0.25, 0.065, "CE"));
        Assert.Equal(
            OptionPricing.GreeksFromPrice(3.0, 100.0, 100.0, 0.25, 0.065, "CE", "black76", 0.0, 0.0),
            OptionPricing.GreeksFromPrice(3.0, 100.0, 100.0, 0.25, 0.065, "CE"));
    }

    [Fact]
    public void ANegativeTickSizeCountsAsZero() =>
        Assert.Equal(
            OptionPricing.GreeksFromPrice(3.0, 100.0, 100.0, 0.25, 0.065, "CE", "black76", 0.0, 0.0),
            OptionPricing.GreeksFromPrice(3.0, 100.0, 100.0, 0.25, 0.065, "CE", "black76", 0.0, -5.0));

    [Fact]
    public void TheResultIsTheSameUnderEveryMachineCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            string invariant = Message(() => OptionPricing.Black76(100.0, 100.0, 0.25, -1.5e6, 0.2, "CE"));
            foreach (string name in new[] { "de-DE", "hi-IN", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal(invariant, Message(() => OptionPricing.Black76(100.0, 100.0, 0.25, -1.5e6, 0.2, "CE")));
            }

            Assert.Contains("rate=-1500000, years=0.25", invariant, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Theory]
    [InlineData(1e-20, 1.0)]
    [InlineData(0.1, 0.8875370839817152)]
    [InlineData(0.5, 0.4795001221869535)]
    [InlineData(-0.5, 1.5204998778130465)]
    [InlineData(1.0, 0.15729920705028513)]
    [InlineData(-1.0, 1.842700792949715)]
    [InlineData(2.0, 0.004677734981047265)]
    [InlineData(-2.0, 1.9953222650189528)]
    [InlineData(5.0, 1.5374597944280351e-12)]
    [InlineData(-5.0, 1.9999999999984626)]
    [InlineData(-7.0, 2.0)]
    [InlineData(27.0, 5.23705e-319)]
    [InlineData(30.0, 0.0)]
    [InlineData(-30.0, 2.0)]
    [InlineData(double.PositiveInfinity, 0.0)]
    [InlineData(double.NegativeInfinity, 2.0)]
    public void TheErfcPortMatchesPythonsMathErfcOnEveryBranch(double x, double expected)
    {
        // The expected values are Python's math.erfc (the msun routine the port follows).
        double actual = NormalLaw.Erfc(x);

        Assert.True(Math.Abs(actual - expected) <= (1e-15 * Math.Abs(expected)) + 1e-320, Text($"erfc({x:R}) = {actual:R}"));
    }

    [Fact]
    public void TheErfcOfNaNIsNaN() => Assert.True(double.IsNaN(NormalLaw.Erfc(double.NaN)));

    /// <summary>Whether <c>exp(−rate·t)</c> overflows at the floored time (never when expired).</summary>
    private static bool Overflows(double rate, double years) =>
        years > 0 && double.IsPositiveInfinity(Math.Exp(-rate * Math.Max(years, OptionPricing.MinYears)));

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static string Message(Action call) => Assert.ThrowsAny<ArgumentException>(call).Message;

    private static void AssertRefused(Action call, string parameter, string? price)
    {
        ArgumentException e = Assert.ThrowsAny<ArgumentException>(call);
        Assert.Equal(parameter, e.ParamName);
        Assert.StartsWith(parameter + " ", e.Message, StringComparison.Ordinal);
        if (price is not null)
        {
            Assert.DoesNotContain(price, e.Message, StringComparison.Ordinal);
        }
    }

    private static void AssertMessage(Action call, string parameter, string message)
    {
        ArgumentException e = Assert.ThrowsAny<ArgumentException>(call);
        Assert.Equal(parameter, e.ParamName);
        Assert.Equal(message + " (Parameter '" + parameter + "')", e.Message);
    }
}

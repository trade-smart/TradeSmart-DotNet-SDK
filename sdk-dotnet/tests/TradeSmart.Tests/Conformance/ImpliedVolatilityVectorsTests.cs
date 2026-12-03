using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>implied_volatility.json</c> (contract §10.6): <c>iv</c> within the file's <c>abs</c>, a
/// <see langword="null"/> expected wants <see langword="null"/>, and (README "Tolerances") re-pricing at the returned
/// volatility gives the input price within 1e-8. <c>volatility_used</c> is informational. A <c>black76</c> case without
/// a <c>dividend_yield</c> goes through the defaults of <c>model</c> and <c>dividendYield</c>.
/// </summary>
public sealed class ImpliedVolatilityVectorsTests
{
    private const string FileName = "implied_volatility.json";

    /// <summary>The solver's price tolerance: re-pricing at the returned volatility is this close to the input.</summary>
    private const double PriceTolerance = 1e-8;

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(FileName).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorFile file = VectorFiles.Load(FileName);
        VectorCase vector = file.Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ValueError", error);
            Assert.ThrowsAny<ArgumentException>(() => Run(input));
            return;
        }

        Assert.Equal(["iv"], expected.Keys);
        double? iv = Run(input);
        GreeksVectors.AssertClose("iv", iv, expected["iv"], GreeksVectors.Tolerance(file));
        if (iv is not null)
        {
            double? repriced = Reprice(input, iv.Value).Price;
            Assert.NotNull(repriced);
            double target = GreeksVectors.Required(input, "option_price");
            Assert.True(Math.Abs(repriced.Value - target) <= PriceTolerance, "re-pricing at the returned iv");
        }
    }

    private static double? Run(OrderedMap input)
    {
        double optionPrice = GreeksVectors.Required(input, "option_price");
        double underlying = GreeksVectors.Required(input, "underlying");
        double strike = GreeksVectors.Required(input, "strike");
        double years = GreeksVectors.Required(input, "years");
        double rate = GreeksVectors.Required(input, "rate");
        string optionType = GreeksVectors.Text(input, "option_type");
        string model = GreeksVectors.Text(input, "model");
        double? dividendYield = GreeksVectors.Optional(input, "dividend_yield");
        if (model == "black76" && dividendYield is null)
        {
            return OptionPricing.ImpliedVolatility(optionPrice, underlying, strike, years, rate, optionType);
        }

        return OptionPricing.ImpliedVolatility(
            optionPrice, underlying, strike, years, rate, optionType, model, dividendYield ?? OptionPricing.DefaultDividendYield);
    }

    private static Greeks.Greeks Reprice(OrderedMap input, double iv)
    {
        double underlying = GreeksVectors.Required(input, "underlying");
        double strike = GreeksVectors.Required(input, "strike");
        double years = GreeksVectors.Required(input, "years");
        double rate = GreeksVectors.Required(input, "rate");
        string optionType = GreeksVectors.Text(input, "option_type");
        return GreeksVectors.Text(input, "model") == "bsm"
            ? OptionPricing.BlackScholes(
                underlying, strike, years, rate, iv, optionType,
                GreeksVectors.Optional(input, "dividend_yield") ?? OptionPricing.DefaultDividendYield)
            : OptionPricing.Black76(underlying, strike, years, rate, iv, optionType);
    }
}

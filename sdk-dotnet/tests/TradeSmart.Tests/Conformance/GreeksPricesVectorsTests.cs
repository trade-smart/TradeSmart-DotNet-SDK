using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>greeks_prices.json</c> (contract §10.1, §10.8): Black-76 (<c>underlying</c> is the
/// <c>forward</c>) and Black-Scholes-Merton (<c>underlying</c> is the <c>spot</c>; a case without a
/// <c>dividend_yield</c> goes through the default) at a given volatility; every number within the file's tolerance,
/// <c>status</c> and <c>years_to_expiry</c> included; <c>{"error": "ValueError"}</c> is an
/// <see cref="ArgumentException"/>.
/// </summary>
public sealed class GreeksPricesVectorsTests
{
    private const string FileName = "greeks_prices.json";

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

        GreeksVectors.AssertGreeks(Run(input), expected, GreeksVectors.Tolerance(file));
    }

    private static Greeks.Greeks Run(OrderedMap input)
    {
        double underlying = GreeksVectors.Required(input, "underlying");
        double strike = GreeksVectors.Required(input, "strike");
        double years = GreeksVectors.Required(input, "years");
        double rate = GreeksVectors.Required(input, "rate");
        double volatility = GreeksVectors.Required(input, "volatility");
        string optionType = GreeksVectors.Text(input, "option_type");
        string model = GreeksVectors.Text(input, "model");
        if (model == "bsm")
        {
            double? dividendYield = GreeksVectors.Optional(input, "dividend_yield");
            return dividendYield is null
                ? OptionPricing.BlackScholes(underlying, strike, years, rate, volatility, optionType)
                : OptionPricing.BlackScholes(underlying, strike, years, rate, volatility, optionType, dividendYield.Value);
        }

        Assert.Equal("black76", model);
        Assert.False(input.ContainsKey("dividend_yield"), "a black76 case has no dividend_yield parameter");
        return OptionPricing.Black76(underlying, strike, years, rate, volatility, optionType);
    }
}

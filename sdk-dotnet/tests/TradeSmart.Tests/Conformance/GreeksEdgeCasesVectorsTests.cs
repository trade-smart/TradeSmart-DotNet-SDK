using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>greeks_edge_cases.json</c> (contract §10.5): <c>GreeksFromPrice</c>'s status rules (expired,
/// near expiry, at or below intrinsic with the half-tick rule, no price, the one-minute floor, absurd inputs); every
/// number within the file's tolerance, <c>status</c> and <c>years_to_expiry</c> included; a <see langword="null"/>
/// <c>option_price</c> or <c>underlying</c> is a missing price; <c>{"error": "ValueError"}</c> is an
/// <see cref="ArgumentException"/>.
/// </summary>
public sealed class GreeksEdgeCasesVectorsTests
{
    private const string FileName = "greeks_edge_cases.json";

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

    private static Greeks.Greeks Run(OrderedMap input) =>
        OptionPricing.GreeksFromPrice(
            GreeksVectors.Optional(input, "option_price"),
            GreeksVectors.Optional(input, "underlying"),
            GreeksVectors.Required(input, "strike"),
            GreeksVectors.Required(input, "years"),
            GreeksVectors.Required(input, "rate"),
            GreeksVectors.Text(input, "option_type"),
            GreeksVectors.Text(input, "model"),
            GreeksVectors.Required(input, "dividend_yield"),
            GreeksVectors.Required(input, "tick_size"));
}

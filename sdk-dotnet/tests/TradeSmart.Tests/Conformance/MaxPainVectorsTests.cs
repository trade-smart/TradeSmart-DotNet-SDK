using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;
using MaxPainResult = TradeSmartOnline.Sdk.Analytics.MaxPain;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>max_pain.json</c> (contract §11.2), exact (<c>decimal_abs</c> 0, compared numerically): the strike
/// and every candidate's payout, in ascending strike order; an expected <see langword="null"/> exactly.
/// </summary>
public sealed class MaxPainVectorsTests
{
    private const string File = "max_pain.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorFile file = VectorFiles.Load(File);
        VectorCase vector = file.Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        Assert.Equal(0m, file.Tolerance!.DecimalAbs);
        Assert.Equal(["max_pain"], expected.Keys);
        Skips.Ran(File, name);

        MaxPainResult? actual = Analytics.Analytics.MaxPain(AnalyticsVectors.Rows(input));
        if (expected["max_pain"] is null)
        {
            Assert.Null(actual);
            return;
        }

        var want = (OrderedMap)expected["max_pain"]!;
        Assert.Equal(["payouts", "strike"], want.Keys.Order(StringComparer.Ordinal));
        Assert.NotNull(actual);
        AnalyticsVectors.AssertExact("strike", actual.Strike, want["strike"]);

        var payouts = (OrderedMap)want["payouts"]!;
        decimal[] wantStrikes = [.. payouts.Keys.Select(k => AnalyticsVectors.Decimal(k)!.Value).Order()];
        Assert.Equal(wantStrikes, actual.Payouts.Keys);
        foreach ((string strike, object? payout) in payouts)
        {
            AnalyticsVectors.AssertExact("payout " + strike, actual.Payouts[AnalyticsVectors.Decimal(strike)!.Value], payout);
        }
    }
}

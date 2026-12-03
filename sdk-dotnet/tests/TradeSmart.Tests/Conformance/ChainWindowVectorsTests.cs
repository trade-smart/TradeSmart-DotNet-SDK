using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>chain_window.json</c> (contract §9.9): the window of <c>cases</c> and the auto-recentre distance
/// rule of <c>recenter_cases</c>. The file keeps each case's fields at the top level, so both sections are read raw.
/// Strikes compare as decimal numbers (<c>100</c> equals <c>100.0</c>).
/// </summary>
public sealed class ChainWindowVectorsTests
{
    private const string File = "chain_window.json";

    public static TheoryData<string> CaseNames() =>
        [.. VectorFiles.LoadSection(File, "cases").Select(c => (string)c["name"]!)];

    public static TheoryData<string> RecenterCaseNames() =>
        [.. VectorFiles.LoadSection(File, "recenter_cases").Select(c => (string)c["name"]!)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        OrderedMap vector = VectorFiles.LoadSection(File, "cases").Single(c => (string)c["name"]! == name);

        IReadOnlyList<decimal> window = ChainWindow.SelectWindow(
            Decimals(vector["strikes"]), Decimal(vector["centre"]), Count(vector["count"]));

        Assert.Equal(Decimals(vector["expect"]), window);
    }

    [Theory]
    [MemberData(nameof(RecenterCaseNames))]
    public void RecenterCaseMatches(string name)
    {
        OrderedMap vector = VectorFiles.LoadSection(File, "recenter_cases").Single(c => (string)c["name"]! == name);

        decimal? target = ChainWindow.RecenterTarget(
            Decimals(vector["strikes"]), Decimal(vector["centre"]), Decimal(vector["underlying"]));

        Assert.Equal((bool)vector["expect_recenter"]!, target is not null);
        Assert.Equal(vector["expect_centre"] is null ? null : Decimal(vector["expect_centre"]), target);
    }

    [Fact]
    public void BothSectionsHaveCases()
    {
        Assert.NotEmpty(CaseNames());
        Assert.NotEmpty(RecenterCaseNames());
    }

    [Fact]
    public void ACountBelowOneIsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ChainWindow.SelectWindow([100m, 110m], 100m, 0));

    [Fact]
    public void NoListedStrikeGivesAnEmptyWindowAndNoTarget()
    {
        Assert.Empty(ChainWindow.SelectWindow([], 100m, 1));
        Assert.Null(ChainWindow.RecenterTarget([], 100m, 200m));
    }

    private static decimal Decimal(object? value) =>
        decimal.Parse((string)value!, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static List<decimal> Decimals(object? value) => [.. ((IReadOnlyList<object?>)value!).Select(Decimal)];

    private static int Count(object? value) => int.Parse(((JsonNumber)value!).Text, CultureInfo.InvariantCulture);
}

using System.Globalization;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>chain_window.json</c> (contract §9.9): the window of <c>cases</c> and the auto-recentre distance
/// rule of <c>recenter_cases</c>, the common name of a BFO row of <c>name_cases</c> and the series a symbol finds of
/// <c>symbol_cases</c>. The file keeps each case's fields at the top level, so every section is read raw.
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

    public static TheoryData<string> NameCaseNames() =>
        [.. VectorFiles.LoadSection(File, "name_cases").Select(c => (string)c["name"]!)];

    public static TheoryData<string> SymbolCaseNames() =>
        [.. VectorFiles.LoadSection(File, "symbol_cases").Select(c => (string)c["name"]!)];

    [Theory]
    [MemberData(nameof(NameCaseNames))]
    public void NameCaseMatches(string name)
    {
        OrderedMap vector = VectorFiles.LoadSection(File, "name_cases").Single(c => (string)c["name"]! == name);

        Assert.Equal((string?)vector["expect"], ChainWindow.CommonName(Row(vector["row"])));
    }

    [Theory]
    [MemberData(nameof(SymbolCaseNames))]
    public void SymbolCaseMatches(string name)
    {
        OrderedMap vector = VectorFiles.LoadSection(File, "symbol_cases").Single(c => (string)c["name"]! == name);
        RowCache.Index index = RowCache.Build([.. ((IReadOnlyList<object?>)vector["rows"]!).Select(Row)]);
        DateOnly? expiry = vector["expiry"] is string day ? DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        var now = DateTimeOffset.Parse((string)vector["now"]!, CultureInfo.InvariantCulture);
        ChainSeries Series() =>
            ChainWindow.SeriesContracts(index, (string)vector["exchange"]!, (string)vector["symbol"]!, expiry, now);

        if (vector["expect_error"] is string error)
        {
            Assert.Equal(error, Assert.Throws<ArgumentException>(Series).Message);
        }
        else
        {
            Assert.Equal(((IReadOnlyList<object?>)vector["expect_tokens"]!).Select(t => (string)t!), Series().Contracts.Select(c => c.Token));
        }
    }

    [Fact]
    public void EverySectionHasCases()
    {
        Assert.NotEmpty(CaseNames());
        Assert.NotEmpty(RecenterCaseNames());
        Assert.NotEmpty(NameCaseNames());
        Assert.NotEmpty(SymbolCaseNames());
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

    private static Dictionary<string, string> Row(object? value) =>
        ((OrderedMap)value!).ToDictionary(cell => cell.Key, cell => (string)cell.Value!, StringComparer.Ordinal);

    private static decimal Decimal(object? value) =>
        decimal.Parse((string)value!, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static List<decimal> Decimals(object? value) => [.. ((IReadOnlyList<object?>)value!).Select(Decimal)];

    private static int Count(object? value) => int.Parse(((JsonNumber)value!).Text, CultureInfo.InvariantCulture);
}

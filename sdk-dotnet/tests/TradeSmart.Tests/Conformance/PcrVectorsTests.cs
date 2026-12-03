using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>pcr.json</c> (contract §11.1): the ratio within the file's <c>decimal_abs</c>, an expected
/// <see langword="null"/> exactly; the contract's <c>ValueError</c> is <see cref="ArgumentException"/> naming
/// <c>by</c>.
/// </summary>
public sealed class PcrVectorsTests
{
    private const string File = "pcr.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorFile file = VectorFiles.Load(File);
        VectorCase vector = file.Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string by = (string)input["by"]!;
        IReadOnlyList<ChainRow> rows = AnalyticsVectors.Rows(input);
        Skips.Ran(File, name);

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ValueError", error);
            Assert.Equal(["error"], expected.Keys);
            ArgumentException e = Assert.Throws<ArgumentException>(() => Analytics.Analytics.Pcr(rows, by));
            Assert.Equal("by", e.ParamName);
            return;
        }

        Assert.Equal(["pcr"], expected.Keys);
        decimal? actual = Analytics.Analytics.Pcr(rows, by);
        decimal? want = AnalyticsVectors.Decimal(expected["pcr"]);
        if (want is null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        decimal tolerance = file.Tolerance!.DecimalAbs!.Value;
        Assert.True(Math.Abs(actual.Value - want.Value) <= tolerance, $"pcr: expected {want}, got {actual}");
    }
}

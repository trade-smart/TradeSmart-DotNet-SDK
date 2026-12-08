using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>rejection_texts.json</c> (contract §4.2.2): <see cref="Rejections.Kind"/> returns the case's
/// <c>expected_kind</c> (<c>price_band</c>, or <see langword="null"/> for none). The file's cases carry their fields at
/// the top level (<c>name</c>, <c>text</c>, <c>expected_kind</c>), not in an <c>input</c> / <c>expected</c> pair.
/// </summary>
public sealed class RejectionTextsVectorsTests
{
    private const string FileName = "rejection_texts.json";

    public static TheoryData<string> CaseNames() =>
        [.. VectorFiles.LoadSection(FileName, "cases").Select(c => (string)c["name"]!)];

    [Fact]
    public void TheFileIsTheContractShape()
    {
        IReadOnlyList<OrderedMap> cases = VectorFiles.LoadSection(FileName, "cases");

        Assert.NotEmpty(cases);
        Assert.Contains(cases, c => (string)c["name"]! == "negative_non_ascii_lookalike");
        Assert.All(cases, c =>
        {
            Assert.Equal(["name", "text", "expected_kind"], c.Keys);
            Assert.True(c["text"] is null or string);
            Assert.True(c["expected_kind"] is null || (string)c["expected_kind"]! == "price_band");
        });
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        OrderedMap vector = VectorFiles.LoadSection(FileName, "cases").Single(c => (string)c["name"]! == name);

        Assert.Equal((string?)vector["expected_kind"], Rejections.Kind((string?)vector["text"]));
    }
}

using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>Every case of <c>checksum.json</c> (the <c>GenAcsTok</c> checksum, contract §6.2).</summary>
public sealed class ChecksumVectorsTests
{
    private const string File = "checksum.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string appKey = (string)input["app_key"]!;
        string secretKey = (string)input["secret_key"]!;
        string code = (string)input["code"]!;

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ConfigurationError", error);
            ConfigurationException thrown =
                Assert.Throws<ConfigurationException>(() => Checksum.Compute(appKey, secretKey, code));
            Assert.DoesNotContain(secretKey, thrown.Message, StringComparison.Ordinal);
            return;
        }

        Assert.Equal((string)expected["checksum"]!, Checksum.Compute(appKey, secretKey, code));
    }
}

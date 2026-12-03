using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>Every case of <c>ws_connect_ack.json</c> (contract §9.1 step 5, F18): <c>s</c> trimmed equals <c>ok</c> in any case.</summary>
public sealed class WsConnectAckVectorsTests
{
    private const string File = "ws_connect_ack.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        string status = (string)((OrderedMap)vector.Input!)["s"]!;
        bool accepted = (bool)((OrderedMap)vector.Expected!)["accepted"]!;

        Assert.Equal(accepted, Protocol.AckAccepted(status));
    }

    [Fact]
    public void AMissingStatusIsNotAccepted() => Assert.False(Protocol.AckAccepted(null));
}

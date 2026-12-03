using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The id on the order outcome line (contract §5.6): a server-acknowledged <c>norenordno</c> / <c>al_id</c> follows the
/// rule a payload id already follows — stripped, then logged only when it is visible ASCII, else <c>-</c> — so a server
/// cannot forge a second log line with CR or LF.
/// </summary>
public sealed class OutcomeLogTests
{
    private static readonly RequestParams Write = new() { StateChanging = true };

    public static TheoryData<string, string> AckIds() => new()
    {
        { "26111000000001\r\nPlaceOrder accepted order_id=9", "-" },
        { "2611\n1000", "-" },
        { "2611\r1000", "-" },
        { "2611\u00071000", "-" },
        { "2611\u007f1000", "-" },
        { "2611\u00851000", "-" },
        { "2611" + (char)0x2028 + "1000", "-" },
        { "2611" + (char)0xE9, "-" },
        { "26111 000", "-" },
        { "  26111000000001\r\n", "26111000000001" },
        { "26111000000001", "26111000000001" },
    };

    [Theory]
    [MemberData(nameof(AckIds))]
    public void AnAcknowledgedOrderIdIsLoggedOnlyWhenItIsVisibleAscii(string ackId, string logged)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"norenordno\":" + Json(ackId) + "}"));
        using TradeSmart client = harness.Create();

        client.Request("PlaceOrder", new Dictionary<string, object?>(StringComparer.Ordinal), Write, TestContext.Current.CancellationToken);

        Assert.Equal(["PlaceOrder accepted order_id=" + logged], harness.OutcomeLines);
    }

    [Theory]
    [MemberData(nameof(AckIds))]
    public void AnAcknowledgedAlertIdIsLoggedOnlyWhenItIsVisibleAscii(string ackId, string logged)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Oi created\",\"al_id\":" + Json(ackId) + "}"));
        using TradeSmart client = harness.Create();

        client.Request("PlaceGTTOrder", new Dictionary<string, object?>(StringComparer.Ordinal), Write, TestContext.Current.CancellationToken);

        Assert.Equal(["PlaceGTTOrder accepted al_id=" + logged], harness.OutcomeLines);
    }

    [Theory]
    [MemberData(nameof(AckIds))]
    public void AnAcknowledgedOcoAlertIdIsLoggedOnlyWhenItIsVisibleAscii(string ackId, string logged)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"OI created\",\"al_id\":" + Json(ackId) + "}"));
        using TradeSmart client = harness.Create();

        client.Request("PlaceOCOOrder", new Dictionary<string, object?>(StringComparer.Ordinal), Write, TestContext.Current.CancellationToken);

        Assert.Equal(["PlaceOCOOrder accepted al_id=" + logged], harness.OutcomeLines);
    }

    [Theory]
    [MemberData(nameof(AckIds))]
    public void IdAppliesTheVisibleAsciiRuleToTheAcknowledgedId(string ackId, string logged)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal) { ["norenordno"] = "26111000000009" };

        Assert.Equal(logged, OutcomeLog.Id("ModifyOrder", payload, ackId));
    }

    [Fact]
    public void AnUnusableAcknowledgedIdDoesNotFallBackToThePayloadId()
    {
        // The server's answer is what the line reports; an unusable one is "-", not the caller's id.
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal) { ["norenordno"] = "26111000000009" };

        Assert.Equal("-", OutcomeLog.Id("ModifyOrder", payload, "2611\r\n1000"));
        Assert.Equal("26111000000009", OutcomeLog.Id("ModifyOrder", payload, " "));
        Assert.Equal("26111000000009", OutcomeLog.Id("ModifyOrder", payload, null));
    }

    private static string Json(string text) => System.Text.Json.JsonSerializer.Serialize(text);
}

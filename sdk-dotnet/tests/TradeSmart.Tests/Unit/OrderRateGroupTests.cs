using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The <c>orders</c> rate group (contract §3.4, TradeSmart 2026-12-05: 600 order calls per user per minute, modifications
/// and cancellations included): place, multi-place, modify, cancel and exit share one client-side order limit in both
/// windows, in the blocking and the async form; GTT, OCO and iceberg calls stay outside it. The real client runs on a
/// fake clock against the in-memory transport.
/// </summary>
public sealed class OrderRateGroupTests
{
    private const string Ack = "{\"stat\":\"Ok\",\"norenordno\":\"26120500000001\",\"request_time\":\"10:00:00 05-12-2026\"}";
    private const string AlertId = "26120500000002";

    private static readonly ClientConfig Raise = ClientConfig.Default with { RateLimitMode = "raise" };

    public static TheoryData<bool> BothForms() => [false, true];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ThePerMinuteDefaultIs600() => Assert.Equal(600, ClientConfig.Default.OrderRateLimitPerMinute);

    [Fact]
    public void TheOrdersGroupHoldsTheFiveCountedEndpointsAndNoOther()
    {
        foreach (string name in new[] { "PlaceOrder", "PlaceMultiOrder", "ModifyOrder", "CancelOrder", "ExitSNOOrder" })
        {
            Assert.Equal("orders", RequestNames.Canonical(name).RateGroup);
            Assert.Equal("orders", RequestNames.Canonical(name.ToUpperInvariant()).RateGroup);
        }

        foreach (string name in new[]
        {
            "PlaceGTTOrder", "ModifyGTTOrder", "CancelGTTOrder", "PlaceOCOOrder", "ModifyOCOOrder", "CancelOCOOrder",
            "PlaceIceBergOrder", "ModifyIceBergOrder", "CancelIceBergOrder", "OrderBook",
        })
        {
            Assert.Null(RequestNames.Canonical(name).RateGroup);
        }

        Assert.Equal("quotes", RequestNames.Canonical("GetQuotes").RateGroup);
        Assert.Equal("tpseries", RequestNames.Canonical("TPSeries").RateGroup);
        Assert.Equal("option_chain", RequestNames.Canonical("GetOptionChain").RateGroup);
    }

    [Theory]
    [InlineData("cancel_order", "CancelOrder")]
    [InlineData("modify_order", "ModifyOrder")]
    [InlineData("exit_order", "ExitSNOOrder")]
    public async Task EachOfModifyCancelAndExitCountsPerSecondAndRefusesTheEleventhBothForms(string call, string endpoint)
    {
        foreach (bool useAsync in new[] { false, true })
        {
            using var harness = new ClientHarness();
            harness.Transport.Reply(ScriptedReply.Ok(Ack), 10);
            using TradeSmart client = harness.Create(new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = Raise });
            for (int i = 0; i < 10; i++)
            {
                await Run(client, call, useAsync);
            }

            RateLimitException refused = await Assert.ThrowsAsync<RateLimitException>(() => Run(client, call, useAsync));

            Assert.Equal("client-side rate limit for orders (10 per second)", refused.Message);
            Assert.Equal(endpoint, refused.Endpoint);
            Assert.Null(refused.HttpStatus);
            Assert.Equal(TimeSpan.FromSeconds(1), refused.RetryAfter);
            Assert.Equal(10, harness.Transport.Count);
        }
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task ACancelWaitsForTheSecondWindowThenSends(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack), 11);
        using TradeSmart client = harness.Create();

        for (int i = 0; i < 11; i++)
        {
            await Run(client, "cancel_order", useAsync);
        }

        TimeSpan wait = Assert.Single(harness.Sleeper!.Waits);
        Assert.InRange(wait, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal(11, harness.Transport.Count);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task ModifyAndExitCountPerMinuteWithPlaces(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack), 601);
        ClientConfig config = Raise with { OrderRateLimitPerSecond = 30, AlgoId = "ALGO1" };
        using TradeSmart client = harness.Create(new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = config });

        // 600 calls, 10 a second for 60 seconds: 300 places, 200 modifies, 100 exits.
        for (int i = 0; i < 600; i++)
        {
            await Run(client, i < 300 ? "place_order" : i < 500 ? "modify_order" : "exit_order", useAsync);
            if (i < 599)
            {
                harness.Clock.Advance(TimeSpan.FromMilliseconds(100));
            }
        }

        // t = 59.9 s: the call of t = 0 is still inside the minute.

        RateLimitException refused = await Assert.ThrowsAsync<RateLimitException>(() => Run(client, "cancel_order", useAsync));

        Assert.Equal("client-side rate limit for orders (600 per minute)", refused.Message);
        Assert.Equal("CancelOrder", refused.Endpoint);
        Assert.Equal(600, harness.Transport.Count);
    }

    [Theory]
    [InlineData("cancelorder")]
    [InlineData(" ModifyOrder/ ")]
    [InlineData("EXITSNOORDER")]
    public void TheRequestEscapeHatchCountsTheSameWindow(string endpoint)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack), 10);
        using TradeSmart client = harness.Create(new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = Raise });
        var payload = new Dictionary<string, object?> { ["norenordno"] = "26120500000001" };
        for (int i = 0; i < 10; i++)
        {
            client.Request(endpoint, payload, new RequestParams { StateChanging = true }, Ct);
        }

        var refused = Assert.Throws<RateLimitException>(
            () => client.Request(endpoint, payload, new RequestParams { StateChanging = true }, Ct));
        Assert.Equal("client-side rate limit for orders (10 per second)", refused.Message);
        Assert.Throws<RateLimitException>(() => client.CancelOrder("26120500000001", Ct));
        Assert.Equal(10, harness.Transport.Count);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task GttOcoAndIcebergCallsAreNotCounted(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack), 10);
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"OI deleted\",\"al_id\":\"" + AlertId + "\"}"));
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"OI replaced\",\"al_id\":\"" + AlertId + "\"}"));
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"OI deleted\",\"al_id\":\"" + AlertId + "\"}"));
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"true\"}"));
        using TradeSmart client = harness.Create(new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = Raise });
        for (int i = 0; i < 10; i++)
        {
            await Run(client, "cancel_order", useAsync);
        }

        await Assert.ThrowsAsync<RateLimitException>(() => Run(client, "cancel_order", useAsync));

        await Run(client, "cancel_gtt", useAsync);
        await Run(client, "modify_oco", useAsync);
        await Run(client, "cancel_oco", useAsync);
        await Run(client, "request_place_iceberg", useAsync);
        Assert.Equal(14, harness.Transport.Count);
    }

    private static async Task<object?> Run(TradeSmart client, string call, bool useAsync) =>
        useAsync ? await VectorCalls.RunAsync(client, call, Ct) : VectorCalls.Run(client, call, Ct);
}

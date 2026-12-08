using System.Globalization;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// Typed price-band refusals (contract §4.2.2): <see cref="Rejections.Kind"/> and <see cref="PriceBandException"/>,
/// raised by the four order endpoints where a <c>Not_Ok</c> would be an <see cref="OrderRejectedException"/>, on both
/// forms, never resent.
/// </summary>
public sealed class RejectionsTests
{
    private const string Lpp = "17070: The Price is out of the current LPP range.";
    private const string Other = "RMS:Margin Exceeds, Required:INR 10.00";

    private static readonly PlaceOrderParams Limit = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Price = 1500m,
    };

    private static readonly ModifyOrderParams Modify = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        Quantity = 1,
        Price = "1500",
        OrderType = OrderType.LIMIT,
        Product = Product.CNC,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NotOk(string emsg) =>
        "{\"stat\":\"Not_Ok\",\"emsg\":\"" + emsg + "\",\"request_time\":\"10:00:00 05-12-2026\"}";

    private static Dictionary<string, object?> Payload() => new() { ["uid"] = "SYNTH01" };

    // ---- the classifier ------------------------------------------------------------------------------------------

    [Fact]
    public void NullAndEmptyAreNone()
    {
        Assert.Null(Rejections.Kind(null));
        Assert.Null(Rejections.Kind(""));
        Assert.Null(Rejections.Kind("   "));
    }

    [Theory]
    [InlineData("LPP RANGE")]
    [InlineData("BEYOND LPP LIMIT")]
    [InlineData("CHECK CIRCUIT LIMIT")]
    [InlineData("BEYOND CIRCUIT LIMITS")]
    [InlineData("17070: The Price is out of the current LPP range.")]
    [InlineData("beyond circuit limits")]
    [InlineData("Check Circuit Limit including square off order")]
    public void AMarkerIsAPriceBand(string text) => Assert.Equal("price_band", Rejections.Kind(text));

    [Theory]
    [InlineData("LPP")]
    [InlineData("circuit limit")]
    [InlineData(Other)]
    [InlineData("Order Value Exceeds Single Order Value Limit")]
    public void OtherTextIsNone(string text) => Assert.Null(Rejections.Kind(text));

    [Theory]
    [InlineData("BEYOND LPP LıMıT")] // dotless i: ToUpperInvariant would turn it into I
    [InlineData("BEYOND CIRCUIT LIMITſ")] // long s: ToUpperInvariant would turn it into S
    [InlineData("ＬＰＰ RANGE")] // full-width letters
    public void FoldingIsAsciiOnly(string text) => Assert.Null(Rejections.Kind(text));

    [Fact]
    public void FoldingIsIndependentOfTheCulture()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            Assert.Equal("price_band", Rejections.Kind("beyond lpp limit"));
            Assert.Equal("price_band", Rejections.Kind("check circuit limit"));
            Assert.Equal("price_band", Rejections.Kind("beyond circuit limits"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void ThePriceBandErrorIsAnOrderRejection()
    {
        var error = new PriceBandException("m", "PlaceOrder", 200, "e", "t", "raw");

        Assert.IsAssignableFrom<OrderRejectedException>(error);
        Assert.IsAssignableFrom<ApiException>(error);
        Assert.Equal("PlaceOrder", error.Endpoint);
        Assert.Equal(200, error.HttpStatus);
        Assert.Equal("e", error.Emsg);
        Assert.Equal("t", error.RequestTime);
    }

    // ---- the call path -------------------------------------------------------------------------------------------

    [Fact]
    public async Task PlaceOrderOnALppTextIsAPriceBandErrorOnBothFormsAndIsNotResent()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NotOk(Lpp)), 2);
        using TradeSmart client = harness.Create();

        var blocking = Assert.Throws<PriceBandException>(() => client.PlaceOrder(Limit, Ct));
        var async = await Assert.ThrowsAsync<PriceBandException>(() => client.PlaceOrderAsync(Limit, Ct));

        Assert.Equal(2, harness.Transport.Count);
        foreach (PriceBandException error in new[] { blocking, async })
        {
            Assert.Equal("PlaceOrder", error.Endpoint);
            Assert.Equal(200, error.HttpStatus);
            Assert.Equal(Lpp, error.Emsg);
            Assert.Equal("PlaceOrder failed: " + Lpp, error.Message);
            Assert.Equal("10:00:00 05-12-2026", error.RequestTime);
            Assert.NotNull(error.Raw);
        }
    }

    [Fact]
    public async Task ModifyAndExitOnALppTextAreAPriceBandErrorOnBothForms()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NotOk(Lpp)), 4);
        using TradeSmart client = harness.Create();

        var modify = Assert.Throws<PriceBandException>(() => client.ModifyOrder("1001", Modify, Ct));
        var modifyAsync = await Assert.ThrowsAsync<PriceBandException>(() => client.ModifyOrderAsync("1001", Modify, Ct));
        var exit = Assert.Throws<PriceBandException>(() => client.ExitOrder("1001", Product.CO, Ct));
        var exitAsync = await Assert.ThrowsAsync<PriceBandException>(() => client.ExitOrderAsync("1001", Product.BO, Ct));

        Assert.Equal(
            ["ModifyOrder", "ModifyOrder", "ExitSNOOrder", "ExitSNOOrder"],
            [modify.Endpoint, modifyAsync.Endpoint, exit.Endpoint, exitAsync.Endpoint]);
        Assert.Equal(4, harness.Transport.Count);
    }

    [Theory]
    [InlineData("PlaceMultiOrder")]
    [InlineData("placemultiorder")]
    [InlineData("PlaceOrder")]
    [InlineData("ModifyOrder")]
    [InlineData("ExitSNOOrder")]
    public async Task RequestOnTheFourEndpointsGivesAPriceBandError(string endpoint)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NotOk(Lpp)), 2);
        using TradeSmart client = harness.Create();
        var write = new RequestParams { StateChanging = true };

        Assert.IsType<PriceBandException>(Record.Exception(() => client.Request(endpoint, Payload(), write, Ct)));
        Exception? async = await Record.ExceptionAsync(() => client.RequestAsync(endpoint, Payload(), write, Ct));

        Assert.IsType<PriceBandException>(async);
        Assert.Equal(2, harness.Transport.Count);
    }

    [Fact]
    public void AListEndpointRefusalIsAPriceBandErrorToo()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NotOk(Lpp)));
        using TradeSmart client = harness.Create();

        Assert.IsType<PriceBandException>(Record.Exception(() => client.Request(
            "PlaceMultiOrder", Payload(), new RequestParams { StateChanging = true, Expect = Expect.List }, Ct)));
    }

    [Fact]
    public void AServerErrorStatusWithALppRefusalIsStillAPriceBandError()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Of(500, NotOk(Lpp)));
        using TradeSmart client = harness.Create();

        var error = Assert.Throws<PriceBandException>(() => client.PlaceOrder(Limit, Ct));

        Assert.Equal(500, error.HttpStatus);
        Assert.Equal(1, harness.Transport.Count);
    }

    [Fact]
    public async Task ACancelOnALppTextStaysAnOrderRejection()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NotOk(Lpp)), 2);
        using TradeSmart client = harness.Create();

        Assert.IsType<OrderRejectedException>(Record.Exception(() => client.CancelOrder("1001", Ct)));
        Assert.IsType<OrderRejectedException>(await Record.ExceptionAsync(() => client.CancelOrderAsync("1001", Ct)));
    }

    [Fact]
    public void AnotherRefusalStaysAnOrderRejection()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NotOk(Other)));
        using TradeSmart client = harness.Create();

        Assert.IsType<OrderRejectedException>(Record.Exception(() => client.PlaceOrder(Limit, Ct)));
    }

    [Theory]
    [InlineData("PlaceGTTOrder")]
    [InlineData("PlaceOCOOrder")]
    [InlineData("PlaceIceBergOrder")]
    [InlineData("CancelOrder")]
    public void TheLppTextOnAnotherEndpointStaysAnOrderRejection(string endpoint)
    {
        Classified result = Classifier.Classify(endpoint, 200, NotOk(Lpp), true, Expect.Object);

        Assert.IsType<OrderRejectedException>(Assert.IsType<Classified.Failed>(result).Error);
    }

    [Fact]
    public void AReadNeverGivesAPriceBandError()
    {
        Classified result = Classifier.Classify("OrderBook", 200, NotOk(Lpp), false, Expect.List);

        Assert.IsType<ApiException>(Assert.IsType<Classified.Failed>(result).Error);
    }

    [Fact]
    public void ANotFoundOrRateLimitStatusStillWins()
    {
        Assert.IsType<NotFoundException>(
            Assert.IsType<Classified.Failed>(Classifier.Classify("PlaceOrder", 404, NotOk(Lpp), true, Expect.Object)).Error);
        Assert.IsType<RateLimitException>(
            Assert.IsType<Classified.Failed>(Classifier.Classify("PlaceOrder", 429, NotOk(Lpp), true, Expect.Object)).Error);
    }
}

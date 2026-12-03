using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The generated open enums (contract §7.1, §7.3): lookups by wire code or listed word, unknown kept.</summary>
public sealed class OpenEnumTests
{
    [Fact]
    public void LookupIgnoresCase()
    {
        Assert.Equal(Exchange.NSE, Exchange.Of("nse"));
        Assert.True(Exchange.Of("nse").IsKnown);
        Assert.Equal("NSE", Exchange.Of("nse").Wire);
    }

    [Fact]
    public void AnUnknownValueIsKeptUnchangedAndEqualByWire()
    {
        var unknown = Exchange.Of("XYZ");

        Assert.Equal("XYZ", unknown.Wire);
        Assert.False(unknown.IsKnown);
        Assert.Equal(Exchange.Of("XYZ"), unknown);
        Assert.True(Exchange.Of("XYZ") == unknown);
        Assert.Equal(Exchange.Of("XYZ").GetHashCode(), unknown.GetHashCode());
        Assert.NotEqual(Exchange.Of("xyz"), unknown);
        Assert.Equal(" xyz ", Exchange.Of(" xyz ").Wire);
    }

    [Fact]
    public void AListedWordAndTheWireCodeGiveTheSameMember()
    {
        Assert.Equal(Product.Of("I"), Product.Of("MIS"));
        Assert.Equal(Product.MIS, Product.Of(" mis "));
        Assert.Equal("I", Product.MIS.Wire);
        Assert.Equal(OrderType.SL_M, OrderType.Of("sl-m"));
        Assert.Equal(OrderType.SL_M, OrderType.Of("SLM"));
        Assert.Equal(OrderType.SL_M, OrderType.Of("SL-MKT"));
        Assert.Equal(TransactionType.BUY, TransactionType.Of("buy"));
        Assert.Equal(GttAlertType.OCO_BUY, GttAlertType.Of("oco_buy"));
        Assert.Equal(GttAlertType.OCO_BUY, GttAlertType.Of("LMT_BOS_O"));
    }

    [Fact]
    public void ToStringIsTheWireValue()
    {
        Assert.Equal("LMT", OrderType.LIMIT.ToString());
        Assert.Equal("XYZ", Exchange.Of("XYZ").ToString());
        Assert.Equal("S", $"{TransactionType.SELL}");
    }

    [Fact]
    public void AStringConvertsImplicitlyThroughOf()
    {
        Product product = "cnc";
        Exchange exchange = "BSE";

        Assert.Equal(Product.CNC, product);
        Assert.Equal(Exchange.BSE, exchange);
    }

    [Fact]
    public void TheDefaultValueIsAnUnknownEmptyWire()
    {
        Exchange none = default;

        Assert.Equal("", none.Wire);
        Assert.False(none.IsKnown);
        Assert.Equal(Exchange.Of(""), none);
    }

    [Fact]
    public void OfRefusesNull()
    {
        Assert.Throws<ArgumentNullException>(() => Exchange.Of(null!));
    }
}

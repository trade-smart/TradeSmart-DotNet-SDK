using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The OCO readers of a GTT row (contract §2.9 "Reading back") beyond <c>oco_rows.json</c>: triggers pair with legs by
/// <c>var_name</c> (never by position) and compare as numbers; equal triggers, a repeated or missing slot and a plain
/// GTT row give no side.
/// </summary>
public sealed class OcoReadersTests
{
    [Fact]
    public void TriggersPairWithLegsByVarNameNotByPosition()
    {
        Gtt row = Row("LMT_BOS_O", ("y", "1170.00"), ("x", "1430.00"));

        Assert.True(row.IsOco);
        Assert.Same(row.OcoFirst, row.StopLoss!.Leg);
        Assert.Equal(1430.00m, row.StopLoss.TriggerValue);
        Assert.Same(row.OcoSecond, row.Target!.Leg);
    }

    [Fact]
    public void ASellRowTakesTheLowerTriggerAsTheStopLoss()
    {
        Gtt row = Row("LMT_SOB_O", ("x", "1430"), ("y", "1170"));

        Assert.Same(row.OcoSecond, row.StopLoss!.Leg);
        Assert.Same(row.OcoFirst, row.Target!.Leg);
    }

    [Fact]
    public void TriggersEqualAsNumbersGiveNoSide()
    {
        Gtt row = Row("LMT_BOS_O", ("x", "1400.00"), ("y", "1400"));

        Assert.True(row.IsOco);
        Assert.Null(row.StopLoss);
        Assert.Null(row.Target);
    }

    [Theory]
    [InlineData("x", "x")]
    [InlineData("x", "z")]
    public void ARepeatedOrMissingSlotGivesNoSide(string first, string second)
    {
        Gtt row = Row("LMT_BOS_O", (first, "1430"), (second, "1170"));

        Assert.Null(row.StopLoss);
        Assert.Null(row.Target);
    }

    [Fact]
    public void APlainGttRowIsNotAnOco()
    {
        Gtt row = Row("LTP_A_O", ("x", "1430"), ("y", "1170"));

        Assert.False(row.IsOco);
        Assert.Null(row.StopLoss);
        Assert.Null(row.Target);
    }

    [Fact]
    public void ARowWithoutAnAlertTypeIsNotAnOco()
    {
        var wire = new OrderedMap();
        wire.Set("al_id", "1");
        var row = Gtt.Parse(wire, ParseContext.Default);

        Assert.False(row.IsOco);
        Assert.Null(row.StopLoss);
    }

    private static Gtt Row(string alertType, params (string Name, string Value)[] triggers)
    {
        var wire = new OrderedMap();
        wire.Set("al_id", "26111800000001");
        wire.Set("ai_t", alertType);
        wire.Set("oivariable", triggers.Select(t =>
        {
            var item = new OrderedMap();
            item.Set("var_name", t.Name);
            item.Set("d", t.Value);
            return (object?)item;
        }).ToArray());
        wire.Set("place_order_params", Leg("1440"));
        wire.Set("place_order_params_leg2", Leg("1160"));
        return Gtt.Parse(wire, ParseContext.Default);
    }

    private static OrderedMap Leg(string price)
    {
        var leg = new OrderedMap();
        leg.Set("trantype", "B");
        leg.Set("prctyp", "LMT");
        leg.Set("qty", "1");
        leg.Set("prc", price);
        return leg;
    }
}

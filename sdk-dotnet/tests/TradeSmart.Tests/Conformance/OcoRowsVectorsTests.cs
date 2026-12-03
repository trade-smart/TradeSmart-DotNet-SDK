using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// <c>oco_rows.json</c> (contract §2.9 "Reading back"): <c>input.row</c> parsed as a <see cref="Gtt"/> (<c>pending</c>)
/// or a <see cref="TriggeredGtt"/> (<c>triggered</c>) and compared field by field: the alert id,
/// <see cref="Gtt.IsOco"/>, the two legs, the trigger list and the two sides. Decimal strings compare as numbers
/// (<c>decimal_abs</c> 0); a side's trigger value also keeps the wire digits. An expected <see langword="null"/> trigger
/// list is an empty list in .NET (model lists are never null).
/// </summary>
public sealed class OcoRowsVectorsTests
{
    private static readonly VectorFile File = VectorFiles.Load("oco_rows.json");

    public static TheoryData<string> Cases() => [.. File.Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Vector(string name)
    {
        VectorCase c = File.Cases.Single(item => item.Name == name);
        var input = (OrderedMap)c.Input!;
        var expected = (OrderedMap)c.Expected!;
        var row = (OrderedMap)input["row"]!;
        Row parsed = (string)input["list"]! switch
        {
            "pending" => Of(Gtt.Parse(row, ParseContext.Default)),
            "triggered" => Of(TriggeredGtt.Parse(row, ParseContext.Default)),
            string other => throw new InvalidOperationException("unknown list " + other),
        };

        Assert.Equal((string?)expected["alert_id"], parsed.AlertId);
        Assert.Equal((bool)expected["is_oco"]!, parsed.IsOco);
        AssertLeg(parsed.First, expected["oco_first"] as OrderedMap);
        AssertLeg(parsed.Second, expected["oco_second"] as OrderedMap);
        AssertTriggers(parsed.Triggers, expected["oco_triggers"] as IReadOnlyList<object?>);
        AssertSide(parsed, parsed.StopLoss, expected["stop_loss"] as OrderedMap);
        AssertSide(parsed, parsed.Target, expected["target"] as OrderedMap);
    }

    [Fact]
    public void TheTriggeredRowHasTheSameReaders()
    {
        var row = (OrderedMap)((OrderedMap)File.Cases.First(c => ((OrderedMap)c.Input!)["list"] as string == "triggered").Input!)["row"]!;
        var gtt = TriggeredGtt.Parse(row, ParseContext.Default);

        Assert.True(gtt.IsOco);
        Assert.Same(gtt.OcoFirst, gtt.StopLoss!.Leg);
        Assert.Same(gtt.OcoSecond, gtt.Target!.Leg);
    }

    private static Row Of(Gtt gtt) =>
        new(gtt.AlertId, gtt.IsOco, gtt.OcoFirst, gtt.OcoSecond, gtt.OcoTriggers, gtt.StopLoss, gtt.Target);

    private static Row Of(TriggeredGtt gtt) =>
        new(gtt.AlertId, gtt.IsOco, gtt.OcoFirst, gtt.OcoSecond, gtt.OcoTriggers, gtt.StopLoss, gtt.Target);

    private static void AssertLeg(OcoLegRow? leg, OrderedMap? want)
    {
        if (want is null)
        {
            Assert.Null(leg);
            return;
        }

        Assert.NotNull(leg);
        Assert.Equal(
            want["quantity"] is JsonNumber quantity ? long.Parse(quantity.Text, CultureInfo.InvariantCulture) : null,
            leg.Quantity);
        AssertDecimal(leg.Price, want["price"]);
        AssertDecimal(leg.TriggerPrice, want["trigger_price"]);
    }

    private static void AssertTriggers(IReadOnlyList<OcoTrigger> triggers, IReadOnlyList<object?>? want)
    {
        if (want is null)
        {
            Assert.Empty(triggers);
            return;
        }

        Assert.Equal(want.Count, triggers.Count);
        for (int i = 0; i < want.Count; i++)
        {
            var item = (OrderedMap)want[i]!;
            Assert.Equal((string?)item["var_name"], triggers[i].VarName);
            AssertDecimal(triggers[i].TriggerValue, item["trigger_value"]);
        }
    }

    private static void AssertSide(Row row, OcoSide? side, OrderedMap? want)
    {
        if (want is null)
        {
            Assert.Null(side);
            return;
        }

        Assert.NotNull(side);
        OcoLegRow? leg = (string)want["leg"]! switch
        {
            "first" => row.First,
            "second" => row.Second,
            string other => throw new InvalidOperationException("unknown leg " + other),
        };
        Assert.Same(leg, side.Leg);
        AssertDecimal(side.TriggerValue, want["trigger_value"]);
        // The wire digits are kept, not only the value.
        Assert.Equal((string)want["trigger_value"]!, Decimals.Plain(side.TriggerValue));
    }

    private static void AssertDecimal(decimal? actual, object? want)
    {
        if (want is null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.Equal(decimal.Parse((string)want, NumberStyles.Float, CultureInfo.InvariantCulture), actual);
    }

    private sealed record Row(
        string? AlertId,
        bool IsOco,
        OcoLegRow? First,
        OcoLegRow? Second,
        IReadOnlyList<OcoTrigger> Triggers,
        OcoSide? StopLoss,
        OcoSide? Target);
}

using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Slicing;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>slice_plan.json</c> (contract §5.7): the slices <see cref="SlicePlanner.Plan"/> makes, or the
/// refusal (Python's <c>ValueError</c> is .NET's <see cref="ArgumentException"/>) before anything is sent. The planner
/// takes <see cref="long"/> quantities and an <see cref="int"/> slice cap: a fractional or boolean argument cannot be
/// written in C# and is skipped through <see cref="Skips"/>. The exchange does not change the sizing (the rule is the
/// same on every exchange, MCX included), so the planner does not take it.
/// </summary>
public sealed class SlicePlanVectorsTests
{
    private const string FileName = "slice_plan.json";

    private static readonly VectorFile File = VectorFiles.Load(FileName);

    public static TheoryData<string> CaseNames() => [.. File.Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase c = File.Cases.Single(item => item.Name == name);
        var input = (OrderedMap)c.Input!;
        long quantity = 0, lotSize = 0;
        int slices = 0;
        long? maxSliceQuantity = null, freeze = null;
        Exception? error = Record.Exception(() =>
        {
            quantity = Whole(input["quantity"], "quantity");
            lotSize = Whole(input["lot_size"], "lot_size");
            slices = checked((int)Whole(input["max_slices"], "max_slices"));
            maxSliceQuantity = input["max_slice_quantity"] is { } maxSlice ? Whole(maxSlice, "max_slice_quantity") : null;
            freeze = input["freeze_quantity"] is { } freezeValue ? Whole(freezeValue, "freeze_quantity") : null;
        });
        if (error is InexpressibleArgumentException)
        {
            Skips.Skip(FileName, name);
        }

        Skips.Ran(FileName, name);
        Assert.Null(error);
        if (c.Expected is OrderedMap refusal)
        {
            Assert.Equal("ValueError", refusal["error"]);
            Assert.ThrowsAny<ArgumentException>(
                () => SlicePlanner.Plan(quantity, lotSize, freeze, maxSliceQuantity, slices));
            return;
        }

        long[] expected = [.. ((IReadOnlyList<object?>)c.Expected!).Select(item => Whole(item, "expected"))];
        Assert.Equal(expected, SlicePlanner.Plan(quantity, lotSize, freeze, maxSliceQuantity, slices));
    }

    /// <summary>
    /// A JSON integer as a <see cref="long"/> (the planner's parameter type); a boolean or a fraction has no C# form and
    /// throws <see cref="InexpressibleArgumentException"/>.
    /// </summary>
    private static long Whole(object? value, string key) =>
        value is JsonNumber number
        && decimal.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d)
        && d == decimal.Truncate(d)
            ? (long)d
            : throw new InexpressibleArgumentException(key);
}

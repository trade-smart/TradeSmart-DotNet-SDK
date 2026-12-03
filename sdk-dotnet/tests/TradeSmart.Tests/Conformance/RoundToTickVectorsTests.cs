using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>round_to_tick.json</c> (contract §2.7). String inputs go through the <see cref="string"/>
/// overload; JSON numbers are what a caller writes as a <see cref="double"/> literal, so they go through the
/// <see cref="double"/> overload. The result is compared as invariant text.
/// </summary>
public sealed class RoundToTickVectorsTests
{
    private const string File = "round_to_tick.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        object? price = input["price"];
        object? tick = input["tick_size"];

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ValueError", error);
            Assert.ThrowsAny<ArgumentException>(() => Round(price, tick));
            return;
        }

        Assert.Equal(expected["result"], Decimals.Plain(Round(price, tick)));
    }

    [Fact]
    public void TheDecimalOverloadRoundsHalfAwayFromZeroWithTheTickPlaces()
    {
        Assert.Equal("-100.10", Text(Prices.RoundToTick(-100.075m, 0.05m)));
        Assert.Equal("1250", Text(Prices.RoundToTick(1234m, 50m)));
        Assert.Equal("100.0", Text(Prices.RoundToTick(100.04m, 0.100m)));
        Assert.Equal("100.05", Text(Prices.RoundToTick(100.025m, 0.05m)));
        Assert.Equal("83.1225", Text(Prices.RoundToTick(83.12345m, 0.0025m)));
    }

    [Fact]
    public void IntegerArgumentsCompileAndRoundLikeDecimals()
    {
        // (int, int) would be ambiguous between the decimal and double overloads without the (long, long) one.
        Assert.Equal("1235", Text(Prices.RoundToTick(1234, 5)));
        Assert.Equal("1250", Text(Prices.RoundToTick(1234L, 50L)));
        Assert.Equal("-1235", Text(Prices.RoundToTick(-1233, 5)));
        Assert.Equal("0", Text(Prices.RoundToTick(-2, 5)));
        Assert.Equal(
            "9223372036854775805", Text(Prices.RoundToTick(long.MaxValue, 5L)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Prices.RoundToTick(100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Prices.RoundToTick(100L, -5L));
    }

    [Fact]
    public void APriceNearDecimalsDigitLimitKeepsItsValue()
    {
        // 1e25 at tick 0.0025 needs 30 digits with the tick's 4 places; decimal keeps the value with fewer places.
        decimal rounded = Prices.RoundToTick(10_000_000_000_000_000_000_000_000m, 0.0025m);

        Assert.Equal(10_000_000_000_000_000_000_000_000m, rounded);
        Assert.Equal("10000000000000000000000000.000", Text(rounded));
    }

    [Fact]
    public void ANegativePriceThatRoundsToZeroIsZero() =>
        Assert.Equal("0.00", Text(Prices.RoundToTick(-0.01m, 0.05m)));

    [Fact]
    public void ADoubleIsReadThroughItsShortestTextNotItsBinaryExpansion()
    {
        Assert.Equal("1586.05", Text(Prices.RoundToTick(1584.45 * 1.001, 0.05)));
        Assert.Equal("0.30", Text(Prices.RoundToTick(0.1 + 0.2, 0.05)));
        Assert.Equal("100.05", Text(Prices.RoundToTick(100.025, 0.05)));
    }

    [Fact]
    public void ATickOfZeroOrBelowIsOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Prices.RoundToTick(100m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Prices.RoundToTick(100m, -0.05m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Prices.RoundToTick(100.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Prices.RoundToTick("100", "-7.77"));
    }

    [Fact]
    public void BadInputsAreRefusedWithoutTheValueInTheMessage()
    {
        Assert.ThrowsAny<ArgumentException>(() => Prices.RoundToTick(double.NaN, 0.05));
        Assert.ThrowsAny<ArgumentException>(() => Prices.RoundToTick(100.0, double.PositiveInfinity));
        Assert.ThrowsAny<ArgumentException>(() => Prices.RoundToTick(1e300, 0.05));
        var text = Assert.ThrowsAny<ArgumentException>(() => Prices.RoundToTick("hunter2.5x", "0.05"));
        Assert.DoesNotContain("hunter", text.Message, StringComparison.Ordinal);
        var tick = Assert.ThrowsAny<ArgumentException>(() => Prices.RoundToTick("100", "-7.77"));
        Assert.DoesNotContain("7.77", tick.Message, StringComparison.Ordinal);
        var range = Assert.ThrowsAny<ArgumentException>(() => Prices.RoundToTick(79228162514264337593543950335m, 0.0025m));
        Assert.DoesNotContain("7922816", range.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => Prices.RoundToTick(null!, "0.05"));
    }

    [Fact]
    public void TheResultIsTheSameUnderEveryMachineCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            foreach (string name in new[] { "de-DE", "hi-IN", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal("100.05", Text(Prices.RoundToTick("100.03", "0.05")));
                Assert.Equal("1586.05", Text(Prices.RoundToTick(1586.03445, 0.05)));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    private static string Text(decimal value) => Decimals.Plain(value);

    private static decimal Round(object? price, object? tick)
    {
        if (price is JsonNumber p && tick is JsonNumber t)
        {
            return Prices.RoundToTick(
                double.Parse(p.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
                double.Parse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        return Prices.RoundToTick((string)price!, (string)tick!);
    }
}

using System.Globalization;
using TradeSmartOnline.Sdk.Analytics;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;
using MaxPainResult = TradeSmartOnline.Sdk.Analytics.MaxPain;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The analytics functions beyond the vectors (contract §11.1-11.3, §11.5): the <c>by</c> refusal, null arguments,
/// Python's 28-digit decimal division, numeric strike keys, the snapshot helpers on <see cref="OptionChainSnapshot"/>,
/// the stream snapshot shape, and the generated result records.
/// </summary>
public sealed class AnalyticsTests
{
    private static ChainRow Row(decimal strike, string type, decimal? oi, decimal? volume = null) =>
        new(strike, type, "SYNTHETIC", "1", null, oi, volume, null, null, null, null, null);

    private static readonly ChainRow[] Chain =
    [
        Row(100m, "CE", 50m, 1m), Row(100m, "PE", 10m, 3m),
        Row(110m, "CE", 30m, 2m), Row(110m, "PE", 40m, 1m),
        Row(120m, "CE", 10m, 3m), Row(120m, "PE", 60m, 1m),
    ];

    private static OptionChainSnapshot Snapshot(IReadOnlyList<ChainRow> rows) =>
        new("NFO", "NIFTY", new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(5.5)), rows, []);

    [Theory]
    [InlineData("price", "by must be 'oi' or 'volume', not 'price' (Parameter 'by')")]
    [InlineData("OI", "by must be 'oi' or 'volume', not 'OI' (Parameter 'by')")]
    [InlineData(" oi", "by must be 'oi' or 'volume', not ' oi' (Parameter 'by')")]
    [InlineData("", "by must be 'oi' or 'volume', not '' (Parameter 'by')")]
    [InlineData(null, "by must be 'oi' or 'volume', not null (Parameter 'by')")]
    public void PcrRefusesAnyOtherBy(string? by, string message)
    {
        ArgumentException e = Assert.Throws<ArgumentException>(() => Analytics.Analytics.Pcr(Chain, by!));

        Assert.Equal("by", e.ParamName);
        Assert.Equal(message, e.Message);
        Assert.Equal(message, Assert.Throws<ArgumentException>(() => Snapshot(Chain).Pcr(by!)).Message);
    }

    [Fact]
    public void PcrIsByOpenInterestByDefault()
    {
        // Python: Decimal(110) / Decimal(90) and Decimal(5) / Decimal(6) in the default 28-digit context.
        Assert.Equal(1.222222222222222222222222222m, Analytics.Analytics.Pcr(Chain));
        Assert.Equal(0.8333333333333333333333333333m, Analytics.Analytics.Pcr(Chain, "volume"));
    }

    [Theory]
    [InlineData("1", "3", "0.3333333333333333333333333333")]
    [InlineData("4", "3", "1.333333333333333333333333333")]
    [InlineData("2", "3", "0.6666666666666666666666666667")]
    [InlineData("200000", "3", "66666.66666666666666666666667")]
    [InlineData("1", "8", "0.125")]
    [InlineData("10", "4", "2.5")]
    [InlineData("1.50", "1", "1.50")]
    [InlineData("3", "1.5", "2")]
    [InlineData("0", "7", "0")]
    [InlineData("1", "0.0000003", "3333333.333333333333333333333")]
    [InlineData("12345678901234567890123456789", "1", "12345678901234567890123456790")]
    public void PcrDividesToTwentyEightSignificantDigitsHalfEvenAsPython(string puts, string calls, string expected)
    {
        decimal p = decimal.Parse(puts, CultureInfo.InvariantCulture);
        decimal c = decimal.Parse(calls, CultureInfo.InvariantCulture);

        decimal? pcr = Analytics.Analytics.Pcr([Row(1m, "PE", p), Row(1m, "CE", c)]);

        Assert.NotNull(pcr);
        Assert.Equal(expected, pcr.Value.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void APcrBelowOneTenthIsRoundedToTwentyEightDecimalPlaces()
    {
        // Python gives 0.03333333333333333333333333333 (28 significant digits); a decimal holds 28 places.
        decimal? pcr = Analytics.Analytics.Pcr([Row(1m, "PE", 1m), Row(1m, "CE", 30m)]);

        Assert.Equal("0.0333333333333333333333333333", pcr!.Value.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void PcrTiesRoundToEven()
    {
        // 2.5 at the 29th significant digit: half-even keeps the even 28th digit (Python's default context).
        decimal? even = Analytics.Analytics.Pcr([Row(1m, "PE", 1000000000000000000000000004.5m * 2), Row(1m, "CE", 20m)]);
        decimal? odd = Analytics.Analytics.Pcr([Row(1m, "PE", 1000000000000000000000000003.5m * 2), Row(1m, "CE", 20m)]);

        Assert.Equal("100000000000000000000000000.4", even!.Value.ToString(CultureInfo.InvariantCulture));
        Assert.Equal("100000000000000000000000000.4", odd!.Value.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void NullRowsAreRefused()
    {
        Assert.Equal("rows", Assert.Throws<ArgumentNullException>(() => Analytics.Analytics.Pcr(null!)).ParamName);
        Assert.Equal("rows", Assert.Throws<ArgumentNullException>(() => Analytics.Analytics.MaxPain(null!)).ParamName);
        IReadOnlyDictionary<string, string>? noTicks = null;
        IReadOnlyDictionary<string, object?>? noValues = null;
        Assert.Equal(
            "snapshot",
            Assert.Throws<ArgumentNullException>(() => Analytics.Analytics.BuildupFromSnapshot(noTicks!)).ParamName);
        Assert.Equal(
            "snapshot",
            Assert.Throws<ArgumentNullException>(() => Analytics.Analytics.BuildupFromSnapshot(noValues!)).ParamName);
    }

    [Fact]
    public void ClassifyBuildupTakesChangesOfAnyNumberType()
    {
        Assert.Equal(Buildup.LONG_BUILDUP, Analytics.Analytics.ClassifyBuildup(1.5, 200.0));
        Assert.Equal(Buildup.LONG_BUILDUP, Analytics.Analytics.ClassifyBuildup(1.5, 200)); // T is double
        Assert.Equal(Buildup.SHORT_COVERING, Analytics.Analytics.ClassifyBuildup(5, -3));
        Assert.Equal(Buildup.SHORT_BUILDUP, Analytics.Analytics.ClassifyBuildup(-2L, 1_500L));
        Assert.Equal(Buildup.LONG_UNWINDING, Analytics.Analytics.ClassifyBuildup(-0.25f, -1f));
        Assert.Equal(Buildup.NEUTRAL, Analytics.Analytics.ClassifyBuildup(0.0, 1.0));
        Assert.Equal(Buildup.NEUTRAL, Analytics.Analytics.ClassifyBuildup((double?)null, 1.0));
        double? computed = 2.0 - 1.0;
        Assert.Equal(Buildup.LONG_BUILDUP, Analytics.Analytics.ClassifyBuildup(computed, computed));

        // decimal calls still compile, unambiguously, with the same results (nulls bind to the decimal? overload)
        decimal? price = 1.5m;
        Assert.Equal(Buildup.LONG_BUILDUP, Analytics.Analytics.ClassifyBuildup(price, 200m));
        Assert.Equal(Buildup.LONG_BUILDUP, Analytics.Analytics.ClassifyBuildup(1.5m, 200));
        Assert.Equal(Buildup.NEUTRAL, Analytics.Analytics.ClassifyBuildup(null, null));
    }

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(1.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(1.0, double.NegativeInfinity)]
    [InlineData(-1.0, double.NegativeInfinity)]
    public void ANonFiniteChangeIsNeutral(double price, double oi)
    {
        Assert.Equal(Buildup.NEUTRAL, Analytics.Analytics.ClassifyBuildup(price, oi));
        Assert.Equal(Buildup.NEUTRAL, Analytics.Analytics.ClassifyBuildup((float)price, (float)oi));
        Assert.Equal(Buildup.NEUTRAL, Analytics.Analytics.ClassifyBuildup((Half)price, (Half)oi));
    }

    [Fact]
    public void BuildupFromSnapshotTakesNumbersAndTextAndReadsBooleansAsMissing()
    {
        var numbers = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["lp"] = 105.5,
            ["c"] = 100,
            ["oi"] = 1200L,
            ["poi"] = 1000m,
            ["ts"] = new object(),
        };
        Assert.Equal(
            new BuildupReading(Buildup.LONG_BUILDUP, 5.5m, 200m, "previous_close_and_previous_oi"),
            Analytics.Analytics.BuildupFromSnapshot(numbers));

        var mixed = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["lp"] = true,
            ["c"] = "100",
            ["oi"] = " 1200 ",
            ["poi"] = 1000f,
        };
        Assert.Equal(
            new BuildupReading(Buildup.NEUTRAL, null, 200m, "previous_close_and_previous_oi"),
            Analytics.Analytics.BuildupFromSnapshot(mixed));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e300)] // beyond decimal's range
    public void ANonFiniteOrHugeSnapshotNumberIsMissing(double lp)
    {
        BuildupReading reading = Analytics.Analytics.BuildupFromSnapshot(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["lp"] = lp, ["c"] = 1, ["oi"] = 2, ["poi"] = 1 });

        Assert.Null(reading.PriceChange);
        Assert.Equal(1m, reading.OiChange);
        Assert.Equal(Buildup.NEUTRAL, reading.State);
    }

    [Fact]
    public void ASnapshotDoubleIsReadAsItsShortestDecimalText()
    {
        // 0.1 + 0.2 is 0.30000000000000004 as a double: the shortest text that reads back as the same double.
        BuildupReading reading = Analytics.Analytics.BuildupFromSnapshot(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["lp"] = 0.1 + 0.2, ["c"] = 0.1, ["oi"] = 2, ["poi"] = 1 });

        Assert.Equal(0.20000000000000004m, reading.PriceChange);
    }

    [Fact]
    public void MaxPainTreatsNumericallyEqualStrikesAsOneCandidate()
    {
        MaxPainResult? result = Analytics.Analytics.MaxPain(
        [
            Row(24000m, "CE", 10m), Row(24000.00m, "PE", 10m), Row(24100.0m, "CE", 10m), Row(24100m, "PE", 10m),
        ]);

        Assert.NotNull(result);
        Assert.Equal([24000m, 24100m], result.Payouts.Keys);
        Assert.Equal(1000m, result.Payouts[24000.000m]);
        Assert.Equal(1000m, result.Payouts[24100m]);
        Assert.Equal(24000m, result.Strike);
    }

    [Fact]
    public void TheSnapshotHelpersDelegateToTheFunctions()
    {
        OptionChainSnapshot snapshot = Snapshot(Chain);

        Assert.Equal(Analytics.Analytics.Pcr(Chain), snapshot.Pcr());
        Assert.Equal(Analytics.Analytics.Pcr(Chain, "volume"), snapshot.Pcr("volume"));
        Assert.Equal(Analytics.Analytics.MaxPain(Chain), snapshot.MaxPain());
        Assert.Equal(110m, snapshot.MaxPain()!.Strike);
        Assert.Null(Snapshot([]).Pcr());
        Assert.Null(Snapshot([]).MaxPain());
    }

    [Fact]
    public void BuildupFromSnapshotTakesTheStreamSnapshotAsIs()
    {
        // The stream's Snapshot(key) is an IReadOnlyDictionary<string, string>: it is passed without a cast.
        IReadOnlyDictionary<string, string> streamSnapshot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["lp"] = "105.5",
            ["c"] = "100.0",
            ["oi"] = "1200",
            ["poi"] = "1000",
            ["ts"] = "x",
        };

        BuildupReading reading = Analytics.Analytics.BuildupFromSnapshot(streamSnapshot);

        Assert.Equal(new BuildupReading(Buildup.LONG_BUILDUP, 5.5m, 200m, "previous_close_and_previous_oi"), reading);
    }

    [Theory]
    [InlineData(" 105.5 ", "100", "5.5")] // Python's str.strip() white space
    [InlineData("1.055e2", "100", "5.5")]
    [InlineData("+105.5", "100", "5.5")]
    [InlineData("1e1001", "100", null)] // beyond the SDK's decimal grammar: missing
    [InlineData("79228162514264337593543950335", "-79228162514264337593543950335", null)] // overflows: missing
    [InlineData("-Infinity", "100", null)]
    [InlineData("１０５", "100", null)] // non-ASCII digits
    [InlineData("0x10", "100", null)]
    public void SnapshotValuesAreReadInTheSdkDecimalGrammar(string lp, string c, string? priceChange)
    {
        BuildupReading reading = Analytics.Analytics.BuildupFromSnapshot(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["lp"] = lp, ["c"] = c, ["oi"] = "2", ["poi"] = "1" });

        Assert.Equal(priceChange is null ? null : decimal.Parse(priceChange, CultureInfo.InvariantCulture), reading.PriceChange);
        Assert.Equal(1m, reading.OiChange);
        Assert.Equal(priceChange is null ? Buildup.NEUTRAL : Buildup.LONG_BUILDUP, reading.State);
    }

    [Theory]
    [InlineData(1, 1, Buildup.LONG_BUILDUP)]
    [InlineData(1, -1, Buildup.SHORT_COVERING)]
    [InlineData(-1, 1, Buildup.SHORT_BUILDUP)]
    [InlineData(-1, -1, Buildup.LONG_UNWINDING)]
    [InlineData(0, 1, Buildup.NEUTRAL)]
    [InlineData(1, 0, Buildup.NEUTRAL)]
    public void ClassifyBuildupFollowsTheSignTable(int price, int oi, Buildup expected) =>
        Assert.Equal(expected, Analytics.Analytics.ClassifyBuildup(price * 0.0000000000000000000000000001m, oi * 79228162514264337593543950335m));

    [Fact]
    public void MaxPainRecordCopiesAndOrdersItsPayoutsAndComparesNumerically()
    {
        var source = new Dictionary<decimal, decimal> { [120m] = 3m, [100m] = 1m, [110m] = 2m };
        var result = new MaxPainResult(100m, source);
        source[90m] = 0m;

        Assert.Equal([100m, 110m, 120m], result.Payouts.Keys);
        Assert.Equal([1m, 2m, 3m], result.Payouts.Values);
        Assert.False(result.Payouts.ContainsKey(90m));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<decimal, decimal>)result.Payouts)[90m] = 0m);

        var sameNumbers = new MaxPainResult(100.0m, new Dictionary<decimal, decimal> { [100.00m] = 1.0m, [110.0m] = 2m, [120m] = 3.000m });
        Assert.Equal(result, sameNumbers);
        Assert.Equal(result.GetHashCode(), sameNumbers.GetHashCode());
        Assert.NotEqual(result, new MaxPainResult(100m, new Dictionary<decimal, decimal> { [100m] = 1m, [110m] = 2m }));
        Assert.NotEqual(result, new MaxPainResult(110m, source.Where(e => e.Key != 90m).ToDictionary()));
        Assert.Equal("payouts", Assert.Throws<ArgumentNullException>(() => new MaxPainResult(1m, null!)).ParamName);
    }

    [Fact]
    public void MaxPainRecordKeepsTheLastOfNumericallyEqualKeysFromADictionaryWithItsOwnComparer()
    {
        // A caller's dictionary that tells 24000 from 24000.00 (by text) holds both; the record's numeric keys merge them,
        // the later one winning, and nothing throws.
        var source = new Dictionary<decimal, decimal>(new ByText());
        source.Add(24000m, 1m);
        source.Add(24000.00m, 2m);
        source.Add(23900m, 5m);

        var result = new MaxPainResult(24000m, source);

        Assert.Equal([23900m, 24000m], result.Payouts.Keys);
        Assert.Equal(source.Last(e => e.Key == 24000m).Value, result.Payouts[24000m]);
    }

    [Fact]
    public void BuildupReadingKeepsItsFieldsAndRefusesANullBasis()
    {
        var reading = new BuildupReading(Buildup.SHORT_BUILDUP, -4.5m, null, "since_open");

        Assert.Equal((Buildup.SHORT_BUILDUP, -4.5m, (decimal?)null, "since_open"), (reading.State, reading.PriceChange, reading.OiChange, reading.Basis));
        Assert.Equal(new BuildupReading(Buildup.SHORT_BUILDUP, -4.50m, null, "since_open"), reading);
        Assert.NotEqual(new BuildupReading(Buildup.SHORT_BUILDUP, -4.5m, null, "previous_close_and_previous_oi"), reading);
        Assert.Equal("basis", Assert.Throws<ArgumentNullException>(() => new BuildupReading(Buildup.NEUTRAL, null, null, null!)).ParamName);
    }

    /// <summary>Keys equal only when their text is (<c>24000</c> and <c>24000.00</c> differ).</summary>
    private sealed class ByText : IEqualityComparer<decimal>
    {
        public bool Equals(decimal x, decimal y) =>
            x.ToString(CultureInfo.InvariantCulture) == y.ToString(CultureInfo.InvariantCulture);

        public int GetHashCode(decimal obj) => obj.ToString(CultureInfo.InvariantCulture).GetHashCode(StringComparison.Ordinal);
    }
}

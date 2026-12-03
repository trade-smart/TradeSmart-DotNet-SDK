using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Options;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>carry_forward.json</c> (contract §10.3): the forward within the file's tolerance,
/// <c>|got − expected| ≤ abs + rel·|expected|</c>; <c>same_expiry_future</c> exact; an absent <c>dividend_yield</c> is
/// 0. An <c>option_forward</c> case reads its <c>now</c> from a <see cref="FakeClock"/> set to the case's instant. The
/// contract's <c>ValueError</c> is <see cref="ArgumentException"/>.
/// </summary>
public sealed class CarryForwardVectorsTests
{
    private const string File = "carry_forward.json";

    private const string OverflowStart = "rate - dividendYield is out of range: ";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorFile file = VectorFiles.Load(File);
        VectorCase vector = file.Cases.Single(c => c.Name == name);
        (double Abs, double Rel) tolerance = GreeksVectors.Tolerance(file);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        double q = GreeksVectors.Optional(input, "dividend_yield") ?? 0.0;
        double futurePrice = GreeksVectors.Required(input, "future_price");
        double rate = GreeksVectors.Required(input, "rate");

        (double Forward, bool? SameExpiry) Run()
        {
            switch ((string)input["function"]!)
            {
                case "carry_adjusted_forward":
                    double forward = Carry.AdjustedForward(
                        futurePrice,
                        rate,
                        GreeksVectors.Required(input, "future_years"),
                        GreeksVectors.Required(input, "option_years"),
                        q);
                    return (forward, null);
                case "option_forward":
                    Carry.Forward carried = Carry.OptionForward(
                        (string)input["exchange"]!,
                        Date(input["option_expiry"]),
                        Date(input["future_expiry"]),
                        futurePrice,
                        rate,
                        q,
                        new FakeClock(Instant(input["now"])).GetUtcNow(),
                        input["expiry_time"] is string time ? TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture) : null);
                    return (carried.Value, carried.SameExpiryFuture);
                default:
                    throw new InvalidDataException("unknown function in " + name);
            }
        }

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ValueError", error);
            Assert.Equal(["error"], expected.Keys);
            ArgumentException e = Assert.Throws<ArgumentException>(() => Run());
            Assert.StartsWith(OverflowStart, e.Message, StringComparison.Ordinal);
            Assert.Equal("rate", e.ParamName);
            return;
        }

        (double actual, bool? sameExpiry) = Run();
        if (sameExpiry is null)
        {
            Assert.Equal(["forward"], expected.Keys);
        }
        else
        {
            Assert.Equal(["forward", "same_expiry_future"], expected.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(expected["same_expiry_future"], sameExpiry);
        }

        GreeksVectors.AssertClose("forward", actual, expected["forward"], tolerance);
    }

    [Fact]
    public void TheOverflowMessageNamesTheInputsInShortestForm()
    {
        ArgumentException e = Assert.Throws<ArgumentException>(() => Carry.AdjustedForward(100, -1e6, 1, 0, 0));

        Assert.Equal(
            "rate - dividendYield is out of range: exp(-(rate - dividendYield) * (futureYears - optionYears)) overflows"
            + " a float (rate=-1000000, dividendYield=0, futureYears=1, optionYears=0) (Parameter 'rate')",
            e.Message);
    }

    [Theory]
    [InlineData(double.NegativeInfinity, 1.0, 0.0)] // an infinite rate
    [InlineData(0.065, 1.0, double.PositiveInfinity)] // an infinite yield
    [InlineData(-0.5, double.PositiveInfinity, 0.0)] // an infinite year count
    public void AnInfiniteExponentIsRefusedLikeAnOverflowingOne(double rate, double futureYears, double dividendYield)
    {
        ArgumentException e = Assert.Throws<ArgumentException>(
            () => Carry.AdjustedForward(100, rate, futureYears, 0, dividendYield));

        Assert.Equal("rate", e.ParamName);
        Assert.StartsWith(OverflowStart, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANaNInputGivesNaNAndAnInfiniteNegativeExponentGivesZero()
    {
        Assert.True(double.IsNaN(Carry.AdjustedForward(100, double.NaN, 1, 0, 0)));
        Assert.True(double.IsNaN(Carry.AdjustedForward(double.NaN, 0.065, 1, 0, 0)));
        Assert.Equal(0.0, Carry.AdjustedForward(100, double.PositiveInfinity, 1, 0, 0));

        // An infinite rate or yield over no carry period: ∞ · 0 is NaN, not refused.
        Assert.True(double.IsNaN(Carry.AdjustedForward(100, double.PositiveInfinity, 0.25, 0.25, 0)));
        Assert.True(double.IsNaN(Carry.AdjustedForward(100, 0.065, 0.25, 0.25, double.NegativeInfinity)));
    }

    [Fact]
    public void TheOverflowMessageIsTheSameUnderEveryMachineCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            string invariant = Assert.Throws<ArgumentException>(() => Carry.AdjustedForward(100, 0.002, 2.5e17, 0.5, 1.5e23)).Message;
            foreach (string culture in new[] { "de-DE", "hi-IN", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Assert.Equal(
                    invariant,
                    Assert.Throws<ArgumentException>(() => Carry.AdjustedForward(100, 0.002, 2.5e17, 0.5, 1.5e23)).Message);
            }

            Assert.Contains("(rate=0.002, dividendYield=1.5E+23, futureYears=2.5E+17, optionYears=0.5)", invariant, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void AnUnderflowingFactorGivesZeroAndANonFiniteInputANonFiniteForward()
    {
        Assert.Equal(0.0, Carry.AdjustedForward(24200, 1e6, 0.2, 0.1, 0));
        Assert.True(double.IsNaN(Carry.AdjustedForward(double.NaN, 0.065, 0.2, 0.1, 0)));
        Assert.True(double.IsPositiveInfinity(Carry.AdjustedForward(1e308, -1, 2, 0, 0)));
    }

    [Fact]
    public void TheOptionForwardUsesTheExpiryTimeOverrideForBothExpiries()
    {
        DateTimeOffset now = Instant("2026-11-12T10:00:00+05:30");
        var option = new DateOnly(2026, 11, 26);
        var future = new DateOnly(2026, 12, 31);

        Carry.Forward forward = Carry.OptionForward("NSE", option, future, 24200.0, 0.065, 0.0, now, new TimeOnly(15, 30));

        Assert.False(forward.SameExpiryFuture);
        Assert.Equal(Carry.OptionForward("NFO", option, future, 24200.0, 0.065, 0.0, now, null), forward);
    }

    [Fact]
    public void TheOptionForwardRefusesAnExchangeWithoutACloseAndNoExpiryTime()
    {
        DateTimeOffset now = Instant("2026-11-12T10:00:00+05:30");

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => Carry.OptionForward("NSE", new DateOnly(2026, 11, 26), new DateOnly(2026, 12, 31), 24200.0, 0.065, 0.0, now, null));

        Assert.Equal("exchange", e.ParamName);
    }

    [Fact]
    public void YearsBetweenIsOnA365DayBasisAndNegativeBackwards()
    {
        DateTimeOffset start = Instant("2026-11-12T10:00:00+05:30");

        Assert.Equal(1.0, Carry.YearsBetween(start, start.AddDays(365)));
        Assert.Equal(-1.0 / (365 * 86_400), Carry.YearsBetween(start, start.AddSeconds(-1)));
        Assert.Equal(0.0, Carry.YearsBetween(start, start.ToUniversalTime()));
    }

    private static DateOnly Date(object? value) =>
        DateOnly.ParseExact((string)value!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Instant(object? value) =>
        DateTimeOffset.ParseExact((string)value!, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
}

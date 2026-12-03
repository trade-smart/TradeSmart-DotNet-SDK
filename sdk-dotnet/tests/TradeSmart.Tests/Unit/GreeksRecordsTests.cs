using TradeSmartOnline.Sdk.Greeks;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The Greeks result records (contract §10.8, generated from <c>models.json</c>): every field kept as given, content
/// equality with a matching hash code, and the non-nullable text fields refused when <see langword="null"/>.
/// </summary>
public sealed class GreeksRecordsTests
{
    private static readonly DateTimeOffset Expiry = new(2026, 12, 29, 15, 30, 0, TimeSpan.FromHours(5.5));
    private static readonly DateTimeOffset CalculatedAt = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(5.5));

    private static Greeks.Greeks SampleGreeks() => new(12.5, 0.18, 0.52, 0.0012, -4.1, 9.7, -0.3, "ok", 0.077);

    private static OptionGreeks SampleOptionGreeks(string model = "black76") => new(
        12.5, 0.18, 0.52, 0.0012, -4.1, 9.7, -0.3, "ok", 0.077,
        "NIFTY29DEC26C24000", 12.5, "NIFTY29DEC26F", 24010.0, 24010.0, true, model, 0.065, 0.0, Expiry, CalculatedAt);

    [Fact]
    public void GreeksKeepsEveryFieldAndComparesByContent()
    {
        Greeks.Greeks g = SampleGreeks();

        Assert.Equal((12.5, 0.18, 0.52, 0.0012, -4.1, 9.7, -0.3), (g.Price, g.Iv, g.Delta, g.Gamma, g.Theta, g.Vega, g.Rho));
        Assert.Equal("ok", g.Status);
        Assert.Equal(0.077, g.YearsToExpiry);
        Assert.Equal(SampleGreeks(), g);
        Assert.Equal(SampleGreeks().GetHashCode(), g.GetHashCode());
        Assert.NotEqual(g, new Greeks.Greeks(12.5, 0.18, null, 0.0012, -4.1, 9.7, -0.3, "ok", 0.077));
        Assert.NotEqual(g, new Greeks.Greeks(12.5, 0.18, 0.52, 0.0012, -4.1, 9.7, -0.3, "near_expiry", 0.077));
        Assert.Contains("Status = ok", g.ToString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => new Greeks.Greeks(null, null, null, null, null, null, null, null!, 0.1));
    }

    [Fact]
    public void OptionGreeksKeepsEveryFieldAndComparesByContent()
    {
        OptionGreeks o = SampleOptionGreeks();

        Assert.Equal((12.5, 0.18, 0.52, 0.0012, -4.1, 9.7, -0.3), (o.Price, o.Iv, o.Delta, o.Gamma, o.Theta, o.Vega, o.Rho));
        Assert.Equal("ok", o.Status);
        Assert.Equal(0.077, o.YearsToExpiry);
        Assert.Equal("NIFTY29DEC26C24000", o.OptionTradingsymbol);
        Assert.Equal(12.5, o.OptionPrice);
        Assert.Equal("NIFTY29DEC26F", o.UnderlyingTradingsymbol);
        Assert.Equal(24010.0, o.UnderlyingPrice);
        Assert.Equal(24010.0, o.Forward);
        Assert.True(o.SameExpiryFuture);
        Assert.Equal("black76", o.Model);
        Assert.Equal(0.065, o.Rate);
        Assert.Equal(0.0, o.DividendYield);
        Assert.Equal(Expiry, o.Expiry);
        Assert.Equal(CalculatedAt, o.CalculatedAt);

        Assert.Equal(SampleOptionGreeks(), o);
        Assert.Equal(SampleOptionGreeks().GetHashCode(), o.GetHashCode());
        Assert.NotEqual(o, SampleOptionGreeks("bsm"));
        Assert.NotEqual(o, new OptionGreeks(
            12.5, 0.18, 0.52, 0.0012, -4.1, 9.7, -0.3, "ok", 0.077,
            "NIFTY29DEC26C24000", 12.5, null, 24010.0, null, null, "black76", 0.065, 0.0, Expiry, CalculatedAt));
        Assert.Contains("Model = black76", o.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void OptionGreeksRefusesANullTextField()
    {
        Assert.Throws<ArgumentNullException>(() => new OptionGreeks(
            null, null, null, null, null, null, null, null!, 0.1, "X", null, null, null, null, null, "bsm", 0.065, 0, Expiry, CalculatedAt));
        Assert.Throws<ArgumentNullException>(() => new OptionGreeks(
            null, null, null, null, null, null, null, "no_price", 0.1, null!, null, null, null, null, null, "bsm", 0.065, 0, Expiry, CalculatedAt));
        Assert.Throws<ArgumentNullException>(() => new OptionGreeks(
            null, null, null, null, null, null, null, "no_price", 0.1, "X", null, null, null, null, null, null!, 0.065, 0, Expiry, CalculatedAt));
    }
}

using System.Globalization;
using System.Reflection;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The wire text of a price input (contract §7.3). Every test runs under the machine's own culture and,
/// through the subclasses below, under <c>de-DE</c>, <c>hi-IN</c> and <c>ar-SA</c>: the text is
/// identical, never <c>101,10</c> or Arabic-Indic digits.
/// </summary>
public abstract class PriceInputCases
{
    /// <summary>The culture the tests run under; <see langword="null"/> keeps the machine's own.</summary>
    protected abstract string? Culture { get; }

    [Fact]
    public void TheCultureIsApplied() => InCulture(() =>
    {
        if (Culture is not null)
        {
            Assert.Equal(Culture, CultureInfo.CurrentCulture.Name);
        }

        if (Culture == "de-DE")
        {
            // The culture really formats differently, so the identical wire text below means something.
            Assert.Equal("101,1", 101.1.ToString(CultureInfo.CurrentCulture));
        }
    });

    [Fact]
    public void ADoubleIsItsShortestRoundTripText() => InCulture(() =>
    {
        Assert.Equal("101.1", PriceText.Of(101.1, "prc"));
        Assert.Equal("0.30000000000000004", PriceText.Of(0.1 + 0.2, "prc"));
        Assert.Equal("0.0000001", PriceText.Of(1e-7, "prc"));
        Assert.Equal("0.002", PriceText.Of(2.0E-3, "prc"));
        Assert.Equal("100000000000000000000000", PriceText.Of(1.0E23, "prc"));
        Assert.Equal("2000", PriceText.Of(2000.0, "prc"));
        Assert.Equal("-1.5", PriceText.Of(-1.5, "prc"));
        Assert.Equal("-0.000015", PriceText.Of(-1.5e-5, "prc"));
        Assert.Equal("123456789012345680000", PriceText.Of(1.2345678901234568E+20, "prc"));
        Assert.Equal("0", PriceText.Of(0.0, "prc"));
        Assert.Equal("0", PriceText.Of(-0.0, "prc"));
    });

    [Fact]
    public void ADecimalKeepsItsScale() => InCulture(() =>
    {
        Assert.Equal("101.10", PriceText.Of(101.10m, "prc"));
        Assert.Equal("-5.000", PriceText.Of(-5.000m, "prc"));
        Assert.Equal("0.00", PriceText.Of(-0.00m, "prc"));
        Assert.Equal("79228162514264337593543950335", PriceText.Of(decimal.MaxValue, "prc"));
    });

    [Fact]
    public void AnIntegerIsItsDigits() => InCulture(() =>
    {
        Assert.Equal("2000", PriceText.Of(2000L, "prc"));
        Assert.Equal("2000", PriceText.Of(2000, "prc"));
        Assert.Equal("-7", PriceText.Of(-7, "prc"));
        Assert.Equal("-9223372036854775808", PriceText.Of(long.MinValue, "prc"));
    });

    [Fact]
    public void TextIsSentWithItsOwnDigitsInPlainForm() => InCulture(() =>
    {
        Assert.Equal("101.10", PriceText.Of("101.10", "prc"));
        Assert.Equal("2000", PriceText.Of("2000", "prc"));
        Assert.Equal("101.10", PriceText.Of(" 101.10 ", "prc"));
        Assert.Equal("-0.00", PriceText.Of("-0.00", "prc"));
        Assert.Equal("100", PriceText.Of("1e2", "prc"));
        Assert.Equal("0.150", PriceText.Of("1.50E-1", "prc"));
        Assert.Equal("5", PriceText.Of("+5", "prc"));
        Assert.Equal("7.50", PriceText.Of("007.50", "prc"));
        Assert.Equal("0.5", PriceText.Of(".5", "prc"));
        Assert.Equal("5", PriceText.Of("5.", "prc"));
        Assert.Equal("0", PriceText.Of("0E+2", "prc"));
    });

    public static TheoryData<string> BadText() =>
    [
        "2_000", "١٠١", "101,10", "", "   ", "abc", "NaN", "Infinity", "-", "1e", "1e1234567890", "0x10",
        "1" + new string('0', 30),
    ];

    [Theory]
    [MemberData(nameof(BadText))]
    public void TextOutsideTheGrammarOrDecimalRangeIsRefusedOnTheField(string text) => InCulture(() =>
    {
        var error = Assert.Throws<RequestValidationException>(() => PriceText.Of(text, "prc"));

        FieldError entry = Assert.Single(error.Errors);
        Assert.Equal(["prc"], entry.Loc);
        Assert.Equal("decimal_parsing", entry.Type);
        if (Trimmed(text).Length > 1)
        {
            Assert.DoesNotContain(Trimmed(text), error.Message, StringComparison.Ordinal);
        }
    });

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANonFiniteDoubleIsRefusedOnTheField(double value) => InCulture(() =>
    {
        var error = Assert.Throws<RequestValidationException>(() => PriceText.Of(value, "prc"));

        FieldError entry = Assert.Single(error.Errors);
        Assert.Equal(["prc"], entry.Loc);
        Assert.Equal("finite_number", entry.Type);
        Assert.Contains("prc", error.Message, StringComparison.Ordinal);
    });

    [Fact]
    public void ADefaultOrNullInputIsRefusedOnTheField() => InCulture(() =>
    {
        FieldError byDefault = Assert.Single(Assert.Throws<RequestValidationException>(
            () => PriceText.Of(default, "trgprc")).Errors);
        FieldError byNull = Assert.Single(Assert.Throws<RequestValidationException>(
            () => PriceText.Of((string)null!, "prc")).Errors);

        Assert.Equal(["trgprc"], byDefault.Loc);
        Assert.Equal("decimal_type", byDefault.Type);
        Assert.Equal(["prc"], byNull.Loc);
        Assert.Equal("decimal_type", byNull.Type);
    });

    [Fact]
    public void TenThousandRandomDoublesRoundTrip() => InCulture(() =>
    {
        var random = new Random(20261201);
        int checkedCount = 0;
        while (checkedCount < 10_000)
        {
            // Every bit pattern, so subnormals, huge and tiny magnitudes all appear.
            double value = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue));
            if (!double.IsFinite(value))
            {
                continue;
            }

            string text = PriceText.Of(value, "prc");

            Assert.DoesNotContain('E', text);
            Assert.DoesNotContain('e', text);
            Assert.Equal(value, double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
            checkedCount++;
        }
    });

    [Fact]
    public void TenThousandRandomPriceSizedDoublesMatchTheirShortestText() => InCulture(() =>
    {
        var random = new Random(30112026);
        for (int i = 0; i < 10_000; i++)
        {
            double value = Math.Round(random.NextDouble() * 100_000, random.Next(0, 5));

            Assert.Equal(value.ToString("R", CultureInfo.InvariantCulture), PriceText.Of(value, "prc"));
        }
    });

    [Fact]
    public void AFloatDoesNotCompile()
    {
        // The implicit float operator exists only to win over float -> double -> PriceInput, and is a compile error.
        MethodInfo? cast = typeof(PriceInput).GetMethod(
            "op_Implicit", BindingFlags.Public | BindingFlags.Static, [typeof(float)]);

        Assert.NotNull(cast);
        ObsoleteAttribute? obsolete = cast.GetCustomAttribute<ObsoleteAttribute>();
        Assert.NotNull(obsolete);
        Assert.True(obsolete.IsError);
        Assert.Equal(PriceInput.Form.None, ((PriceInput)cast.Invoke(null, [1.1f])!).Kind);
    }

    private static string Trimmed(string text) => text.Trim();

    private void InCulture(Action check)
    {
        if (Culture is null)
        {
            check();
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(Culture);
            CultureInfo.CurrentUICulture = new CultureInfo(Culture);
            check();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }
}

/// <summary>The price-input cases under the machine's own culture.</summary>
public sealed class PriceInputTests : PriceInputCases
{
    protected override string? Culture => null;
}

/// <summary>The price-input cases under <c>de-DE</c> (decimal comma).</summary>
public sealed class PriceInputTestsGerman : PriceInputCases
{
    protected override string? Culture => "de-DE";
}

/// <summary>The price-input cases under <c>hi-IN</c> (Indian digit grouping).</summary>
public sealed class PriceInputTestsHindi : PriceInputCases
{
    protected override string? Culture => "hi-IN";
}

/// <summary>The price-input cases under <c>ar-SA</c> (Arabic separators and digits where the culture uses them).</summary>
public sealed class PriceInputTestsArabic : PriceInputCases
{
    protected override string? Culture => "ar-SA";
}

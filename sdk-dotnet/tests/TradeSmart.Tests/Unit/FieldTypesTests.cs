using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The response field types (contract §7.1). Every case runs under several machine cultures: parsing and plain text
/// never depend on the current culture.
/// </summary>
public sealed class FieldTypesTests
{
    private static readonly TimeSpan Ist = new(5, 30, 0);

    public static TheoryData<string> Cultures() => ["en-US", "de-DE", "ar-SA", "hi-IN", "fr-FR"];

    private static void InCulture(string name, Action check)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(name);
            CultureInfo.CurrentUICulture = new CultureInfo(name);
            check();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void PriceKeepsTheDecimalTextAndScale(string culture) => InCulture(culture, () =>
    {
        decimal? price = FieldTypes.Price("101.10");

        Assert.Equal(101.10m, price);
        Assert.Equal("101.10", Decimals.Plain(price!.Value));
        Assert.Equal("100", Decimals.Plain(FieldTypes.Price(new JsonNumber("1E+2"))!.Value));
        Assert.Equal("-0.05", Decimals.Plain(FieldTypes.Price(new JsonNumber("-5e-2"))!.Value));
        Assert.Equal("101.10", Decimals.Plain(FieldTypes.Price(" 101.10 ")!.Value));
        Assert.Equal("2000", Decimals.Plain(FieldTypes.Price(2000L)!.Value));
        Assert.Equal("7", Decimals.Plain(FieldTypes.Price(7)!.Value));
        Assert.Equal("1.250", Decimals.Plain(FieldTypes.Price(1.250m)!.Value));
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void ABlankPriceIsNull(string culture) => InCulture(culture, () =>
    {
        Assert.Null(FieldTypes.Price(""));
        Assert.Null(FieldTypes.Price("   "));
        Assert.Null(FieldTypes.Price(null));
    });

    public static TheoryData<string, object> BadPrices() => new()
    {
        { "en-US", "NaN" },
        { "en-US", "Infinity" },
        { "en-US", "-inf" },
        { "en-US", "1e40" },
        { "en-US", "1_000" },
        { "en-US", "101,10" },
        { "de-DE", "101,10" },
        { "en-US", "1,000.5" },
        { "en-US", "١٠١" },
        { "ar-SA", "١٠١" },
        { "en-US", "0x10" },
        { "en-US", "abc" },
        { "en-US", true },
        { "de-DE", false },
        { "en-US", 1.5d },
        { "en-US", 1.5f },
        { "en-US", new object() },
        { "en-US", new JsonNumber("1e40") },
    };

    [Theory]
    [MemberData(nameof(BadPrices))]
    public void ABadPriceThrowsWithoutTheValue(string culture, object value) => InCulture(culture, () =>
    {
        var error = Assert.Throws<FieldParseException>(() => FieldTypes.Price(value));

        Assert.Equal("price", error.Reason);
        if (value is string text && text.Length > 1)
        {
            Assert.DoesNotContain(text, error.Message, StringComparison.Ordinal);
        }
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void StreamPriceTurnsTheAtoSentinelIntoNull(string culture) => InCulture(culture, () =>
    {
        Assert.Null(FieldTypes.StreamPrice("42949672.95"));
        Assert.Null(FieldTypes.StreamPrice(new JsonNumber("42949672.950")));
        Assert.Equal(101.1m, FieldTypes.StreamPrice("101.1"));
        Assert.Null(FieldTypes.StreamPrice(""));
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void VolumeKeepsEveryDigit(string culture) => InCulture(culture, () =>
    {
        decimal? volume = FieldTypes.Volume(new JsonNumber("12345678901234567"));

        Assert.Equal("12345678901234567", Decimals.Plain(volume!.Value));
        Assert.Null(FieldTypes.Volume(""));
        Assert.Throws<FieldParseException>(() => FieldTypes.Volume(true));
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void QuantityMustBeIntegral(string culture) => InCulture(culture, () =>
    {
        Assert.Equal(10L, FieldTypes.Quantity("10.00"));
        Assert.Equal(65L, FieldTypes.Quantity("65.0"));
        Assert.Equal(65L, FieldTypes.Quantity(new JsonNumber("65")));
        Assert.Equal(65L, FieldTypes.Quantity(65));
        Assert.Equal(-3L, FieldTypes.Quantity(-3L));
        Assert.Null(FieldTypes.Quantity(""));
        Assert.Null(FieldTypes.Quantity(null));
        Assert.Equal("quantity", Assert.Throws<FieldParseException>(() => FieldTypes.Quantity("10.5")).Reason);
        Assert.Throws<FieldParseException>(() => FieldTypes.Quantity("65.5"));
        Assert.Throws<FieldParseException>(() => FieldTypes.Quantity(true));
        Assert.Throws<FieldParseException>(() => FieldTypes.Quantity("1e30"));
        Assert.Throws<FieldParseException>(() => FieldTypes.Quantity(1.0d));
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void StrKeepsTheNumbersText(string culture) => InCulture(culture, () =>
    {
        Assert.Equal("00022", FieldTypes.Str(new JsonNumber("00022")));
        Assert.Equal("1.10", FieldTypes.Str(new JsonNumber("1.10")));
        Assert.Equal("text", FieldTypes.Str("text"));
        Assert.Equal("", FieldTypes.Str(""));
        Assert.Null(FieldTypes.Str(null));
        Assert.Equal("1234567", FieldTypes.Str(1234567L));
        Assert.Equal("1.5", FieldTypes.Str(1.5m));
        Assert.Throws<FieldParseException>(() => FieldTypes.Str(true));
        Assert.Throws<FieldParseException>(() => FieldTypes.Str(1.5d));
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void IstDateTimeReadsTheDocumentedFormatsAtIst(string culture) => InCulture(culture, () =>
    {
        DateTimeOffset expected = new(2026, 11, 10, 9, 15, 0, Ist);

        DateTimeOffset? parsed = FieldTypes.IstDateTime("09:15:00 10-11-2026", _ => { });

        Assert.Equal(expected, parsed);
        Assert.Equal(Ist, parsed!.Value.Offset);
        Assert.Equal(expected, FieldTypes.IstDateTime("10-11-2026 09:15:00", _ => { }));
        Assert.Equal(expected, FieldTypes.IstDateTime("10/11/2026 09:15:00", _ => { }));
        Assert.Equal(new DateTimeOffset(2026, 11, 10, 0, 0, 0, Ist), FieldTypes.IstDateTime("10-11-2026", _ => { }));
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 0, 0, 0, Ist), FieldTypes.IstDateTime("26-nov-2026", _ => { }));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, Ist), FieldTypes.IstDateTime("3:4:5 2-1-2026", _ => { }));
    });

    [Theory]
    [MemberData(nameof(Cultures))]
    public void IstDateTimeTurnsImpossibleOrForeignValuesIntoNull(string culture) => InCulture(culture, () =>
    {
        var shapes = new UnknownShapes();
        var reported = new List<string>();

        Assert.Null(FieldTypes.IstDateTime("31-02-2026", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime("24:00:00 10-11-2026", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime("26-Xyz-2026", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime("١٠-11-2026", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime("", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime(null, shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime(new JsonNumber("1794282300"), shapes, reported.Add));

        // The Arabic-Indic digits are digits too: the same shape as the first value, so not reported again.
        Assert.Equal(["99-99-9999", "99:99:99 99-99-9999", "99-Xyz-9999"], reported);
    });

    [Fact]
    public void AnUnknownShapeIsReportedOnceWithDigitsAsNines()
    {
        var shapes = new UnknownShapes();
        var reported = new List<string>();

        Assert.Null(FieldTypes.IstDateTime("2026-11-10T09:15:00", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime("2026-11-11T10:16:01", shapes, reported.Add));
        Assert.Null(FieldTypes.IstDateTime("abc " + string.Concat(Enumerable.Repeat("1234567890", 5)), shapes, reported.Add));

        Assert.Equal(["9999-99-99T99:99:99", "abc " + new string('9', 36)], reported);
    }

    [Fact]
    public void AtMost50ShapesAreEverReported()
    {
        var shapes = new UnknownShapes();
        var reported = new List<string>();

        for (int i = 0; i < 80; i++)
        {
            // 80 distinct short shapes (letters only: digits would all become 9).
            string text = string.Concat((char)('a' + (i % 26)), (char)('a' + (i / 26)));
            FieldTypes.IstDateTime(text, shapes, reported.Add);
        }

        Assert.Equal(50, reported.Count);
        Assert.Equal(50, reported.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void EpochTimeIsAUtcInstantAndZeroIsNull(string culture) => InCulture(culture, () =>
    {
        DateTimeOffset expected = new(2026, 11, 10, 3, 45, 0, TimeSpan.Zero);

        Assert.Null(FieldTypes.EpochTime("0"));
        Assert.Null(FieldTypes.EpochTime(new JsonNumber("0")));
        Assert.Null(FieldTypes.EpochTime(""));
        Assert.Null(FieldTypes.EpochTime(null));
        Assert.Equal(expected, FieldTypes.EpochTime("1794282300"));
        Assert.Equal(TimeSpan.Zero, FieldTypes.EpochTime("1794282300")!.Value.Offset);
        Assert.Equal(expected, FieldTypes.EpochTime(new JsonNumber("1794282300.9")));
        Assert.Equal(expected, FieldTypes.EpochTime(1794282300L));
        Assert.Equal("epoch time", Assert.Throws<FieldParseException>(() => FieldTypes.EpochTime("abc")).Reason);
        Assert.Throws<FieldParseException>(() => FieldTypes.EpochTime("253402300800"));
        Assert.Throws<FieldParseException>(() => FieldTypes.EpochTime(true));
    });

    public static TheoryData<string> GoodDecimals() =>
        ["1", "-1.5", "+1.5", ".5", "5.", "1e5", "1E-3", "0", "-0", "79228162514264337593543950335", "1.0000000000000000000000000000000"];

    [Theory]
    [MemberData(nameof(GoodDecimals))]
    public void DecimalsAcceptTheGrammar(string text)
    {
        Assert.True(Decimals.TryParse(text, out _));
    }

    public static TheoryData<string> BadDecimals() =>
    [
        "", " 1", "1 ", "1_0", "-", "+", ".", "e5", "1e", "1e+", "--1", "1.2.3", "١", "1e1001", "1e-1001",
        "0x10", "1,5", "NaN", "Infinity", "79228162514264337593543950336", "1e29",
        "0.1234567890123456" + "7890123456789012", "1e-29", "1e1234567890",
    ];

    [Theory]
    [MemberData(nameof(BadDecimals))]
    public void DecimalsRefuseEverythingElse(string text)
    {
        Assert.False(Decimals.TryParse(text, out _));
    }

    [Theory]
    [InlineData("101.10", "101.10")]
    [InlineData("1E+2", "100")]
    [InlineData("1.5e1", "15")]
    [InlineData("1.50e-1", "0.150")]
    [InlineData("-0", "0")]
    [InlineData("-0.00", "0.00")]
    [InlineData("0e-50", "0.0000000000000000000000000000")]
    [InlineData("1000e-3", "1.000")]
    [InlineData("-12.5", "-12.5")]
    public void PlainTextHasNoExponentAndKeepsTheScale(string text, string plain)
    {
        Assert.True(Decimals.TryParse(text, out decimal value));
        Assert.Equal(plain, Decimals.Plain(value));
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void PlainTextIgnoresTheCulture(string culture) => InCulture(culture, () =>
    {
        Assert.Equal("-1234567.891", Decimals.Plain(-1234567.891m));
        Assert.Equal("0", Decimals.Plain(decimal.Negate(0m)));
    });
}

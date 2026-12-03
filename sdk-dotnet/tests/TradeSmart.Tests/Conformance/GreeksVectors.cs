using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Reading and comparing the numbers of the Greeks vector files (<c>greeks_prices.json</c>,
/// <c>implied_volatility.json</c>, <c>greeks_edge_cases.json</c>; conformance README "Value encoding" and
/// "Tolerances"): a JSON number is a <see cref="double"/>, the strings <c>"NaN"</c>, <c>"Infinity"</c> and
/// <c>"-Infinity"</c> are the non-finite doubles, <see langword="null"/> stays <see langword="null"/>; each number is
/// compared as <c>|a − e| ≤ abs + rel·|e|</c> at the file's own tolerance.
/// </summary>
internal static class GreeksVectors
{
    /// <summary>The fields of a <c>Greeks</c> object in the files.</summary>
    private static readonly string[] GreeksKeys =
        ["delta", "gamma", "iv", "price", "rho", "status", "theta", "vega", "years_to_expiry"];

    /// <summary>The <c>abs</c> and <c>rel</c> of <paramref name="file"/>'s tolerance (0 when absent).</summary>
    public static (double Abs, double Rel) Tolerance(VectorFile file)
    {
        Assert.NotNull(file.Tolerance);
        return (file.Tolerance.Abs ?? 0, file.Tolerance.Rel ?? 0);
    }

    /// <summary>A vector number: a JSON number, a non-finite string, or <see langword="null"/>.</summary>
    public static double? Number(object? value) => value switch
    {
        null => null,
        JsonNumber number => double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
        "NaN" => double.NaN,
        "Infinity" => double.PositiveInfinity,
        "-Infinity" => double.NegativeInfinity,
        _ => throw new InvalidDataException("not a vector number: " + value),
    };

    /// <summary>The required number <paramref name="key"/> of <paramref name="input"/>.</summary>
    public static double Required(OrderedMap input, string key)
    {
        Assert.True(input.ContainsKey(key), "input has no " + key);
        return Number(input[key]) ?? throw new InvalidDataException("input " + key + " is null");
    }

    /// <summary>The nullable number <paramref name="key"/> of <paramref name="input"/> (absent is <see langword="null"/>).</summary>
    public static double? Optional(OrderedMap input, string key) =>
        input.TryGetValue(key, out object? value) ? Number(value) : null;

    /// <summary>The text <paramref name="key"/> of <paramref name="input"/>.</summary>
    public static string Text(OrderedMap input, string key) => Assert.IsType<string>(input[key]);

    /// <summary><c>|actual − expected| ≤ abs + rel·|expected|</c>; a <see langword="null"/> expected wants <see langword="null"/>.</summary>
    public static void AssertClose(string field, double? actual, object? expected, (double Abs, double Rel) tolerance)
    {
        double? want = Number(expected);
        if (want is null)
        {
            Assert.True(actual is null, field + ": expected null, got " + actual?.ToString("R", CultureInfo.InvariantCulture));
            return;
        }

        Assert.True(actual is not null, field + ": expected " + want.Value.ToString("R", CultureInfo.InvariantCulture) + ", got null");
        Assert.True(double.IsFinite(actual.Value), field + " is not finite");
        double allowed = tolerance.Abs + (tolerance.Rel * Math.Abs(want.Value));
        double difference = Math.Abs(actual.Value - want.Value);
        Assert.True(
            difference <= allowed,
            string.Create(CultureInfo.InvariantCulture, $"{field}: got {actual.Value:R}, expected {want.Value:R} (difference {difference:R} > {allowed:R})"));
    }

    /// <summary>Every field of <paramref name="expected"/> (a <c>Greeks</c> object of the file) against <paramref name="actual"/>.</summary>
    public static void AssertGreeks(Greeks.Greeks actual, OrderedMap expected, (double Abs, double Rel) tolerance)
    {
        Assert.Equal(GreeksKeys, expected.Keys.Order(StringComparer.Ordinal));
        AssertClose("price", actual.Price, expected["price"], tolerance);
        AssertClose("iv", actual.Iv, expected["iv"], tolerance);
        AssertClose("delta", actual.Delta, expected["delta"], tolerance);
        AssertClose("gamma", actual.Gamma, expected["gamma"], tolerance);
        AssertClose("theta", actual.Theta, expected["theta"], tolerance);
        AssertClose("vega", actual.Vega, expected["vega"], tolerance);
        AssertClose("rho", actual.Rho, expected["rho"], tolerance);
        Assert.Equal(expected["status"], actual.Status);
        AssertClose("years_to_expiry", actual.YearsToExpiry, expected["years_to_expiry"], tolerance);
    }
}

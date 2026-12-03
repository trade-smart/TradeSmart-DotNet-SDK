using System.Globalization;
using TradeSmartOnline.Sdk.Analytics;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>buildup.json</c> (contract §11.3), exact (<c>decimal_abs</c> 0, compared numerically).
/// <c>classify_buildup</c> with finite changes runs the <c>decimal?</c> overload; a non-finite change (the strings
/// <c>NaN</c>, <c>Infinity</c>, <c>-Infinity</c>) runs the generic one with <see cref="double"/> changes.
/// <c>buildup_from_snapshot</c> with text values runs both overloads (the stream's text snapshot and the
/// <c>object?</c> one, which must agree); a JSON number or boolean value runs the <c>object?</c> overload, an integer
/// as a <see cref="long"/> and a fraction as a <see cref="double"/>, as Python's <c>json</c> reads them.
/// </summary>
public sealed class BuildupVectorsTests
{
    private const string FileName = "buildup.json";

    private static readonly VectorFile File = VectorFiles.Load(FileName);

    public static TheoryData<string> CaseNames() => [.. File.Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = File.Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        Assert.Equal(0m, File.Tolerance!.DecimalAbs);
        Buildup state = Enum.GetValues<Buildup>().Single(b => b.Value() == (string)expected["state"]!);
        string function = (string)input["function"]!;
        switch (function)
        {
            case "classify_buildup":
                Assert.Equal(["state"], expected.Keys);
                Assert.Equal(state, Classify(input["price_change"], input["oi_change"]));
                break;
            case "buildup_from_snapshot":
                Assert.Equal(["basis", "oi_change", "price_change", "state"], expected.Keys.Order(StringComparer.Ordinal));
                var values = (OrderedMap)input["snapshot"]!;
                var snapshot = values.ToDictionary(e => e.Key, e => Value(e.Value), StringComparer.Ordinal);
                BuildupReading reading = Analytics.Analytics.BuildupFromSnapshot(snapshot);
                if (values.All(e => e.Value is null or string))
                {
                    var text = values.ToDictionary(e => e.Key, e => (string)e.Value!, StringComparer.Ordinal);
                    Assert.Equal(reading, Analytics.Analytics.BuildupFromSnapshot(text));
                }

                Assert.Equal(state, reading.State);
                AnalyticsVectors.AssertExact("price_change", reading.PriceChange, expected["price_change"]);
                AnalyticsVectors.AssertExact("oi_change", reading.OiChange, expected["oi_change"]);
                Assert.Equal(expected["basis"], reading.Basis);
                break;
            default:
                throw new InvalidDataException("unknown function in " + name);
        }
    }

    /// <summary>Finite changes as <c>decimal?</c>; with a non-finite string, both as <c>double?</c>.</summary>
    private static Buildup Classify(object? price, object? oi) =>
        price is string || oi is string
            ? Analytics.Analytics.ClassifyBuildup(Double(price), Double(oi))
            : Analytics.Analytics.ClassifyBuildup(AnalyticsVectors.Decimal(price), AnalyticsVectors.Decimal(oi));

    private static double? Double(object? value) => value switch
    {
        null => null,
        string text => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture),
        JsonNumber number => double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException("not a number: " + value),
    };

    /// <summary>A snapshot value as Python's <c>json</c> gives it: text, a boolean, an integer, a float or null.</summary>
    private static object? Value(object? value) => value is JsonNumber number
        ? number.Text.AsSpan().IndexOfAny(".eE") < 0
            ? long.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value;
}

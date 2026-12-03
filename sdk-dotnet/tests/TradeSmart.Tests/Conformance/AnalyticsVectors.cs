using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Shared readers of the analytics vectors (<c>pcr.json</c>, <c>max_pain.json</c>, <c>buildup.json</c>): rows as
/// <see cref="ChainRow"/>s and decimal strings as <see cref="decimal"/>s.
/// </summary>
internal static class AnalyticsVectors
{
    /// <summary>The case's <c>rows</c> as chain rows (strike, option type, open interest, volume; the rest synthetic).</summary>
    public static IReadOnlyList<ChainRow> Rows(OrderedMap input) =>
        [.. ((IReadOnlyList<object?>)input["rows"]!).Cast<OrderedMap>().Select(row => new ChainRow(
            Decimal(row["strike"])!.Value,
            (string)row["option_type"]!,
            "SYNTHETIC",
            "1",
            lastPrice: null,
            openInterest: Decimal(row["open_interest"]),
            volume: Decimal(row["volume"]),
            close: null,
            bid: null,
            ask: null,
            previousOpenInterest: null,
            updatedAt: null))];

    /// <summary>A decimal string (or a JSON number's text) as a decimal; <see langword="null"/> stays null.</summary>
    public static decimal? Decimal(object? value) => value switch
    {
        null => null,
        string text => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture),
        JsonNumber number => decimal.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException("not a decimal: " + value),
    };

    /// <summary>Asserts <paramref name="actual"/> equals the expected decimal string numerically (or both are null).</summary>
    public static void AssertExact(string what, decimal? actual, object? expected)
    {
        decimal? want = Decimal(expected);
        Assert.True(
            want == actual,
            what + ": expected " + (want?.ToString(CultureInfo.InvariantCulture) ?? "null") + ", got "
            + (actual?.ToString(CultureInfo.InvariantCulture) ?? "null"));
    }
}

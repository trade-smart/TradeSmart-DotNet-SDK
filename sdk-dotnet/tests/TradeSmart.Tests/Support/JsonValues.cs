using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>Structural equality of values read by the SDK's <see cref="JsonReader"/>.</summary>
internal static class JsonValues
{
    /// <summary>
    /// Whether two parsed JSON values are equal: objects by key set and values (key order ignored), arrays item by
    /// item, numbers by their exact text, strings ordinally, booleans and <see langword="null"/> as they are.
    /// </summary>
    public static bool Equal(object? left, object? right) => (left, right) switch
    {
        (null, null) => true,
        (IReadOnlyDictionary<string, object?> a, IReadOnlyDictionary<string, object?> b) =>
            a.Count == b.Count
            && a.All(pair => b.TryGetValue(pair.Key, out object? other) && Equal(pair.Value, other)),
        (string a, string b) => string.Equals(a, b, StringComparison.Ordinal),
        (IReadOnlyList<object?> a, IReadOnlyList<object?> b) =>
            a.Count == b.Count && a.Zip(b).All(pair => Equal(pair.First, pair.Second)),
        (JsonNumber a, JsonNumber b) => a.Text == b.Text,
        (bool a, bool b) => a == b,
        _ => false,
    };
}

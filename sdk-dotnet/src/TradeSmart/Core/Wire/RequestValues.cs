using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Wire;

/// <summary>
/// The values <c>Request()</c> accepts (contract §2.5, §7.3), turned into wire values before anything is
/// built: a <see cref="string"/> as is; a <see cref="decimal"/> as its plain invariant text with its scale
/// (<c>101.10m</c> → <c>"101.10"</c>); an integer (<see cref="int"/>, <see cref="long"/> and the other integral types)
/// as its invariant digits; a <see cref="bool"/> as <c>Yes</c> / <c>No</c> (as the Python reference); a dictionary of
/// string keys (<see cref="IReadOnlyDictionary{TKey,TValue}"/> of <see cref="object"/> or <see cref="string"/> values)
/// or a list (<see cref="IReadOnlyList{T}"/>, arrays included) of such values, keys and items in their own order.
/// </summary>
/// <remarks>
/// A <see langword="null"/>, a <see cref="double"/> or <see cref="float"/> (binary floating point would change a price),
/// any other type, or nesting deeper than <see cref="JData.MaxDepth"/>, at any depth, is an
/// <see cref="ArgumentException"/> naming the top-level key only (a nested path or value could hold a secret); nothing
/// is sent. A programming error, not an SDK error, as Python's <c>TypeError</c>.
/// </remarks>
internal static class RequestValues
{
    /// <summary>Converts every value of <paramref name="payload"/>, keeping the key order.</summary>
    /// <param name="payload">The caller's payload.</param>
    /// <returns>The wire payload.</returns>
    /// <exception cref="ArgumentException">A value at any depth is refused.</exception>
    public static OrderedMap ToWire(IReadOnlyDictionary<string, object?> payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var wire = new OrderedMap();
        foreach ((string key, object? value) in payload)
        {
            wire.Set(key, Convert(value, key, depth: 0) ?? throw Refused(key));
        }

        return wire;
    }

    /// <summary>The wire form of <paramref name="value"/>, or <see langword="null"/> when it is refused.</summary>
    private static object? Convert(object? value, string key, int depth)
    {
        switch (value)
        {
            case string text:
                return text;
            case bool flag:
                return flag ? "Yes" : "No";
            case decimal number:
                return Decimals.Plain(number);
            case int or long or short or sbyte or byte or ushort or uint or ulong:
                return ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
            case IReadOnlyDictionary<string, object?> or IReadOnlyDictionary<string, string> or IReadOnlyList<object?>
                when depth >= JData.MaxDepth:
                return null;
            case IReadOnlyDictionary<string, object?> map:
                return Map(map, key, depth);
            case IReadOnlyDictionary<string, string> texts:
                return Map(texts.Select(pair => new KeyValuePair<string, object?>(pair.Key, pair.Value)), key, depth);
            case IReadOnlyList<object?> list:
                object?[] items = new object?[list.Count];
                for (int i = 0; i < items.Length; i++)
                {
                    items[i] = Convert(list[i], key, depth + 1) ?? throw Refused(key);
                }

                return Array.AsReadOnly(items);
            default:
                return null; // null, double, float, and every other type
        }
    }

    private static OrderedMap Map(IEnumerable<KeyValuePair<string, object?>> entries, string key, int depth)
    {
        var map = new OrderedMap();
        foreach ((string name, object? item) in entries)
        {
            map.Set(name, Convert(item, key, depth + 1) ?? throw Refused(key));
        }

        return map;
    }

    private static ArgumentException Refused(string key) => new(
        "the Request payload value of '" + key + "' (at some depth) is null, a double or float, nested too deeply, or of"
            + " a type that is not sent; use string, decimal, long, int, bool, or a dictionary or list of them");
}

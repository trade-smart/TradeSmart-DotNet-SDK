using System.Collections.Frozen;
using System.Collections.ObjectModel;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Models;

/// <summary>
/// The pieces the generated models share: the redacted <c>Raw</c>, the <c>Extra</c> keys, the read-only copies their
/// <c>init</c> accessors make, and the open-enum lookup key.
/// </summary>
internal static class ModelSupport
{
    /// <summary>What a redacted value shows (contract §13).</summary>
    public const string Mask = Redactor.Mask;

    /// <summary>Shown instead of a structure nested too deeply to copy (only a structure built in code gets there).</summary>
    public const string TooDeep = Redactor.TooDeep;

    /// <summary>The deepest nesting copied; above <see cref="JsonReader.MaxDepth"/>, so a parsed body is copied in full.</summary>
    private const int MaxDepth = Redactor.MaxDepth;

    /// <summary>An empty read-only map (the <c>Raw</c> and <c>Extra</c> of a record built in code).</summary>
    public static IReadOnlyDictionary<string, object?> EmptyMap { get; } = new OrderedMap();

    /// <summary>
    /// The redaction hook: whether the value of <paramref name="key"/> is shown as <see cref="Mask"/> in <c>Raw</c>
    /// (the keys of contract §13, any case; <see cref="Redactor"/> holds the one list).
    /// </summary>
    public static bool IsRedactedKey(string key) => Redactor.IsSensitiveKey(key);

    /// <summary>The wire keys a model reads (its fields' keys and aliases), for <see cref="Extra"/>.</summary>
    public static FrozenSet<string> Keys(params ReadOnlySpan<string> keys) => FrozenSet.Create(StringComparer.Ordinal, keys);

    /// <summary>
    /// The <c>Raw</c> of a wire object: a read-only copy in wire order, in which the value of every redacted key (any
    /// case, any depth) is <see cref="Mask"/>, a JSON number is its exact text, and nested objects and arrays are
    /// read-only copies.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Raw(IReadOnlyDictionary<string, object?> wire) =>
        CopyMap(wire, mask: true, depth: 0);

    /// <summary>
    /// The <c>Extra</c> of a wire object: the keys not in <paramref name="known"/>, with their values copied as in
    /// <see cref="Raw"/> but not redacted, in wire order.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Extra(IReadOnlyDictionary<string, object?> wire, FrozenSet<string> known)
    {
        var extra = new OrderedMap();
        foreach ((string key, object? value) in wire)
        {
            if (!known.Contains(key))
            {
                extra.Set(key, Copy(value, mask: false, depth: 1));
            }
        }

        return extra;
    }

    /// <summary>A JSON object copied as in <see cref="Raw"/>, not redacted (the <c>list[object]</c> field type).</summary>
    public static IReadOnlyDictionary<string, object?> Object(IReadOnlyDictionary<string, object?> wire) =>
        CopyMap(wire, mask: false, depth: 1);

    /// <summary>
    /// A parsed JSON value as <c>Request()</c> returns it: objects and arrays as read-only copies in wire order, a JSON
    /// number as its exact text, strings, booleans and <see langword="null"/> as they are; nothing is redacted.
    /// </summary>
    public static object? Plain(object? value) => Copy(value, mask: false, depth: 0);

    /// <summary>
    /// A <c>Raw</c> or <c>Extra</c> value as a model stores it: <see langword="null"/> is empty, a map the SDK built is
    /// kept, any other map is copied (shallow, read-only, in its enumeration order, <see langword="null"/> values kept).
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Map(IReadOnlyDictionary<string, object?>? map)
    {
        switch (map)
        {
            case null:
                return EmptyMap;
            case OrderedMap own:
                return own;
        }

        var copy = new OrderedMap();
        foreach ((string key, object? value) in map)
        {
            copy.Set(key, value);
        }

        return copy;
    }

    /// <summary>
    /// A list as a model stores it: <see langword="null"/> is empty, a list the SDK built is kept, any other list is
    /// copied read-only.
    /// </summary>
    public static IReadOnlyList<T> List<T>(IReadOnlyList<T>? list) => list switch
    {
        null => Items<T>.None,
        Items<T> own => own,
        _ => new Items<T>([.. list]),
    };

    /// <summary><paramref name="items"/> as a read-only list kept by <see cref="List{T}"/> without copying.</summary>
    public static IReadOnlyList<T> Own<T>(T[] items) => items.Length == 0 ? Items<T>.None : new Items<T>(items);

    /// <summary>
    /// The lookup key of an open-enum value: trimmed as Python's <c>str.strip()</c> does and upper-cased (invariant).
    /// </summary>
    public static string EnumKey(string value) => Whitespace.Strip(value).ToUpperInvariant();

    private static OrderedMap CopyMap(IReadOnlyDictionary<string, object?> map, bool mask, int depth)
    {
        var copy = new OrderedMap();
        foreach ((string key, object? value) in map)
        {
            copy.Set(key, mask && IsRedactedKey(key) ? Mask : Copy(value, mask, depth + 1));
        }

        return copy;
    }

    private static object? Copy(object? value, bool mask, int depth)
    {
        switch (value)
        {
            case JsonNumber number:
                return number.Text;
            case IReadOnlyDictionary<string, object?> or IReadOnlyList<object?> when depth >= MaxDepth:
                return TooDeep;
            case IReadOnlyDictionary<string, object?> map:
                return CopyMap(map, mask, depth);
            case IReadOnlyList<object?> list:
                object?[] items = new object?[list.Count];
                for (int i = 0; i < items.Length; i++)
                {
                    items[i] = Copy(list[i], mask, depth + 1);
                }

                return new ReadOnlyCollection<object?>(items);
            default:
                return value;
        }
    }

    /// <summary>A read-only list the SDK built (so <see cref="List{T}"/> keeps it without another copy).</summary>
    private sealed class Items<T>(T[] items) : ReadOnlyCollection<T>(items)
    {
        public static readonly Items<T> None = new([]);
    }
}

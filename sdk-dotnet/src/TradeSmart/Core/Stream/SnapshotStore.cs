using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The merged snapshots of contract §9.3: per <c>e|tk</c>, the latest value of every field (all keys except
/// <c>t</c>) of the <c>tk</c>, <c>tf</c>, <c>dk</c> and <c>df</c> messages, as exact wire text. The reader updates it
/// before delivering the message; any thread reads it. Each snapshot is an immutable map replaced as a whole, so a map
/// handed out never changes.
/// </summary>
internal sealed class SnapshotStore
{
    private readonly ConcurrentDictionary<string, ReadOnlyDictionary<string, string>> _entries =
        new(StringComparer.Ordinal);

    /// <summary>Merges one message's fields into its instrument's snapshot (nothing for a message without <c>e</c> and <c>tk</c>).</summary>
    /// <param name="wire">The message's JSON object.</param>
    public void Update(IReadOnlyDictionary<string, object?> wire)
    {
        if (KeyOf(wire) is not { } instrument)
        {
            return;
        }

        _entries.AddOrUpdate(
            instrument,
            static (_, fields) => Merge(null, fields),
            static (_, old, fields) => Merge(old, fields),
            wire);
    }

    /// <summary>The snapshot of <paramref name="key"/> (<c>EXCH|TOKEN</c>), or <see langword="null"/> when never seen.</summary>
    public IReadOnlyDictionary<string, string>? Get(string key) =>
        _entries.TryGetValue(key, out ReadOnlyDictionary<string, string>? entry) ? entry : null;

    /// <summary>The instrument of a message: <c>e|tk</c>, or <see langword="null"/> when either is missing or empty.</summary>
    public static string? KeyOf(IReadOnlyDictionary<string, object?> wire) =>
        Part(wire, "e") is { } exchange && Part(wire, "tk") is { } token ? exchange + "|" + token : null;

    private static string? Part(IReadOnlyDictionary<string, object?> wire, string key)
    {
        wire.TryGetValue(key, out object? value);
        string text = value switch
        {
            string s => s,
            JsonNumber n => n.Text,
            _ => "",
        };
        return text.Length == 0 ? null : text;
    }

    private static ReadOnlyDictionary<string, string> Merge(
        ReadOnlyDictionary<string, string>? old, IReadOnlyDictionary<string, object?> wire)
    {
        Dictionary<string, string> next = old is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(old, StringComparer.Ordinal);
        foreach ((string name, object? value) in wire)
        {
            if (name != "t")
            {
                next[name] = Text(name, value);
            }
        }

        return next.AsReadOnly();
    }

    /// <summary>A field's exact wire text: a string as itself, a number as its text, anything else as compact JSON.</summary>
    private static string Text(string name, object? value)
    {
        if (Redactor.IsSensitiveKey(name))
        {
            return Redactor.Mask;
        }

        return value switch
        {
            string s => s,
            JsonNumber n => n.Text,
            _ => Protocol.Json(Masked(value)),
        };
    }

    /// <summary>A nested value with the value of every secret key (any case, any depth) masked; numbers stay numbers.</summary>
    private static object? Masked(object? value)
    {
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> map:
                var copy = new OrderedMap();
                foreach ((string key, object? item) in map)
                {
                    copy.Set(key, Redactor.IsSensitiveKey(key) ? Redactor.Mask : Masked(item));
                }

                return copy;
            case IReadOnlyList<object?> list:
                return list.Select(Masked).ToList();
            default:
                return value;
        }
    }
}

using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace TradeSmartOnline.Sdk.Core.Json;

/// <summary>
/// A JSON object: keys in source order, ordinal (case-sensitive) lookup. Setting a key that is already present keeps
/// its first position and takes the new value, as Python's <c>json</c> does for a duplicate key.
/// </summary>
internal sealed class OrderedMap : IReadOnlyDictionary<string, object?>
{
    private readonly List<KeyValuePair<string, object?>> _entries = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    /// <summary>The value of <paramref name="key"/>.</summary>
    /// <exception cref="KeyNotFoundException">The key is absent (the message does not name it).</exception>
    public object? this[string key] =>
        _index.TryGetValue(key, out int position)
            ? _entries[position].Value
            : throw new KeyNotFoundException("the key is not present");

    /// <summary>The keys in source order.</summary>
    public IEnumerable<string> Keys => _entries.Select(entry => entry.Key);

    /// <summary>The values in key order.</summary>
    public IEnumerable<object?> Values => _entries.Select(entry => entry.Value);

    /// <summary>The number of distinct keys.</summary>
    public int Count => _entries.Count;

    /// <summary>Sets <paramref name="key"/>: a new key goes last, a present key keeps its position.</summary>
    public void Set(string key, object? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_index.TryGetValue(key, out int position))
        {
            _entries[position] = new KeyValuePair<string, object?>(key, value);
        }
        else
        {
            _index.Add(key, _entries.Count);
            _entries.Add(new KeyValuePair<string, object?>(key, value));
        }
    }

    /// <inheritdoc/>
    public bool ContainsKey(string key) => _index.ContainsKey(key);

    /// <inheritdoc/>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out object? value)
    {
        if (_index.TryGetValue(key, out int position))
        {
            value = _entries[position].Value;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>The entries in source order.</summary>
    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

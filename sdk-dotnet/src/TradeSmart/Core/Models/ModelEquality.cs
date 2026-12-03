using System.Collections;

namespace TradeSmartOnline.Sdk.Core.Models;

/// <summary>
/// Content equality for the generated records (as Python and Java): lists compare item by item in order,
/// maps (<c>Raw</c>, <c>Extra</c> and their nested objects) key by key in any order, strings ordinally, JSON numbers by
/// their exact text, and everything else by its own <see cref="object.Equals(object?)"/> (a nested record by content,
/// an exception by reference). <see cref="Hash"/> agrees with <see cref="Same"/>.
/// </summary>
internal static class ModelEquality
{
    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> hold the same content.</summary>
    public static bool Same(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        if (a is string text)
        {
            return b is string other && string.Equals(text, other, StringComparison.Ordinal);
        }

        if (a is IReadOnlyDictionary<string, object?> map)
        {
            return b is IReadOnlyDictionary<string, object?> otherMap && SameMap(map, otherMap);
        }

        if (a is IEnumerable items)
        {
            return b is IEnumerable otherItems and not string and not IReadOnlyDictionary<string, object?>
                && SameItems(items, otherItems);
        }

        return a.Equals(b);
    }

    /// <summary>A hash code of <paramref name="value"/>'s content: equal for any two values <see cref="Same"/> calls equal.</summary>
    public static int Hash(object? value)
    {
        switch (value)
        {
            case null:
                return 0;
            case string text:
                return StringComparer.Ordinal.GetHashCode(text);
            case IReadOnlyDictionary<string, object?> map:
                // Any key order: the entries' hashes are summed.
                int sum = map.Count;
                foreach (KeyValuePair<string, object?> entry in map)
                {
                    sum = unchecked(sum + HashCode.Combine(StringComparer.Ordinal.GetHashCode(entry.Key), Hash(entry.Value)));
                }

                return sum;
            case IEnumerable items:
                var hash = new HashCode();
                foreach (object? item in items)
                {
                    hash.Add(Hash(item));
                }

                return hash.ToHashCode();
            default:
                return value.GetHashCode();
        }
    }

    private static bool SameMap(IReadOnlyDictionary<string, object?> a, IReadOnlyDictionary<string, object?> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, object?> entry in a)
        {
            if (!b.TryGetValue(entry.Key, out object? other) || !Same(entry.Value, other))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameItems(IEnumerable a, IEnumerable b)
    {
        IEnumerator left = a.GetEnumerator();
        IEnumerator right = b.GetEnumerator();
        while (true)
        {
            bool more = left.MoveNext();
            if (more != right.MoveNext())
            {
                return false;
            }

            if (!more)
            {
                return true;
            }

            if (!Same(left.Current, right.Current))
            {
                return false;
            }
        }
    }
}

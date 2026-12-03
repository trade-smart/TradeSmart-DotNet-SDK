using System.Globalization;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The subscription registry of contract §9.4: the touchline keys, the depth keys and the order and position flags,
/// replayed after every (re)connect in the order touchline (keys sorted), depth (sorted), orders, positions. At most
/// <see cref="MaxSubscriptions"/> subscriptions per connection: the distinct touchline keys plus the distinct depth
/// keys (a key in both counts twice). Not thread-safe: the engine uses it under its send lock, which the replay also
/// holds, so a change and its request are one step.
/// </summary>
/// <remarks>
/// Touchline keys have holders (§9.4, vectors <c>chain_holders.json</c>): the client itself (one holder however often it
/// subscribes) and each live option chain (§9.9), an object compared by reference. The replay and the limit use the
/// union of every holder's keys, each key counted once. A registry without chains behaves exactly as one set of keys.
/// </remarks>
internal sealed class Subscriptions
{
    /// <summary>The subscription limit per connection.</summary>
    public const int MaxSubscriptions = 1000;

    /// <summary>The client's own touchline keys.</summary>
    private readonly HashSet<string> _touchline = new(StringComparer.Ordinal);

    /// <summary>Each touchline key a chain holds, with its chain holders (never an empty set).</summary>
    private readonly Dictionary<string, HashSet<object>> _chainHolders = new(StringComparer.Ordinal);

    /// <summary>Each chain's keys (never an empty set).</summary>
    private readonly Dictionary<object, HashSet<string>> _byChain = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<string> _depth = new(StringComparer.Ordinal);
    private bool _orders;
    private bool _positions;

    /// <summary>
    /// Refuses adding these keys when the distinct touchline keys (of every holder) plus the distinct depth keys would
    /// exceed <see cref="MaxSubscriptions"/>. Nothing is changed.
    /// </summary>
    /// <exception cref="SubscriptionLimitException">The limit would be exceeded.</exception>
    public void EnsureCapacity(IEnumerable<string> touchlineAdd, IEnumerable<string> depthAdd)
    {
        int touchline = _touchline.Count + _chainHolders.Keys.Count(key => !_touchline.Contains(key));
        int total = touchline + Added(touchlineAdd, IsHeld) + _depth.Count + Added(depthAdd, _depth.Contains);
        if (total > MaxSubscriptions)
        {
            throw new SubscriptionLimitException(
                "Subscription limit exceeded: " + total.ToString(CultureInfo.InvariantCulture) + " > "
                + MaxSubscriptions.ToString(CultureInfo.InvariantCulture) + " per connection");
        }
    }

    /// <summary>The client subscribes: it becomes a holder of <paramref name="keys"/> (it sends <c>t</c> for all of them).</summary>
    public void AddClientTouchline(IEnumerable<string> keys) => Change(_touchline, keys, add: true);

    /// <summary>
    /// The client unsubscribes: it stops holding <paramref name="keys"/> (held or not before).
    /// </summary>
    /// <returns>The keys to send <c>u</c> for: those of <paramref name="keys"/> no chain holds, in order, each once.</returns>
    public IReadOnlyList<string> RemoveClientTouchline(IEnumerable<string> keys)
    {
        var unsubscribe = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            _touchline.Remove(key);
            if (seen.Add(key) && !_chainHolders.ContainsKey(key))
            {
                unsubscribe.Add(key);
            }
        }

        return unsubscribe;
    }

    /// <summary>A chain holds <paramref name="keys"/> (as well).</summary>
    /// <returns>The keys that had no holder before (to send <c>t</c> for), in order, each once.</returns>
    public IReadOnlyList<string> Acquire(object holder, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(holder);
        var first = new List<string>();
        foreach (string key in keys)
        {
            bool held = IsHeld(key);
            if (!_chainHolders.TryGetValue(key, out HashSet<object>? holders))
            {
                holders = new HashSet<object>(ReferenceEqualityComparer.Instance);
                _chainHolders[key] = holders;
            }

            if (holders.Add(holder))
            {
                if (!_byChain.TryGetValue(holder, out HashSet<string>? mine))
                {
                    mine = new HashSet<string>(StringComparer.Ordinal);
                    _byChain[holder] = mine;
                }

                mine.Add(key);
            }

            if (!held)
            {
                first.Add(key);
            }
        }

        return first;
    }

    /// <summary>A chain lets go of <paramref name="keys"/> (keys it does not hold are ignored).</summary>
    /// <returns>The keys it held that now have no holder (to send <c>u</c> for), in order, each once.</returns>
    public IReadOnlyList<string> Release(object holder, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(holder);
        var last = new List<string>();
        foreach (string key in keys)
        {
            if (!_chainHolders.TryGetValue(key, out HashSet<object>? holders) || !holders.Remove(holder))
            {
                continue;
            }

            if (holders.Count == 0)
            {
                _chainHolders.Remove(key);
            }

            if (_byChain.TryGetValue(holder, out HashSet<string>? mine))
            {
                mine.Remove(key);
                if (mine.Count == 0)
                {
                    _byChain.Remove(holder);
                }
            }

            if (!IsHeld(key))
            {
                last.Add(key);
            }
        }

        return last;
    }

    /// <summary>Forgets a chain and its keys without returning any (the stream is closing: nothing is sent).</summary>
    public void Drop(object holder)
    {
        if (_byChain.Remove(holder, out HashSet<string>? mine))
        {
            foreach (string key in mine)
            {
                if (_chainHolders.TryGetValue(key, out HashSet<object>? holders) && holders.Remove(holder) && holders.Count == 0)
                {
                    _chainHolders.Remove(key);
                }
            }
        }
    }

    /// <summary>The touchline keys <paramref name="holder"/> (a chain) holds, as a copy.</summary>
    public IReadOnlySet<string> HeldBy(object holder) =>
        _byChain.TryGetValue(holder, out HashSet<string>? mine)
            ? new HashSet<string>(mine, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Whether <paramref name="holder"/> (a chain) holds <paramref name="key"/>.</summary>
    public bool Holds(object holder, string key) =>
        _chainHolders.TryGetValue(key, out HashSet<object>? holders) && holders.Contains(holder);

    /// <summary>Whether some holder (the client or a chain) holds the touchline key.</summary>
    public bool IsHeld(string key) => _touchline.Contains(key) || _chainHolders.ContainsKey(key);

    /// <summary>Whether a chain holds the touchline key.</summary>
    public bool ChainHolds(string key) => _chainHolders.ContainsKey(key);

    /// <summary>
    /// Whether a touchline tick of <paramref name="key"/> reaches the client's handlers: withheld only when a chain
    /// holds the key and the client does not (§9.4 "Tick delivery").
    /// </summary>
    public bool Delivers(string key) => _touchline.Contains(key) || !_chainHolders.ContainsKey(key);

    /// <summary>Registers or forgets depth keys.</summary>
    public void Depth(IEnumerable<string> keys, bool add) => Change(_depth, keys, add);

    /// <summary>Order updates on or off.</summary>
    public void Orders(bool subscribed) => _orders = subscribed;

    /// <summary>Position updates on or off.</summary>
    public void Positions(bool subscribed) => _positions = subscribed;

    /// <summary>The requests that restore every subscription, in the replay order of §9.4.</summary>
    /// <param name="uid">The client id (the <c>actid</c> and <c>uid</c> of the order and position requests).</param>
    public IReadOnlyList<string> Replay(string uid)
    {
        var frames = new List<string>(4);
        if (_touchline.Count > 0 || _chainHolders.Count > 0)
        {
            frames.Add(Protocol.Touchline(Sorted(_touchline.Union(_chainHolders.Keys, StringComparer.Ordinal))));
        }

        if (_depth.Count > 0)
        {
            frames.Add(Protocol.Depth(Sorted(_depth)));
        }

        if (_orders)
        {
            frames.Add(Protocol.Orders(uid));
        }

        if (_positions)
        {
            frames.Add(Protocol.Positions(uid));
        }

        return frames;
    }

    private static void Change(HashSet<string> set, IEnumerable<string> keys, bool add)
    {
        foreach (string key in keys)
        {
            if (add)
            {
                set.Add(key);
            }
            else
            {
                set.Remove(key);
            }
        }
    }

    /// <summary>How many distinct keys of <paramref name="add"/> are not <paramref name="present"/> yet.</summary>
    private static int Added(IEnumerable<string> add, Func<string, bool> present)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (string key in add)
        {
            if (!present(key) && seen.Add(key))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>The keys sorted by code point, as Python sorts text (UTF-16 order differs only past U+FFFF).</summary>
    private static List<string> Sorted(IEnumerable<string> keys)
    {
        var list = keys.ToList();
        list.Sort(CompareCodePoints);
        return list;
    }

    private static int CompareCodePoints(string left, string right)
    {
        int i = 0;
        int j = 0;
        while (i < left.Length && j < right.Length)
        {
            int a = CodePointAt(left, i, out int na);
            int b = CodePointAt(right, j, out int nb);
            if (a != b)
            {
                return a.CompareTo(b);
            }

            i += na;
            j += nb;
        }

        return (left.Length - i).CompareTo(right.Length - j);
    }

    /// <summary>The code point at <paramref name="index"/> and how many chars it takes (a lone surrogate is its own).</summary>
    private static int CodePointAt(string text, int index, out int length)
    {
        if (char.IsSurrogatePair(text, index))
        {
            length = 2;
            return char.ConvertToUtf32(text[index], text[index + 1]);
        }

        length = 1;
        return text[index];
    }
}

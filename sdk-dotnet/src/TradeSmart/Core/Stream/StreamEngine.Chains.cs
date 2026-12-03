using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The live option chains' side of the engine (contract §9.4 holders and tick delivery, §9.9): a chain holds touchline
/// keys next to the client, and the <c>tk</c> / <c>tf</c> of a key a chain holds go to its <see cref="IChainFeed"/>.
/// </summary>
/// <remarks>
/// Every holder change takes the send lock (<see cref="_gate"/>), as the subscriptions and the (re)connect replay do: a
/// change made while a reconnect is replaying is sent exactly once (by the replay or by the call), and a released key is
/// never replayed. A feed is called on the reader thread under that lock: it only records and enqueues.
/// </remarks>
internal sealed partial class StreamEngine
{
    /// <summary>The chains' feeds, by holder (reference). Guarded by <see cref="_gate"/>.</summary>
    private readonly Dictionary<object, IChainFeed> _feeds = new(ReferenceEqualityComparer.Instance);

    /// <summary>The clock of the seams: the chains' receive instants and their 5-second waits.</summary>
    public TimeProvider Time => _time;

    /// <summary>
    /// <paramref name="holder"/> (a live chain) holds <paramref name="keys"/> (<c>EXCH|TOKEN</c>); when
    /// <c>CONNECTED</c>, a <c>t</c> goes out for the keys that had no holder. Otherwise as <see cref="Subscribe"/>. The
    /// holder's feed (if registered) first gets the merged values the stream already has for the keys.
    /// </summary>
    /// <exception cref="SubscriptionLimitException">
    /// The union of every holder's touchline keys plus the depth keys would exceed 1000; nothing is sent or registered.
    /// </exception>
    /// <exception cref="TradeSmartException">The stream is closed (or closing).</exception>
    public void ChainAcquire(object holder, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(holder);
        List<string> wire = [.. keys.Distinct(StringComparer.Ordinal)];
        lock (_gate)
        {
            if (_ended || _closing || _machine.State == StreamState.CLOSED)
            {
                throw new TradeSmartException("stream is closed; create a new stream");
            }

            if (wire.Count == 0)
            {
                return;
            }

            _registry.EnsureCapacity(wire, []);
            IReadOnlyList<string> first = _registry.Acquire(holder, wire);
            Seed(holder, wire);
            SendIfConnected(first.Count == 0 ? null : Protocol.Touchline(first));
        }
    }

    /// <summary>
    /// <paramref name="holder"/> lets go of <paramref name="keys"/>; when <c>CONNECTED</c>, a <c>u</c> goes out for the
    /// keys left without a holder. Once the stream is closing it does nothing (never throws).
    /// </summary>
    public void ChainRelease(object holder, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(holder);
        List<string> wire = [.. keys];
        lock (_gate)
        {
            if (_ended || _closing || _machine.State == StreamState.CLOSED)
            {
                return;
            }

            IReadOnlyList<string> last = _registry.Release(holder, wire);
            SendIfConnected(last.Count == 0 ? null : Protocol.UnsubscribeTouchline(last));
        }
    }

    /// <summary>The stream is closing: <paramref name="holder"/>'s keys and feed are forgotten and nothing is sent.</summary>
    public void ChainDrop(object holder)
    {
        lock (_gate)
        {
            _feeds.Remove(holder);
            _registry.Drop(holder);
        }
    }

    /// <summary>From now on <paramref name="feed"/> gets <paramref name="holder"/>'s touchline messages.</summary>
    public void ChainRegister(object holder, IChainFeed feed)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ArgumentNullException.ThrowIfNull(feed);
        lock (_gate)
        {
            _feeds[holder] = feed;
        }
    }

    /// <summary><paramref name="holder"/>'s feed gets nothing more; the keys it holds stay held.</summary>
    public void ChainUnregister(object holder)
    {
        lock (_gate)
        {
            _feeds.Remove(holder);
        }
    }

    /// <summary>The merged fields of <paramref name="key"/> exactly as stored (<c>EXCH|TOKEN</c>), or <see langword="null"/>; takes no lock.</summary>
    public IReadOnlyDictionary<string, string>? SnapshotOf(string key) => _snapshots.Get(key);

    /// <summary>Whether some holder (the client or a live chain) holds the touchline key.</summary>
    public bool IsHeld(string key)
    {
        lock (_gate)
        {
            return _registry.IsHeld(key);
        }
    }

    /// <summary>The touchline keys <paramref name="holder"/> holds (a copy).</summary>
    public IReadOnlySet<string> HeldBy(object holder)
    {
        lock (_gate)
        {
            return _registry.HeldBy(holder);
        }
    }

    private void SendIfConnected(string? frame)
    {
        if (frame is not null && _current is { } link && _machine.State == StreamState.CONNECTED)
        {
            link.Send(frame);
        }
    }

    /// <summary>
    /// A touchline or depth message was merged into the snapshots (the lock is held): the chains holding its key get it
    /// (a touchline message with its receive instant; a depth message only as new values). Returns whether the message
    /// also goes to the client's handlers: a touchline message is withheld when a chain holds its key and the client
    /// does not (§9.4). A feed that throws is logged and the reader goes on.
    /// </summary>
    private bool FeedChains(StreamMessage message, IReadOnlyDictionary<string, object?> wire)
    {
        if (SnapshotStore.KeyOf(wire) is not { } key || !_registry.ChainHolds(key))
        {
            return true;
        }

        bool touchline = message is TouchlineAck or TouchlineFeed;
        bool delivered = !touchline || _registry.Delivers(key);
        if (_feeds.Count == 0 || _snapshots.Get(key) is not { } values)
        {
            return delivered;
        }

        DateTimeOffset receivedAt = _time.GetUtcNow();
        foreach ((object holder, IChainFeed feed) in _feeds.ToList())
        {
            if (!_registry.Holds(holder, key))
            {
                continue;
            }

            try
            {
                if (touchline)
                {
                    feed.Touchline(key, values, receivedAt, delivered);
                }
                else
                {
                    feed.Merged(key, values);
                }
            }
            catch (Exception e) // defensive: a feed only records
            {
                _log.Write(LogCategory.Stream, LogLevel.Error, "live option chain feed raised: " + e.GetType().Name);
            }
        }

        return delivered;
    }

    /// <summary>
    /// <paramref name="holder"/> just took <paramref name="keys"/>: its feed gets the merged values the stream already
    /// has for them (a key someone held before has no new acknowledgement to come). The lock is held.
    /// </summary>
    private void Seed(object holder, List<string> keys)
    {
        if (!_feeds.TryGetValue(holder, out IChainFeed? feed))
        {
            return;
        }

        foreach (string key in keys)
        {
            if (_snapshots.Get(key) is not { } values)
            {
                continue;
            }

            try
            {
                feed.Merged(key, values);
            }
            catch (Exception e) // defensive
            {
                _log.Write(LogCategory.Stream, LogLevel.Error, "live option chain feed raised: " + e.GetType().Name);
            }
        }
    }
}

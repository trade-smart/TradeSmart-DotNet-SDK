using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>What a <see cref="Backlog{TControl}"/> hands out.</summary>
internal enum BacklogItemKind
{
    /// <summary>A message (rebuilt from its merged fields when something was merged into it).</summary>
    Message,

    /// <summary>A control entry put with <see cref="Backlog{TControl}.PutBarrier"/>.</summary>
    Control,

    /// <summary>The backlog has ended and every entry was taken.</summary>
    End,
}

/// <summary>One entry handed out by a <see cref="Backlog{TControl}"/>.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Message">The message (<see cref="BacklogItemKind.Message"/> only).</param>
/// <param name="Wire">Its wire object (the merged one when something was merged), or <see langword="null"/>.</param>
/// <param name="Control">The control value (<see cref="BacklogItemKind.Control"/> only).</param>
/// <typeparam name="TControl">The control entries' type.</typeparam>
internal readonly record struct BacklogItem<TControl>(
    BacklogItemKind Kind, StreamMessage? Message, IReadOnlyDictionary<string, object?>? Wire, TControl? Control)
    where TControl : class;

/// <summary>
/// The bounded, merging hand-off between a producer and one consumer of the stream (contract §9.7, vectors
/// <c>stream_backlog.json</c>): a FIFO of messages and control entries. <see cref="Put"/> never blocks or throws; it may be
/// called from the engine's sink, so it only appends or merges.
/// </summary>
/// <remarks>
/// <para>
/// Once <c>limit</c> entries are waiting, a touchline or depth feed (<c>tf</c> / <c>df</c>) of an instrument
/// (<c>e</c>, <c>tk</c>) may be merged into a waiting entry of the same instrument instead of being appended (latest
/// value per field wins; the entry keeps its position). Only the instrument's two newest waiting entries are
/// considered: (a) the newest is a feed of the same type: merge into it; (b) the newest is a feed of the other type and
/// the second newest a feed of the same type: merge into the second newest and copy the fields the newest's type can
/// carry into the newest too. Otherwise it is appended. Acks, order and position updates, unknown messages and control
/// entries are never merged; nothing merges across an entry of the same instrument, and nothing at all across a
/// control entry (a barrier). One WARNING when merging starts, one when the backlog falls below
/// <c>max(1, limit / 2)</c>.
/// </para>
/// <para>Thread-safe: one lock guards the entries; <see cref="Take"/> waits on it, <see cref="WaitAsync"/> without a thread.</para>
/// </remarks>
/// <typeparam name="TControl">The control entries' type.</typeparam>
internal sealed class Backlog<TControl>
    where TControl : class
{
    private static readonly HashSet<string> Identity = new(StringComparer.Ordinal) { "t", "e", "tk" };

    /// <summary>The (feed type, wire key) pairs whose model names the key (only those: bounded by the models).</summary>
    private static readonly ConcurrentDictionary<(string Type, string Key), bool> Carried = new();

    private readonly int _limit;
    private readonly SdkLog _log;
    private readonly object _sync = new();

    // Guarded by _sync.
    private readonly Queue<Entry> _entries = new();

    /// <summary>Each instrument's waiting entries, newest last: at most the two newest.</summary>
    private readonly Dictionary<string, List<Entry>> _recent = new(StringComparer.Ordinal);

    private TaskCompletionSource? _waiter;
    private long _merged;
    private bool _merging;
    private bool _ended;

    /// <summary>An empty backlog.</summary>
    /// <param name="limit"><c>stream_backlog_limit</c>: merging starts once this many entries wait.</param>
    /// <param name="log">Where the two WARNINGs go (<c>tradesmart.stream</c>).</param>
    public Backlog(int limit, SdkLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _limit = Math.Max(1, limit);
        _log = log;
    }

    /// <summary>The entries waiting.</summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>How many messages were merged into an earlier waiting entry so far.</summary>
    public long Merged
    {
        get
        {
            lock (_sync)
            {
                return _merged;
            }
        }
    }

    /// <summary>Whether <see cref="End"/> was called.</summary>
    public bool IsEnded
    {
        get
        {
            lock (_sync)
            {
                return _ended;
            }
        }
    }

    /// <summary>Appends (or merges) one message. Never blocks or throws.</summary>
    /// <param name="message">The parsed message.</param>
    /// <param name="wire">Its JSON object as received, or <see langword="null"/> when the frame was not one.</param>
    public void Put(StreamMessage message, IReadOnlyDictionary<string, object?>? wire)
    {
        var entry = new Entry(message, wire);
        lock (_sync)
        {
            if (entry.Feed is not null && _entries.Count >= _limit && Merge(entry, wire!))
            {
                return;
            }

            Append(entry);
        }
    }

    /// <summary>Appends a control entry; nothing that arrives later merges into an entry before it.</summary>
    public void PutBarrier(TControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        lock (_sync)
        {
            _recent.Clear();
            Append(new Entry(control));
        }
    }

    /// <summary>
    /// Appends a control entry that is not a barrier: messages that arrive later still merge into entries before it.
    /// For a signal whose handling reads current state rather than the order of the messages around it (a live option
    /// chain's waiting updates, at most one per chain).
    /// </summary>
    public void PutSignal(TControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        lock (_sync)
        {
            Append(new Entry(control));
        }
    }

    /// <summary>No more entries will be put: <see cref="Take"/> returns <see cref="BacklogItemKind.End"/> once the rest is taken.</summary>
    public void End()
    {
        lock (_sync)
        {
            _ended = true;
            Wake();
        }
    }

    /// <summary>The next entry, or <see langword="false"/> when none is waiting.</summary>
    public bool TryTake(out BacklogItem<TControl> item)
    {
        lock (_sync)
        {
            if (_entries.Count == 0)
            {
                item = default;
                return false;
            }

            item = Pop();
            return true;
        }
    }

    /// <summary>The next entry in order, waiting for one; <see cref="BacklogItemKind.End"/> once ended and empty.</summary>
    public BacklogItem<TControl> Take()
    {
        lock (_sync)
        {
            while (_entries.Count == 0)
            {
                if (_ended)
                {
                    return new BacklogItem<TControl>(BacklogItemKind.End, null, null, null);
                }

                Monitor.Wait(_sync);
            }

            return Pop();
        }
    }

    /// <summary>Blocks until an entry is waiting or the backlog has ended, without taking anything.</summary>
    public void WaitForEntry()
    {
        lock (_sync)
        {
            while (_entries.Count == 0 && !_ended)
            {
                Monitor.Wait(_sync);
            }
        }
    }

    /// <summary>Completes when an entry is waiting or the backlog has ended (at once when that is so already).</summary>
    /// <param name="cancellationToken">Ends the wait with <see cref="OperationCanceledException"/>.</param>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_entries.Count > 0 || _ended)
            {
                return Task.CompletedTask;
            }

            _waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _waiter.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Removes and returns every waiting entry, in order.</summary>
    public IReadOnlyList<BacklogItem<TControl>> Drain()
    {
        lock (_sync)
        {
            var items = new List<BacklogItem<TControl>>(_entries.Count);
            while (_entries.Count > 0)
            {
                items.Add(Pop());
            }

            return items;
        }
    }

    /// <summary>Whether <paramref name="type"/> (<c>tf</c> / <c>df</c>) names <paramref name="key"/> in its model.</summary>
    /// <remarks>
    /// Found by parsing <c>{"t": type, key: null}</c>: a key the model does not name lands in its <c>Extra</c>. A
    /// <see langword="null"/> value is absent for every field type, so the probe never fails the record.
    /// Only the keys a model names are cached, so the cache is bounded by the two models' wire keys whatever the server
    /// sends; any other key is probed again (rule b only runs while a consumer is behind).
    /// </remarks>
    internal static bool CanCarry(string type, string key)
    {
        if (Carried.ContainsKey((type, key)))
        {
            return true;
        }

        var probe = new OrderedMap();
        probe.Set("t", type);
        probe.Set(key, null);
        StreamMessage parsed = StreamMessages.Parse(probe);
        bool carried = parsed is TouchlineFeed or DepthFeed && !parsed.Extra.ContainsKey(key);
        if (carried)
        {
            Carried.TryAdd((type, key), true);
        }

        return carried;
    }

    private void Append(Entry entry)
    {
        _entries.Enqueue(entry);
        if (entry.Instrument is { } instrument)
        {
            if (!_recent.TryGetValue(instrument, out List<Entry>? mine))
            {
                mine = new List<Entry>(3);
                _recent[instrument] = mine;
            }

            mine.Add(entry);
            if (mine.Count > 2)
            {
                mine.RemoveAt(0);
            }
        }

        Wake();
    }

    private void Wake()
    {
        Monitor.PulseAll(_sync);
        TaskCompletionSource? waiter = _waiter;
        _waiter = null;
        waiter?.TrySetResult();
    }

    /// <summary>Applies rule a or b to the feed <paramref name="entry"/>; <see langword="false"/> when it must be appended.</summary>
    private bool Merge(Entry entry, IReadOnlyDictionary<string, object?> wire)
    {
        if (!_recent.TryGetValue(entry.Instrument!, out List<Entry>? mine) || mine.Count == 0)
        {
            return false;
        }

        Entry newest = mine[^1];
        Entry target;
        if (newest.Feed == entry.Feed)
        {
            target = newest; // a
        }
        else if (newest.Feed is not null && mine.Count == 2 && mine[0].Feed == entry.Feed)
        {
            target = mine[0]; // b: the newest is delivered after the target, so it gets the newer shared values
            IReadOnlyDictionary<string, object?> held = newest.WireRecord;
            var shared = new List<KeyValuePair<string, object?>>();
            foreach (KeyValuePair<string, object?> field in wire)
            {
                if (!Identity.Contains(field.Key) && (held.ContainsKey(field.Key) || CanCarry(newest.Feed, field.Key)))
                {
                    shared.Add(field);
                }
            }

            if (shared.Count > 0)
            {
                newest.MergeIn(shared);
            }
        }
        else
        {
            return false;
        }

        target.MergeIn(wire);
        target.Message = entry.Message;
        _merged++;
        if (!_merging)
        {
            _merging = true;
            _log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "Stream consumer is falling behind (" + _entries.Count.ToString(CultureInfo.InvariantCulture)
                    + " messages waiting); merging market-data updates per instrument");
        }

        return true;
    }

    private BacklogItem<TControl> Pop()
    {
        Entry entry = _entries.Dequeue();
        if (entry.Instrument is { } instrument && _recent.TryGetValue(instrument, out List<Entry>? mine)
            && mine.Count > 0 && ReferenceEquals(mine[0], entry))
        {
            mine.RemoveAt(0); // the oldest is popped first
            if (mine.Count == 0)
            {
                _recent.Remove(instrument);
            }
        }

        BacklogItem<TControl> item = Rebuilt(entry);
        if (_merging && _entries.Count < Math.Max(1, _limit / 2))
        {
            _merging = false;
            _log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "Stream consumer caught up (" + _entries.Count.ToString(CultureInfo.InvariantCulture)
                    + " messages waiting); " + _merged.ToString(CultureInfo.InvariantCulture) + " updates merged so far");
        }

        return item;
    }

    /// <summary>The entry as an item, rebuilt from its merged wire fields when something was merged in.</summary>
    private BacklogItem<TControl> Rebuilt(Entry entry)
    {
        if (entry.Message is not { } message)
        {
            return new BacklogItem<TControl>(BacklogItemKind.Control, null, null, entry.Control);
        }

        if (entry.MergedWire is not { } merged)
        {
            return new BacklogItem<TControl>(BacklogItemKind.Message, message, entry.Wire, null);
        }

        bool failed = false;
        StreamMessage rebuilt;
        try
        {
            rebuilt = StreamMessages.Parse(merged, ParseContext.Default with { OnStreamFailure = _ => failed = true });
        }
        catch (Exception) // defensive: parsing never throws
        {
            failed = true;
            rebuilt = message;
        }

        if (failed || rebuilt.GetType() != message.GetType())
        {
            // Deliver the latest update rather than nothing.
            _log.Write(
                LogCategory.Stream, LogLevel.Warning, "Could not rebuild a merged \"" + message.T + "\" stream message");
            return new BacklogItem<TControl>(BacklogItemKind.Message, message, merged, null);
        }

        return new BacklogItem<TControl>(BacklogItemKind.Message, rebuilt, merged, null);
    }

    /// <summary><c>e|tk</c> of any wire object carrying both (feeds, acks, unknown types), else <see langword="null"/>.</summary>
    private static string? InstrumentOf(IReadOnlyDictionary<string, object?>? wire)
    {
        if (wire is null || !wire.TryGetValue("e", out object? exchange) || !wire.TryGetValue("tk", out object? token)
            || exchange is null || token is null)
        {
            return null;
        }

        return KeyText(exchange) + "|" + KeyText(token);
    }

    /// <summary>An <c>e</c> / <c>tk</c> value as text: a string as is, a JSON number by its exact text.</summary>
    private static string KeyText(object value) => value switch
    {
        string text => text,
        JsonNumber number => number.Text,
        _ => Protocol.Json(value),
    };

    /// <summary>One waiting entry.</summary>
    private sealed class Entry
    {
        public Entry(StreamMessage message, IReadOnlyDictionary<string, object?>? wire)
        {
            Message = message;
            Wire = wire;
            Instrument = InstrumentOf(wire);
            Feed = Instrument is null ? null : message switch
            {
                TouchlineFeed => "tf",
                DepthFeed => "df",
                _ => null,
            };
        }

        public Entry(TControl control) => Control = control;

        /// <summary>The latest message merged into this entry, or <see langword="null"/> for a control entry.</summary>
        public StreamMessage? Message { get; set; }

        public IReadOnlyDictionary<string, object?>? Wire { get; }

        public TControl? Control { get; }

        public string? Instrument { get; }

        /// <summary>The feed type (<c>tf</c> / <c>df</c>) of a feed of an instrument; else <see langword="null"/>.</summary>
        public string? Feed { get; }

        /// <summary>The merged wire fields, once something was merged into the entry (it is then rebuilt).</summary>
        public OrderedMap? MergedWire { get; private set; }

        public IReadOnlyDictionary<string, object?> WireRecord =>
            (IReadOnlyDictionary<string, object?>?)MergedWire ?? Wire ?? ModelSupport.EmptyMap;

        public void MergeIn(IEnumerable<KeyValuePair<string, object?>> fields)
        {
            var merged = new OrderedMap();
            foreach (KeyValuePair<string, object?> field in WireRecord)
            {
                merged.Set(field.Key, field.Value);
            }

            foreach (KeyValuePair<string, object?> field in fields)
            {
                merged.Set(field.Key, field.Value);
            }

            MergedWire = merged;
        }
    }
}

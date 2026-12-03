using System.Collections.Concurrent;
using System.Collections.Frozen;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Instruments;

/// <summary>
/// The parsed-row cache of one client (contract §8.4; Python <c>_contract_cache.py</c>), used by <c>OptionGreeks</c>,
/// <c>PlaceSlicedOrder</c>, the live option chain and <c>Instruments()</c>, which returns <see cref="Index.Rows"/> as it
/// is: the rows must stay read-only and the list complete, in file order.
/// </summary>
/// <remarks>
/// One entry per exchange, keyed by the file's full path, modification time (100 ns ticks) and size: a refreshed file is
/// parsed again and the old entry dropped. Concurrent first calls for one version parse once: the others wait for that
/// parse (a <see cref="Lazy{T}"/> per version, so nothing else is blocked). A failed parse reaches every caller waiting
/// for it and is retried by the next call. Thread-safe.
/// </remarks>
internal sealed class RowCache
{
    private readonly Func<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> _parse;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>A cache parsing with <see cref="Parser.Load"/>.</summary>
    public RowCache()
        : this(Parser.Load)
    {
    }

    /// <summary>A cache parsing with <paramref name="parse"/> (tests count the parses).</summary>
    /// <param name="parse">Reads and parses a file; <see cref="FileNotFoundException"/> when it is gone.</param>
    public RowCache(Func<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        _parse = parse;
    }

    /// <summary>How many exchanges have an entry (at most one each).</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// The index of <paramref name="file"/>, the script master of <paramref name="exchange"/>: the cached one while the
    /// file is unchanged, else parsed now (once, however many callers ask at the same time).
    /// </summary>
    /// <param name="exchange">The exchange code (one entry each).</param>
    /// <param name="file">The downloaded file.</param>
    /// <returns>The index; the same object until the file changes.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist (the caller downloads it once more).</exception>
    /// <exception cref="Errors.ResponseParseException">It is not a valid script master.</exception>
    public Index Get(string exchange, string file)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(file);

        // The key is read before the file: content newer than its key only costs a parse more.
        FileKey key = KeyOf(file);
        Entry entry = _entries.AddOrUpdate(
            exchange,
            _ => NewEntry(key, file),
            (_, current) => current.Key == key ? current : NewEntry(key, file));
        try
        {
            return entry.Index.Value;
        }
        catch (Exception)
        {
            // Never keep a failure: the next call parses again.
            _entries.TryRemove(new KeyValuePair<string, Entry>(exchange, entry));
            throw;
        }
    }

    /// <summary>Builds the §8.4 indexes of <paramref name="rows"/>.</summary>
    internal static Index Build(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        var options = new Dictionary<string, List<IReadOnlyDictionary<string, string>>>(StringComparer.Ordinal);
        var futures = new Dictionary<(string, string), List<IReadOnlyDictionary<string, string>>>();
        var series = new Dictionary<(string, string), List<IReadOnlyDictionary<string, string>>>();
        var instruments = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (IReadOnlyDictionary<string, string> row in rows)
        {
            string name = Normal(row.GetValueOrDefault("TradingSymbol", ""));
            if (name.Length > 0)
            {
                instruments.TryAdd(name, row);
            }

            string instrument = row.GetValueOrDefault("Instrument", "").ToUpperInvariant();
            (string, string) underlying = (Normal(row.GetValueOrDefault("Symbol", "")), Normal(row.GetValueOrDefault("Exchange", "")));
            if (instrument.StartsWith("OPT", StringComparison.Ordinal))
            {
                if (name.Length > 0)
                {
                    Add(options, name, row);
                }

                Add(series, underlying, row);
            }
            else if (instrument.StartsWith("FUT", StringComparison.Ordinal))
            {
                Add(futures, underlying, row);
            }
        }

        return new Index(rows, Frozen(options), Frozen(futures), instruments.ToFrozenDictionary(StringComparer.Ordinal), Frozen(series));
    }

    /// <summary>Trimmed (Python <c>str.strip()</c>) and upper-cased.</summary>
    private static string Normal(string text) => Whitespace.Strip(text).ToUpperInvariant();

    private static void Add<TKey>(Dictionary<TKey, List<IReadOnlyDictionary<string, string>>> buckets, TKey key, IReadOnlyDictionary<string, string> row)
        where TKey : notnull
    {
        if (!buckets.TryGetValue(key, out List<IReadOnlyDictionary<string, string>>? bucket))
        {
            bucket = [];
            buckets[key] = bucket;
        }

        bucket.Add(row);
    }

    private static FrozenDictionary<TKey, IReadOnlyList<IReadOnlyDictionary<string, string>>> Frozen<TKey>(
        Dictionary<TKey, List<IReadOnlyDictionary<string, string>>> buckets)
        where TKey : notnull =>
        buckets.ToFrozenDictionary(pair => pair.Key, pair => (IReadOnlyList<IReadOnlyDictionary<string, string>>)pair.Value.AsReadOnly(), buckets.Comparer);

    /// <summary>The file's version; <see cref="FileNotFoundException"/> when it does not exist.</summary>
    private static FileKey KeyOf(string file)
    {
        string full = Path.GetFullPath(file);
        var info = new FileInfo(full);
        if (!info.Exists)
        {
            throw new FileNotFoundException("the script master file does not exist", Path.GetFileName(full));
        }

        return new FileKey(full, info.LastWriteTimeUtc.Ticks, info.Length);
    }

    private Entry NewEntry(FileKey key, string file) =>
        new(key, new Lazy<Index>(() => Build(_parse(file)), LazyThreadSafetyMode.ExecutionAndPublication));

    /// <summary>
    /// The indexes of one parsed script master (contract §8.4), each keeping the file's row order. Shared by every
    /// caller: read-only.
    /// </summary>
    internal sealed class Index
    {
        private static readonly IReadOnlyList<IReadOnlyDictionary<string, string>> None = [];

        private readonly FrozenDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> _options;
        private readonly FrozenDictionary<(string, string), IReadOnlyList<IReadOnlyDictionary<string, string>>> _futures;
        private readonly FrozenDictionary<string, IReadOnlyDictionary<string, string>> _instruments;
        private readonly FrozenDictionary<(string, string), IReadOnlyList<IReadOnlyDictionary<string, string>>> _series;

        internal Index(
            IReadOnlyList<IReadOnlyDictionary<string, string>> rows,
            FrozenDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> options,
            FrozenDictionary<(string, string), IReadOnlyList<IReadOnlyDictionary<string, string>>> futures,
            FrozenDictionary<string, IReadOnlyDictionary<string, string>> instruments,
            FrozenDictionary<(string, string), IReadOnlyList<IReadOnlyDictionary<string, string>>> series)
        {
            Rows = rows;
            _options = options;
            _futures = futures;
            _instruments = instruments;
            _series = series;
        }

        /// <summary>Every row, in file order.</summary>
        public IReadOnlyList<IReadOnlyDictionary<string, string>> Rows { get; }

        /// <summary>The option rows (<c>Instrument</c> starting <c>OPT</c>) with this <c>TradingSymbol</c> (trimmed, any case), in file order.</summary>
        /// <param name="tradingSymbol">The trading symbol.</param>
        /// <returns>The rows; empty when there is none.</returns>
        public IReadOnlyList<IReadOnlyDictionary<string, string>> OptionRows(string tradingSymbol) =>
            _options.GetValueOrDefault(Normal(tradingSymbol), None);

        /// <summary>
        /// The future rows (<c>Instrument</c> starting <c>FUT</c>) of one <c>Symbol</c> on one <c>Exchange</c> (trimmed, any
        /// case), in file order. A caller that needs contract §10.4's <c>OPT</c>→<c>FUT</c> fallback asks for each symbol
        /// in turn.
        /// </summary>
        /// <param name="symbol">The <c>Symbol</c>.</param>
        /// <param name="exchange">The <c>Exchange</c>.</param>
        /// <returns>The rows; empty when there is none.</returns>
        public IReadOnlyList<IReadOnlyDictionary<string, string>> FutureRows(string symbol, string exchange) =>
            _futures.GetValueOrDefault((Normal(symbol), Normal(exchange)), None);

        /// <summary>The first row of any instrument with this <c>TradingSymbol</c> (trimmed, any case): what <c>PlaceSlicedOrder</c> resolves (§5.7).</summary>
        /// <param name="tradingSymbol">The trading symbol.</param>
        /// <returns>The row, or <see langword="null"/> when there is none.</returns>
        public IReadOnlyDictionary<string, string>? InstrumentRow(string tradingSymbol) =>
            _instruments.GetValueOrDefault(Normal(tradingSymbol));

        /// <summary>The option rows of one <c>Symbol</c> on one <c>Exchange</c> (trimmed, any case), every expiry, in file order: the live option chain's series (§9.9).</summary>
        /// <param name="symbol">The <c>Symbol</c>.</param>
        /// <param name="exchange">The <c>Exchange</c>.</param>
        /// <returns>The rows; empty when there is none.</returns>
        public IReadOnlyList<IReadOnlyDictionary<string, string>> OptionSeries(string symbol, string exchange) =>
            _series.GetValueOrDefault((Normal(symbol), Normal(exchange)), None);

        /// <summary>The <c>Symbol</c>s (trimmed, upper-cased) that have option rows on <paramref name="exchange"/> (any case): the live option chain's no-match hint (§9.9).</summary>
        /// <param name="exchange">The <c>Exchange</c>.</param>
        /// <returns>The symbols, unordered.</returns>
        public IEnumerable<string> OptionSymbols(string exchange)
        {
            string wanted = Normal(exchange);
            return _series.Keys.Where(key => key.Item2 == wanted).Select(key => key.Item1);
        }
    }

    /// <summary>A file version: its full path, modification time and size.</summary>
    private readonly record struct FileKey(string Path, long ModifiedTicks, long Size);

    /// <summary>A cached index (parsed on first use) and the file version it is built from.</summary>
    private sealed record Entry(FileKey Key, Lazy<Index> Index);
}

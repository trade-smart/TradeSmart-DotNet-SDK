using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Core.Streaming.Chain;

/// <summary>
/// One live option chain (contract §9.9): its contract list, window, held keys, the values and receive instant of each
/// fed key, its waiting updates and its recentres. The public <see cref="LiveOptionChain"/> wraps it.
/// </summary>
/// <remarks>
/// <para>
/// Locks. <see cref="_op"/> orders the window changes (the factory's first window, explicit and automatic recentres,
/// the release at close); it is taken before the engine's lock and never inside it, and never across I/O (a recentre
/// reads the script master first). <see cref="_state"/> guards the fields below; it is taken inside the engine's lock
/// (the feed runs on the reader thread under it) and is never held while calling the engine.
/// </para>
/// <para>
/// The feed only records, marks keys as waiting and queues an automatic move on the thread pool; <c>Updated</c> runs only
/// on the stream's callbacks thread, which takes the waiting rows (<see cref="TakePending"/>) or asks for the row of a
/// key the client's handlers just saw (<see cref="NotifyDelivered"/>).
/// </para>
/// </remarks>
internal sealed class ChainCore : IChainFeed
{
    /// <summary>The longest window: <c>count</c> listed strikes on each side (the REST <c>GetOptionChain</c> cap).</summary>
    public const int MaxCount = 50;

    /// <summary>At most one automatic try (first window or recentre) per 5 s, from the previous try's start.</summary>
    public static readonly TimeSpan RecenterCooldown = TimeSpan.FromSeconds(5);

    private const string ClosedMessage = "live option chain is closed";

    private readonly IChainHost _host;
    private readonly IChainOwner _owner;
    private readonly int _count;
    private readonly string? _underlying;
    private readonly bool _autoRecenter;

    /// <summary>Whether the first centre comes from the underlying (no strike given).</summary>
    private readonly bool _centreFromUnderlying;

    private readonly Lock _op = new();
    private readonly Lock _state = new();

    /// <summary>Each fed key's merged values and the receive instant of its last touchline message (none: seeded).</summary>
    private readonly Dictionary<string, Fed> _fed = new(StringComparer.Ordinal);

    /// <summary>The keys whose updates wait for <see cref="TakePending"/>.</summary>
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);

    // Guarded by _state.
    private IReadOnlyList<ChainContract> _series;
    private List<decimal> _listed;
    private decimal? _centre;
    private IReadOnlyList<decimal> _strikes = [];
    private IReadOnlyList<ChainContract> _contracts = [];
    private Dictionary<string, ChainContract> _byKey = new(StringComparer.Ordinal);
    private bool _markerWaiting;
    private bool _moveQueued;
    private long? _lastTry;
    private Latch? _move;

    /// <summary>Written under <see cref="_state"/>.</summary>
    private volatile bool _closed;

    /// <summary>
    /// The stream closed the chain (<see cref="Abandon"/> came first, before any <see cref="Close"/>): the factory's
    /// reason to throw. A chain closed by its own <c>Dispose</c> first (possibly from an <c>Updated</c> handler before
    /// the factory returned) is returned closed, even when the stream stops right after. Written under
    /// <see cref="_state"/>, before <see cref="_closed"/>.
    /// </summary>
    private volatile bool _abandoned;

    /// <summary>A chain on <paramref name="series"/>; nothing is registered or held until <see cref="Start"/>.</summary>
    public ChainCore(IChainHost host, Arguments arguments, ChainSeries series, IChainOwner owner)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(owner);
        _host = host;
        _owner = owner;
        Exchange = arguments.Exchange;
        Symbol = arguments.Symbol;
        Expiry = series.Expiry;
        _count = arguments.Count;
        _underlying = arguments.Underlying;
        _autoRecenter = arguments.AutoRecenter;
        _centreFromUnderlying = arguments.Strike is null;
        _series = series.Contracts;
        _listed = ListedOf(series.Contracts);
    }

    /// <summary>The exchange as passed.</summary>
    public Exchange Exchange { get; }

    /// <summary>The exchange code, such as <c>NFO</c>.</summary>
    public string ExchangeCode => Exchange.Wire;

    /// <summary>The symbol as passed, trimmed.</summary>
    public string Symbol { get; }

    /// <summary>The series' expiry.</summary>
    public DateOnly Expiry { get; }

    /// <summary>Whether the chain is closed.</summary>
    public bool IsClosed => _closed;

    /// <summary>The public chain: its <c>Updated</c> handlers.</summary>
    public IChainOwner Owner => _owner;

    /// <summary>The pivot, or <see langword="null"/> while there is no window yet.</summary>
    public decimal? Centre
    {
        get
        {
            lock (_state)
            {
                return _centre;
            }
        }
    }

    /// <summary>The window's strikes, ascending.</summary>
    public IReadOnlyList<decimal> Strikes
    {
        get
        {
            lock (_state)
            {
                return _strikes;
            }
        }
    }

    // --- the factory -----------------------------------------------------------------------------------

    /// <summary>
    /// The factory's checks (§9.9), before anything is downloaded or subscribed: an exchange with options in the script
    /// master (NFO, BFO, MCX, CDS, BCD), a non-blank symbol, a count from 1 to 50, an underlying for an automatic
    /// recentre, a strike or an underlying, a strike that is a decimal, an underlying that is one instrument key.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="symbol"/> or <paramref name="parameters"/> is <see langword="null"/>.</exception>
    /// <exception cref="RequestValidationException">An argument the contract refuses, naming its field.</exception>
    public static Arguments Check(Exchange exchange, string symbol, OptionChainParams parameters)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        ArgumentNullException.ThrowIfNull(parameters);
        if (!exchange.IsKnown || !ExpiryInstants.Closes.ContainsKey(exchange.Wire))
        {
            throw RequestValidationException.Of(
                "exchange", "value_error", "the exchange has no options in the script master; use one of BCD, BFO, CDS, MCX, NFO");
        }

        string name = Whitespace.Strip(symbol);
        if (name.Length == 0)
        {
            throw RequestValidationException.Of("symbol", "value_error", "the symbol must not be blank");
        }

        if (parameters.Count is < 1 or > MaxCount)
        {
            throw RequestValidationException.Of(
                "count", "value_error", "count must be from 1 to " + MaxCount.ToString(CultureInfo.InvariantCulture));
        }

        if (parameters.AutoRecenter && parameters.Underlying is null)
        {
            throw RequestValidationException.Of("auto_recenter", "value_error", "auto_recenter needs underlying");
        }

        if (parameters.Strike is null && parameters.Underlying is null)
        {
            throw RequestValidationException.Of("strike", "value_error", "give strike, underlying or both");
        }

        decimal? strike = parameters.Strike is { } given ? Decimal(given, "strike") : null;
        string? underlying = null;
        if (parameters.Underlying is { } key)
        {
            try
            {
                underlying = ScripKeys.One(key).ToString();
            }
            catch (RequestValidationException)
            {
                throw RequestValidationException.Of(
                    "underlying", "value_error", "underlying must be one instrument key, such as NSE|26000");
            }
        }

        return new Arguments(exchange, name, parameters.Expiry, strike, parameters.Count, underlying, parameters.AutoRecenter);
    }

    /// <summary>A strike or price as a decimal.</summary>
    /// <exception cref="RequestValidationException">Not a finite decimal, naming <paramref name="field"/>.</exception>
    public static decimal Decimal(PriceInput value, string field)
    {
        string text = PriceText.Of(value, field);
        return Decimals.TryParse(text, out decimal number)
            ? number
            : throw RequestValidationException.Of(field, "decimal_parsing", "expected a decimal");
    }

    /// <summary>The series from the stream's script master.</summary>
    /// <exception cref="ArgumentException">No contract matches.</exception>
    public static ChainSeries Load(IChainHost host, Arguments arguments, CancellationToken cancellationToken)
    {
        RowCache.Index index = host.Index(arguments.Exchange, cancellationToken);
        return ChainWindow.SeriesContracts(
            index, arguments.Exchange.Wire, arguments.Symbol, arguments.Expiry, host.Time.GetUtcNow());
    }

    /// <summary>The async form of <see cref="Load"/>.</summary>
    public static async Task<ChainSeries> LoadAsync(IChainHost host, Arguments arguments, CancellationToken cancellationToken)
    {
        RowCache.Index index = await host.IndexAsync(arguments.Exchange, cancellationToken).ConfigureAwait(false);
        return ChainWindow.SeriesContracts(
            index, arguments.Exchange.Wire, arguments.Symbol, arguments.Expiry, host.Time.GetUtcNow());
    }

    /// <summary>
    /// Registers with the stream and holds the first window, or only the underlying (no strike). With no strike and an
    /// underlying someone already held (no new acknowledgement comes), its known positive price makes the first window
    /// here (that counts as the first automatic try); a move the feed queued meanwhile is returned to wait for. On
    /// failure the chain is closed (its keys released) and the error thrown.
    /// </summary>
    /// <returns>A move to wait for before the chain is returned, or <see langword="null"/>.</returns>
    /// <exception cref="SubscriptionLimitException">Over the 1000 limit; the chain is closed, nothing stays held.</exception>
    /// <exception cref="TradeSmartException">The stream is closing.</exception>
    public Latch? Start(decimal? strike)
    {
        try
        {
            _host.Register(this);
            bool known = false;
            lock (_op)
            {
                if (strike is { } centre)
                {
                    MoveTo(centre, null);
                }
                else if (_underlying is { } underlying)
                {
                    known = _host.IsHeld(underlying);
                    _host.Acquire(this, [underlying]);
                }
            }

            _host.Held();
            EnsureNotAbandoned();
            if (_closed || strike is not null || !known)
            {
                return null;
            }

            Latch? due;
            Latch? queued;
            lock (_state)
            {
                due = DueMoveLocked();
                queued = due is null && _moveQueued ? _move : null;
            }

            if (due is not null)
            {
                AutomaticMove(due, fromFactory: true); // here, so a refusal reaches the caller
            }

            return queued;
        }
        catch (Exception)
        {
            Close();
            throw;
        }
    }

    /// <summary>
    /// After the factory waited for <see cref="Start"/>'s move: the closed error when the stream closed the chain
    /// meanwhile (a chain disposed from its own <c>Updated</c> is returned closed).
    /// </summary>
    public void EnsureStarted() => EnsureNotAbandoned();

    // --- reading ---------------------------------------------------------------------------------------

    /// <summary>The window's rows, by strike, then CE before PE.</summary>
    public IReadOnlyList<ChainRow> Rows()
    {
        lock (_state)
        {
            return [.. _contracts.Select(c => Row(c))];
        }
    }

    /// <summary>The current values: contracts with no values yet are named in <c>Missing</c>; <c>FetchedAt</c> is now.</summary>
    public OptionChainSnapshot Snapshot()
    {
        var rows = new List<ChainRow>();
        var missing = new List<string>();
        lock (_state)
        {
            foreach (ChainContract contract in _contracts)
            {
                if (_fed.ContainsKey(contract.Key))
                {
                    rows.Add(Row(contract));
                }
                else
                {
                    missing.Add(contract.TradingSymbol.Length > 0 ? contract.TradingSymbol : contract.Token);
                }
            }
        }

        return new OptionChainSnapshot(ExchangeCode, Symbol, _host.Time.GetUtcNow().ToOffset(FieldTypes.Ist), rows, missing);
    }

    /// <summary>The fields of <c>ToString</c> after the class name.</summary>
    public string Describe()
    {
        decimal? centre = Centre;
        return "exchange=" + ExchangeCode + ", symbol=" + Symbol + ", expiry="
            + Expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ", centre="
            + (centre is { } c ? Decimals.Plain(c) : "null") + ", closed=" + (_closed ? "true" : "false");
    }

    // Guarded by _state (the caller holds it).
    private ChainRow Row(ChainContract contract)
    {
        _fed.TryGetValue(contract.Key, out Fed? fed);
        IReadOnlyDictionary<string, string>? v = fed?.Values;
        return new ChainRow(
            contract.Strike,
            contract.OptionType,
            contract.TradingSymbol,
            contract.Token,
            Price(v, "lp"),
            Amount(v, "oi"),
            Amount(v, "v"),
            Price(v, "c"),
            Price(v, "bp1"),
            Price(v, "sp1"),
            Amount(v, "poi"),
            fed?.At?.ToOffset(FieldTypes.Ist));
    }

    private static decimal? Price(IReadOnlyDictionary<string, string>? values, string key)
    {
        if (values is null || !values.TryGetValue(key, out string? text))
        {
            return null;
        }

        try
        {
            return FieldTypes.StreamPrice(text);
        }
        catch (FieldParseException)
        {
            return null; // unparsable
        }
    }

    private static decimal? Amount(IReadOnlyDictionary<string, string>? values, string key)
    {
        if (values is null || !values.TryGetValue(key, out string? text))
        {
            return null;
        }

        try
        {
            return FieldTypes.Volume(text);
        }
        catch (FieldParseException)
        {
            return null; // unparsable
        }
    }

    // --- updates ---------------------------------------------------------------------------------------

    /// <summary>
    /// The rows of the window keys whose updates wait (latest values, window order); they leave the set. A waiting key
    /// a move acquired but has not committed yet stays (the commit signals it). Empty once closed.
    /// </summary>
    public IReadOnlyList<ChainRow> TakePending()
    {
        lock (_state)
        {
            _markerWaiting = false;
            if (_closed)
            {
                _pending.Clear();
                return [];
            }

            var rows = new List<ChainRow>();
            foreach (ChainContract contract in _contracts)
            {
                if (_pending.Remove(contract.Key))
                {
                    rows.Add(Row(contract));
                }
            }

            return rows;
        }
    }

    /// <summary>
    /// A touchline message of <paramref name="key"/> reached the client's handlers: the row to raise <c>Updated</c> for
    /// (after the client's own handler), or <see langword="null"/> when the chain is closed, has no handler or lacks the
    /// key. A key a move acquired but has not committed yet waits like a chain-only update.
    /// </summary>
    public ChainRow? NotifyDelivered(string key)
    {
        lock (_state)
        {
            if (_closed || !_owner.HasUpdated)
            {
                return null;
            }

            if (!_byKey.TryGetValue(key, out ChainContract? contract))
            {
                if (_fed.TryGetValue(key, out Fed? fed) && fed.At is not null && key != _underlying)
                {
                    _pending.Add(key); // fed while held, not in the window yet
                }

                return null;
            }

            return Row(contract);
        }
    }

    /// <inheritdoc/>
    public void Touchline(
        string key, IReadOnlyDictionary<string, string> values, DateTimeOffset receivedAt, bool deliveredToClient)
    {
        bool signal = false;
        Latch? queued = null;
        lock (_state)
        {
            if (_closed)
            {
                return;
            }

            if (key == _underlying)
            {
                queued = DueMoveLocked();
            }
            else
            {
                _fed[key] = new Fed(values, receivedAt);
                if (!deliveredToClient && _owner.HasUpdated)
                {
                    _pending.Add(key);
                    signal = !_markerWaiting;
                    _markerWaiting = true;
                }
            }
        }

        if (signal)
        {
            _host.Pending(this);
        }

        if (queued is not null)
        {
            Launch(queued);
        }
    }

    /// <inheritdoc/>
    public void Merged(string key, IReadOnlyDictionary<string, string> values)
    {
        lock (_state)
        {
            if (!_closed && key != _underlying)
            {
                _fed[key] = new Fed(values, _fed.TryGetValue(key, out Fed? old) ? old.At : null);
            }
        }
    }

    // --- moves -----------------------------------------------------------------------------------------

    /// <summary>
    /// An automatic try is due (no window yet, or a recentre by at least 2 listed strikes) outside the 5-second wait:
    /// records its start and returns the signal of the move to run, else <see langword="null"/>. Never takes the engine's
    /// lock (the feed calls it under it).
    /// </summary>
    private Latch? DueMoveLocked()
    {
        if (_closed || _underlying is null || _moveQueued)
        {
            return null;
        }

        if (_centre is null && !_centreFromUnderlying)
        {
            return null; // the factory makes the first window from the strike
        }

        if (UnderlyingPrice() is not { } price)
        {
            return null;
        }

        if (_centre is { } current && !(_autoRecenter && ChainWindow.RecenterTarget(_listed, current, price) is not null))
        {
            return null;
        }

        long now = _host.Time.GetTimestamp();
        if (_lastTry is { } last && _host.Time.GetElapsedTime(last, now) < RecenterCooldown)
        {
            return null;
        }

        _lastTry = now;
        _moveQueued = true;
        _move = new Latch();
        return _move;
    }

    private void Launch(Latch done) => _host.QueueMove(() => AutomaticMove(done, fromFactory: false));

    /// <summary>
    /// The first window or an automatic recentre. In the receive path (<paramref name="fromFactory"/> false) nothing is
    /// thrown: a refusal over the limit is logged at WARNING and passed to the stream's <c>Error</c> event, and the old
    /// window is kept. From the factory a refusal is thrown to the caller.
    /// </summary>
    private void AutomaticMove(Latch done, bool fromFactory)
    {
        try
        {
            lock (_op)
            {
                decimal? target = null;
                if (!_closed && UnderlyingPrice() is { } price)
                {
                    lock (_state)
                    {
                        if (_centre is not { } current)
                        {
                            target = price;
                        }
                        else if (_autoRecenter)
                        {
                            target = ChainWindow.RecenterTarget(_listed, current, price);
                        }
                    }
                }

                if (target is { } to)
                {
                    MoveTo(to, null);
                }
            }
        }
        catch (SubscriptionLimitException e) when (!fromFactory)
        {
            _host.Log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "live option chain window not moved (old window kept): " + e.Message);
            _host.ReceivePathError(e);
        }
        catch (TradeSmartException e) when (!fromFactory && e is not SubscriptionLimitException)
        {
            // The chain or the stream closed meanwhile.
            _host.Log.Write(LogCategory.Stream, LogLevel.Debug, "live option chain move skipped: " + e.Message);
        }
        catch (Exception e) when (!fromFactory)
        {
            _host.Log.Write(LogCategory.Stream, LogLevel.Error, "live option chain move failed: " + e.GetType().Name);
        }
        finally
        {
            lock (_state)
            {
                _moveQueued = false;
            }

            done.Set();
        }
    }

    /// <summary>The underlying's last price; <see langword="null"/> while unknown or not positive.</summary>
    private decimal? UnderlyingPrice()
    {
        if (_underlying is not { } key || _host.Snapshot(key) is not { } values)
        {
            return null;
        }

        decimal? price = Price(values, "lp");
        return price > 0 ? price : null;
    }

    /// <summary>
    /// Moves the window to the listed strike nearest <paramref name="target"/> (<see cref="_op"/> is held): acquire the new
    /// keys (over the limit this throws and changes nothing), commit, release the dropped keys. <paramref name="fresh"/>:
    /// a contract list just read from the script master, else the current one.
    /// </summary>
    private void MoveTo(decimal target, ChainSeries? fresh)
    {
        IReadOnlyList<ChainContract> all;
        List<decimal> listedNow;
        lock (_state)
        {
            all = fresh?.Contracts ?? _series;
            listedNow = fresh is not null ? ListedOf(all) : _listed;
        }

        IReadOnlyList<decimal> window = ChainWindow.SelectWindow(listedNow, target, _count);
        decimal pivot = listedNow[ChainWindow.NearestIndex(listedNow, target)];
        var chosen = new HashSet<decimal>(window);
        List<ChainContract> picked = [.. all.Where(c => chosen.Contains(c.Strike))];
        var keys = new List<string>(picked.Count + 1);
        keys.AddRange(picked.Select(c => c.Key).Distinct(StringComparer.Ordinal));
        if (_underlying is { } underlying && !keys.Contains(underlying, StringComparer.Ordinal))
        {
            keys.Add(underlying);
        }

        // Built before the commit, with the indexer: two script-master rows with one token (the last one wins) must not
        // throw half-way through the commit below.
        var byKey = new Dictionary<string, ChainContract>(StringComparer.Ordinal);
        foreach (ChainContract contract in picked)
        {
            byKey[contract.Key] = contract;
        }

        IReadOnlySet<string> before = _host.HeldBy(this);
        _host.Acquire(this, keys.Where(k => !before.Contains(k))); // over the limit: throws, nothing changed
        EnsureOpen(); // closed meanwhile: whoever closed it releases what it holds

        bool signal;
        lock (_state)
        {
            if (fresh is not null)
            {
                _series = fresh.Contracts;
                _listed = listedNow;
            }

            _centre = pivot;
            _strikes = window;
            _contracts = picked.AsReadOnly();
            _byKey = byKey;
            signal = _pending.Count > 0 && !_markerWaiting;
            _markerWaiting |= signal;
        }

        if (signal)
        {
            _host.Pending(this); // updates that came in before the commit
        }

        var keep = new HashSet<string>(keys, StringComparer.Ordinal);
        List<string> dropped = [.. _host.HeldBy(this).Where(k => !keep.Contains(k)).Order(StringComparer.Ordinal)];
        if (dropped.Count > 0)
        {
            _host.Release(this, dropped);
            lock (_state)
            {
                foreach (string key in dropped)
                {
                    _fed.Remove(key); // their feed has ended: no later instant comes
                    _pending.Remove(key);
                }
            }
        }
    }

    // --- recentre and close ----------------------------------------------------------------------------

    /// <summary>
    /// Reads the script master again for the chain's series, then moves the window to <paramref name="strike"/>
    /// (contract §9.9: strikes listed since are used).
    /// </summary>
    /// <exception cref="ArgumentException">The expiry is no longer listed; the chain is unchanged.</exception>
    /// <exception cref="SubscriptionLimitException">Over the limit; the chain is unchanged.</exception>
    /// <exception cref="TradeSmartException">The chain is closed (also when closed meanwhile), or the download's error.</exception>
    public void Recenter(decimal strike, CancellationToken cancellationToken)
    {
        EnsureOpen();
        RowCache.Index index;
        try
        {
            index = _host.Index(Exchange, cancellationToken);
        }
        catch (Exception)
        {
            EnsureOpen(); // closed meanwhile: that is the error to report
            throw;
        }

        MoveAfterRead(strike, index);
    }

    /// <summary>The async form of <see cref="Recenter"/>.</summary>
    public async Task RecenterAsync(decimal strike, CancellationToken cancellationToken)
    {
        EnsureOpen();
        RowCache.Index index;
        try
        {
            index = await _host.IndexAsync(Exchange, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            EnsureOpen();
            throw;
        }

        MoveAfterRead(strike, index);
    }

    private void MoveAfterRead(decimal strike, RowCache.Index index)
    {
        EnsureOpen();
        // The chain's own expiry: when it is no longer listed this throws ArgumentException, the chain unchanged.
        ChainSeries fresh = ChainWindow.SeriesContracts(index, ExchangeCode, Symbol, Expiry, _host.Time.GetUtcNow());
        lock (_op)
        {
            EnsureOpen();
            MoveTo(strike, fresh);
        }
    }

    /// <summary>
    /// Stops the chain (no further update, its feed unregistered, a queued move does nothing), then, after the window
    /// change in progress, releases every key it holds. Idempotent.
    /// </summary>
    public void Close()
    {
        Stop();
        lock (_op)
        {
            IReadOnlySet<string> held = _host.HeldBy(this);
            if (held.Count > 0)
            {
                _host.Release(this, held.Order(StringComparer.Ordinal));
            }
        }
    }

    /// <summary>The stream is closing: stop and drop the holdings without a <c>u</c>. Never waits for a move.</summary>
    public void Abandon()
    {
        Latch? waiting;
        lock (_state)
        {
            _abandoned |= !_closed; // not when a Dispose closed it first
            _closed = true;
            _pending.Clear();
            waiting = _move;
        }

        _host.Drop(this);
        waiting?.Set();
    }

    private void Stop()
    {
        bool first;
        Latch? waiting;
        lock (_state)
        {
            first = !_closed;
            _closed = true;
            _pending.Clear();
            waiting = _move;
        }

        if (first)
        {
            _host.Unregister(this);
        }

        waiting?.Set(); // a factory waiting for the first window finds the chain closed
    }

    private void EnsureOpen()
    {
        if (_closed)
        {
            throw new TradeSmartException(ClosedMessage);
        }
    }

    /// <summary>
    /// The factory's check once the first window is held: the closed error when the stream closed the chain (stopping or
    /// ending), also when an <c>Updated</c> handler disposed it afterwards. The first acknowledgement can raise
    /// <c>Updated</c> before the factory returns; a handler that disposes the chain first gets it back closed, never an
    /// error.
    /// </summary>
    private void EnsureNotAbandoned()
    {
        if (_abandoned)
        {
            throw new TradeSmartException(ClosedMessage);
        }
    }

    private static List<decimal> ListedOf(IReadOnlyList<ChainContract> contracts) =>
        ChainWindow.Listed(contracts.Select(c => c.Strike));

    /// <summary>The checked factory arguments.</summary>
    /// <param name="Exchange">The exchange (one with options).</param>
    /// <param name="Symbol">The symbol as passed, trimmed.</param>
    /// <param name="Expiry">The expiry, or <see langword="null"/> for the nearest unexpired one.</param>
    /// <param name="Strike">The centre, or <see langword="null"/> for the underlying's price.</param>
    /// <param name="Count">Listed strikes on each side.</param>
    /// <param name="Underlying">The underlying's <c>EXCH|TOKEN</c>, or <see langword="null"/>.</param>
    /// <param name="AutoRecenter">Whether to follow the underlying.</param>
    internal sealed record Arguments(
        Exchange Exchange, string Symbol, DateOnly? Expiry, decimal? Strike, int Count, string? Underlying, bool AutoRecenter);

    /// <summary>One fed key: its merged values and the receive instant of its last touchline message (none: seeded).</summary>
    private sealed record Fed(IReadOnlyDictionary<string, string> Values, DateTimeOffset? At);
}

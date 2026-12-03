using System.Runtime.CompilerServices;
using TradeSmartOnline.Sdk.Core.Testing;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Testing;

/// <summary>
/// An offline TradeSmart server for testing strategy code with the real SDK client and stream (contract §16): no account,
/// keys, network or market hours. It is a small HTTP server and a WebSocket server on <c>127.0.0.1</c> (free ports,
/// started by the constructor); the clients and streams it builds are real <see cref="TradeSmart"/> and
/// <see cref="TradeSmartStream"/> objects pointed at it and already logged in. It never fills, prices or rejects by
/// itself: the test drives every order (<see cref="Accept"/>, <see cref="Fill"/>, <see cref="Trigger"/>,
/// <see cref="Cancel"/>, <see cref="Reject"/>, <see cref="TriggerGtt"/>), sets the market and account data, pushes ticks
/// (<see cref="Tick"/>), and arms failures with <see cref="FailNext"/> and the stream drills (<see cref="DropStream"/>,
/// <see cref="RefuseStreamLogin"/>, <see cref="SilenceStream"/>). Every order change reaches the streams subscribed to
/// orders as an <c>om</c>, and a fill also reaches those subscribed to positions as a <c>pm</c>.
/// </summary>
/// <remarks>
/// <para>
/// Reads keep the production retry count with a 1 ms back-off, so a retried drill costs no real time; orders are never
/// retried; the client-side order rate limit (10 a second, 200 a minute, waits capped at 1 s) still applies, so a test
/// placing more than 200 orders a minute raises <see cref="ClientConfig.OrderRateLimitPerMinute"/> (up to 600; the
/// 10-a-second limit still paces bursts), or accepts real waits with a larger
/// <see cref="ClientConfig.OrderRateLimitMaxWait"/>.
/// Streams reconnect after a 1 ms back-off and send a heartbeat every 0.5 s, so a silence is detected after 1 s.
/// </para>
/// <para>
/// Dispose it when done (<c>using var broker = new OfflineBroker();</c>): <see cref="Dispose"/> stops the streams it
/// built, stops the servers and deletes its private script-master folder (<see cref="InstrumentsDir"/>). Every client and
/// stream it builds keeps it alive, so a helper that returns only the client still works; a broker never disposed is
/// cleaned up by a finalizer once it and all of them are unreachable. Its threads are background threads, so it never
/// keeps a process alive. Thread-safe.
/// </para>
/// </remarks>
public sealed class OfflineBroker : IDisposable, IAsyncDisposable
{
    // Synthetic app credentials, so LoginUrl() and GenerateSession() work against the broker.
    private const string AppKey = "offline-app-key";
    private const string SecretKey = "offline-secret-key";

    /// <summary>The smallest back-off: retries and reconnects keep their count but never wait.</summary>
    private const double NoWait = 0.001;

    /// <summary>Clients' streams send a heartbeat this often (silence is detected after twice as long).</summary>
    private const double Heartbeat = 0.5;

    /// <summary>How long the synthetic login of <see cref="Client"/> stays valid.</summary>
    private static readonly TimeSpan LoginLifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// Each client or stream built by a broker keeps it alive (weak key, strong value), so a helper that returns only the
    /// client still has a running server and its private folder.
    /// </summary>
    private static readonly ConditionalWeakTable<object, OfflineBroker> Owners = new();

    private readonly HttpServer _server;
    private readonly WsServer _streamServer;
    private readonly string _instrumentsDir;
    private readonly BrokerCleanup _cleanup;
    private readonly Lock _gate = new();

    // Guarded by _gate. Weak: the broker never keeps a stream alive (a stream keeps the broker).
    private readonly List<WeakReference<TradeSmartStream>> _streams = [];
    private bool _disposed;

    /// <summary>A broker for the account <paramref name="clientId"/>; its servers start listening at once.</summary>
    /// <param name="clientId">The client id of the offline account (<c>OFFLINE01</c> by default); not empty.</param>
    /// <exception cref="ArgumentException"><paramref name="clientId"/> is empty.</exception>
    public OfflineBroker(string clientId = "OFFLINE01")
    {
        ArgumentException.ThrowIfNullOrEmpty(clientId);
        State = new BrokerState(clientId);
        // Offline script masters go here, never into the user's real cache folder.
        _instrumentsDir = Directory.CreateTempSubdirectory("tradesmart-offline-").FullName;
        _server = new HttpServer(new RestRoutes(State).Handle, "tradesmart-offline-broker");
        _streamServer = new WsServer(State);
        // Stops the servers and deletes the folder on Dispose, or once this broker and every client and stream it built
        // are unreachable (its finalizer). It refers to the servers and the folder only, never to the broker.
        _cleanup = new BrokerCleanup(_server, _streamServer, _instrumentsDir);
    }

    /// <summary>How long <see cref="Dispose"/> waits, in all, for the streams this broker built to close.</summary>
    internal static TimeSpan CloseTimeout { get; } = TimeSpan.FromSeconds(5);

    /// <summary>The client id of the offline account.</summary>
    public string ClientId => State.ClientId;

    /// <summary>
    /// The private script-master folder of the clients and streams built here (a new temporary folder per broker), so an
    /// offline script master never reaches the user's real cache. <see cref="Dispose"/> deletes it.
    /// </summary>
    public string InstrumentsDir => _instrumentsDir;

    /// <summary>The orders the strategy sent, oldest first: a snapshot list of live orders.</summary>
    public IReadOnlyList<OfflineOrder> Orders => State.Orders();

    /// <summary>Every REST call received, oldest first (secrets masked): a snapshot list.</summary>
    /// <remarks>
    /// Calls made at the same time from several threads are recorded in the order they arrived, which may differ from
    /// the order the broker applied them (and so from the order of their order ids); one thread's calls keep their order.
    /// </remarks>
    public IReadOnlyList<OfflineRequest> Requests => State.Requests();

    /// <summary>
    /// How a new order is booked: <c>open</c> (default; <c>OPEN</c>, or <c>TRIGGER_PENDING</c> for a stop order),
    /// <c>pending</c> (<c>PENDING</c> until <see cref="Accept"/>) or <c>reject</c> (<c>REJECTED</c> with
    /// <see cref="DefaultRejectMessage"/>).
    /// </summary>
    /// <exception cref="ArgumentException">Set to another mode.</exception>
    public string DefaultPlace
    {
        get => State.DefaultPlace;
        set => State.DefaultPlace = value;
    }

    /// <summary>The reason given to orders rejected by the <c>reject</c> mode.</summary>
    /// <exception cref="ArgumentNullException">Set to <see langword="null"/>.</exception>
    public string DefaultRejectMessage
    {
        get => State.DefaultRejectMessage;
        set => State.DefaultRejectMessage = value;
    }

    /// <summary>The state behind this broker (the stream server's seam; tests reach it).</summary>
    internal BrokerState State { get; }

    /// <summary>The account only.</summary>
    /// <returns>For example <c>OfflineBroker(clientId=OFFLINE01)</c>.</returns>
    public override string ToString() => "OfflineBroker(clientId=" + ClientId + ")";

    // ------------------------------------------------------------------ lifecycle

    /// <summary>
    /// Disposes the streams built by <see cref="Stream"/>, a stream never started included (waiting up to 5 seconds in all
    /// for them to close), stops the servers and deletes the private script-master folder; no client or stream is built
    /// afterwards. Idempotent. A client built here keeps its settings, but the broker no longer answers it.
    /// </summary>
    public void Dispose()
    {
        Task[] closing = BeginClose();
        try
        {
            // A stream still closing after the timeout is abandoned: its threads are background threads, and the server
            // is cut below.
            _ = Task.WaitAll(closing, CloseTimeout);
        }
        finally
        {
            _cleanup.Dispose();
        }
    }

    /// <summary>As <see cref="Dispose"/>, without blocking a thread while the streams close.</summary>
    /// <returns>Completes once the streams are closed (or 5 seconds passed), the servers stopped and the folder deleted.</returns>
    public async ValueTask DisposeAsync()
    {
        Task[] closing = BeginClose();
        try
        {
            if (closing.Length > 0)
            {
                await Task.WhenAll(closing).WaitAsync(CloseTimeout).ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            // A stream still closing is abandoned: its threads are background threads, and the server is cut below.
        }
        finally
        {
            _cleanup.Dispose();
        }
    }

    /// <summary>Marks the broker disposed (once) and starts closing every stream it built, all at once.</summary>
    private Task[] BeginClose()
    {
        List<TradeSmartStream> open = [];
        lock (_gate)
        {
            if (_disposed)
            {
                return [];
            }

            _disposed = true;
            foreach (WeakReference<TradeSmartStream> reference in _streams)
            {
                if (reference.TryGetTarget(out TradeSmartStream? stream))
                {
                    open.Add(stream);
                }
            }

            _streams.Clear();
        }

        // DisposeAsync, not StopAsync: a stream built but never started is ended too (it can never start afterwards).
        return [.. open.Select(stream => stream.DisposeAsync().AsTask())];
    }

    /// <summary>The broker's server threads still running (a lifecycle test reads them).</summary>
    internal IReadOnlyList<Thread> LiveThreads() => [.. _server.LiveThreads(), .. _streamServer.LiveThreads()];

    // ------------------------------------------------------------------ clients

    /// <summary>
    /// A real <see cref="TradeSmart"/> pointed at the broker and already logged in (a synthetic token valid for 24
    /// hours, so a test never meets the 06:00 IST expiry). <paramref name="config"/> sets client settings, for example
    /// <c>MaxRetries = 0</c> to see a read drill's error instead of the SDK's retry. The URLs are the broker's own and
    /// cannot be set; a back-off, heartbeat or script-master folder left at its default gets the broker's value.
    /// </summary>
    /// <param name="config">The settings; <see langword="null"/> for the defaults.</param>
    /// <returns>The client (dispose it when done).</returns>
    /// <exception cref="ConfigurationException"><paramref name="config"/> sets one of the URLs.</exception>
    /// <exception cref="ObjectDisposedException">The broker is disposed.</exception>
    public TradeSmart Client(ClientConfig? config = null) => Owned(new TradeSmart(ClientId, Options(config)));

    /// <summary>
    /// A real <see cref="TradeSmartStream"/> pointed at the broker's loopback stream server and already logged in (call
    /// <c>Start</c> or <c>StartAsync</c>); the settings follow the rules of <see cref="Client"/>. <see cref="Dispose"/>
    /// stops it, and it keeps the broker alive. Its live option chains (<c>OptionChain</c>) read the broker's script master,
    /// so they work against it with no network and no REST call.
    /// </summary>
    /// <param name="options">The options (their <c>Config</c> sets stream settings); <see langword="null"/> for the defaults.</param>
    /// <returns>The stream (not started).</returns>
    /// <exception cref="ConfigurationException">The configuration sets one of the URLs.</exception>
    /// <exception cref="ObjectDisposedException">The broker is disposed.</exception>
    public TradeSmartStream Stream(TradeSmartStreamOptions? options = null)
    {
        TradeSmartStreamOptions given = options ?? new TradeSmartStreamOptions();
        var stream = new TradeSmartStream(ClientId, Token(), given with { Config = Wired(given.Config ?? ClientConfig.Default) });
        lock (_gate)
        {
            if (_disposed)
            {
                stream.Dispose();
                throw new ObjectDisposedException(nameof(OfflineBroker)); // a Dispose raced this call
            }

            _streams.RemoveAll(reference => !reference.TryGetTarget(out _));
            _streams.Add(new WeakReference<TradeSmartStream>(stream));
        }

        return Owned(stream);
    }

    /// <summary>Keeps this broker (its servers and folder) alive while <paramref name="built"/> is in use.</summary>
    private T Owned<T>(T built)
        where T : class
    {
        Owners.AddOrUpdate(built, this);
        return built;
    }

    /// <summary>The options of <see cref="Client"/>: the synthetic login, the synthetic keys and the wired settings.</summary>
    internal TradeSmartOptions Options(ClientConfig? config) => new()
    {
        Token = Token(),
        AppKey = AppKey,
        SecretKey = SecretKey,
        Config = Wired(config ?? ClientConfig.Default),
    };

    /// <summary>
    /// The settings that point a client at the broker: its URLs, a 1 ms back-off and reconnect back-off, a 0.5 s
    /// heartbeat and the private script-master folder, each unless the caller set it (the URLs can never be set).
    /// </summary>
    private ClientConfig Wired(ClientConfig given)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        ClientConfig defaults = ClientConfig.Default;
        foreach ((string name, bool same) in (ReadOnlySpan<(string, bool)>)[
            ("base_url", given.BaseUrl == defaults.BaseUrl),
            ("ws_url", given.WsUrl == defaults.WsUrl),
            ("authorize_url", given.AuthorizeUrl == defaults.AuthorizeUrl),
            ("script_master_base_url", given.ScriptMasterBaseUrl == defaults.ScriptMasterBaseUrl)])
        {
            if (!same)
            {
                throw new ConfigurationException(
                    "OfflineBroker sets " + name + " itself (it points the client at itself); remove it from the settings");
            }
        }

        string origin = _server.Origin;
        return given with
        {
            BaseUrl = origin + RestRoutes.BasePath.TrimEnd('/'),
            AuthorizeUrl = origin + "/authorize",
            ScriptMasterBaseUrl = origin,
            WsUrl = _streamServer.Url,
            BackoffBase = given.BackoffBase == defaults.BackoffBase ? NoWait : given.BackoffBase,
            BackoffCap = given.BackoffCap == defaults.BackoffCap ? NoWait : given.BackoffCap,
            ReconnectBackoffBase = given.ReconnectBackoffBase == defaults.ReconnectBackoffBase ? NoWait : given.ReconnectBackoffBase,
            ReconnectBackoffCap = given.ReconnectBackoffCap == defaults.ReconnectBackoffCap ? NoWait : given.ReconnectBackoffCap,
            HeartbeatInterval = given.HeartbeatInterval == defaults.HeartbeatInterval ? Heartbeat : given.HeartbeatInterval,
            InstrumentsDir = given.InstrumentsDir ?? _instrumentsDir,
        };
    }

    /// <summary>
    /// A synthetic login valid for 24 hours. Not the real 06:00 IST expiry: the broker cannot move the clock, so that
    /// expiry would only make a test that runs across 06:00 IST fail.
    /// </summary>
    private static AccessToken Token()
    {
        DateTimeOffset issued = BrokerState.Now();
        return AccessToken.Of("offline-token-" + RestRoutes.RandomHex(), issued, issued + LoginLifetime);
    }

    // ------------------------------------------------------------------ state set by the test

    /// <summary>Adds (or replaces) an instrument, served by search, the option chain, quotes, security info and the script master.</summary>
    /// <param name="instrument">The instrument.</param>
    /// <exception cref="ArgumentException">Its tick size or strike is not a number.</exception>
    /// <exception cref="IOException">
    /// The exchange's cached script master cannot be deleted (on Windows: a client is reading it); nothing changes, so the
    /// call can be repeated.
    /// </exception>
    public void AddInstrument(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        OrderedDictionary<string, object?> row = Replies.InstrumentRow(instrument);
        // Stored first, then the cache is deleted: a client reading the script master in between gets a file that the
        // deletion then removes, never a fresh cache without the new instrument.
        OrderedDictionary<string, object?>? previous = State.AddInstrument(instrument.Exchange, instrument.Token, row);
        try
        {
            ForgetScriptMaster(instrument.Exchange);
        }
        catch
        {
            State.UndoAddInstrument(instrument.Exchange, instrument.Token, row, previous);
            throw;
        }
    }

    /// <summary>
    /// Deletes the exchange's cached script master, so the next read gets the new list (the SDK reuses a file written
    /// since the last daily refresh without asking the server).
    /// </summary>
    /// <exception cref="IOException">The file cannot be deleted.</exception>
    private void ForgetScriptMaster(string exchange)
    {
        if (!Exchange.Of(exchange).IsKnown)
        {
            return; // no script master is served for an unknown exchange
        }

        string cached = Path.Join(_instrumentsDir, exchange + "_symbols.txt");
        try
        {
            File.Delete(cached);
            File.Delete(cached + ".checked");
        }
        catch (DirectoryNotFoundException)
        {
            // Disposed: the folder is gone, and nothing reads it any more.
        }
        catch (UnauthorizedAccessException error)
        {
            throw new IOException("the cached script master " + exchange + "_symbols.txt cannot be deleted", error);
        }
    }

    /// <summary>
    /// Sets quote fields: friendly names (<c>lastPrice</c>, <c>open</c>, <c>high</c>, <c>low</c>, <c>close</c>,
    /// <c>volume</c>, <c>oi</c>, <c>changePercent</c>, <c>bid</c>, <c>ask</c>, <c>bidQty</c>, <c>askQty</c>) or the API's
    /// wire keys; a number as text, a <see cref="decimal"/>, an integer, a <see cref="double"/> or a
    /// <see cref="PriceInput"/>. Unset quote fields are <c>0</c>.
    /// </summary>
    /// <param name="exchange">The exchange code.</param>
    /// <param name="token">The token.</param>
    /// <param name="fields">The fields.</param>
    /// <exception cref="ArgumentException">At once, for an unknown field or a non-numeric value (nothing changes).</exception>
    public void SetQuote(string exchange, string token, IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(fields);
        State.SetQuote(exchange, token, fields);
    }

    /// <summary>
    /// Sets the candles served by <c>HistoricalData</c> and <c>DailyHistory</c>: each a dictionary of friendly names
    /// (<c>open</c>, <c>high</c>, <c>low</c>, <c>close</c>, <c>volume</c>, <c>oi</c>, <c>vwap</c>) or wire keys, and
    /// <c>time</c> (a <see cref="DateTimeOffset"/>, a UTC <see cref="DateTime"/>, a <see cref="DateOnly"/> for a daily
    /// candle, or text). Replies come newest first, filtered to the requested range.
    /// </summary>
    /// <param name="exchange">The exchange code.</param>
    /// <param name="token">The token.</param>
    /// <param name="candles">The candles.</param>
    /// <exception cref="ArgumentException">At once, for an unknown field, a non-numeric value or an unsupported time.</exception>
    public void SetCandles(string exchange, string token, IEnumerable<IReadOnlyDictionary<string, object?>> candles)
    {
        ArgumentNullException.ThrowIfNull(candles);
        State.SetCandles(exchange, token, candles);
    }

    /// <summary>Sets <c>Limits</c> fields (wire keys, for example <c>cash</c>); unset fields are <c>0.00</c>.</summary>
    /// <param name="fields">The fields.</param>
    public void SetFunds(IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        State.SetFunds(fields);
    }

    /// <summary>Sets the <c>Holdings</c> records (wire keys).</summary>
    /// <param name="rows">The records.</param>
    public void SetHoldings(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        State.SetHoldings(rows);
    }

    /// <summary>
    /// Sets the starting positions (wire keys; at least <c>exch</c>, <c>tsym</c> and <c>prd</c>, the product as a code
    /// or a name such as <c>MIS</c>); a row with only <c>netqty</c> and <c>netavgprc</c> is carried forward.
    /// </summary>
    /// <param name="rows">The positions.</param>
    /// <exception cref="ArgumentException">An unknown product or a bad number (nothing changes).</exception>
    public void SetPositions(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        State.SetPositions(rows);
    }

    /// <summary>Sets <c>UserDetails</c> fields (wire keys).</summary>
    /// <param name="fields">The fields.</param>
    public void SetUser(IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        State.SetUser(fields);
    }

    /// <summary>
    /// Answers <paramref name="endpoint"/> with this body from now on (for endpoints the broker does not model; it also
    /// replaces a modelled one).
    /// </summary>
    /// <param name="endpoint">The endpoint, such as <c>GetOrderMargin</c>.</param>
    /// <param name="body">A dictionary or a list of text, numbers, booleans, <see langword="null"/>, dictionaries and lists.</param>
    /// <exception cref="ArgumentException">The body is not a dictionary or a list, or holds another type or a non-finite number.</exception>
    public void SetReply(string endpoint, object body)
    {
        ArgumentNullException.ThrowIfNull(body);
        State.SetReply(endpoint, body);
    }

    // ------------------------------------------------------------------ orders, driven by the test

    /// <summary><c>PENDING</c> to <c>OPEN</c> (<c>TRIGGER_PENDING</c> for a stop order).</summary>
    /// <param name="orderId">The order id.</param>
    /// <exception cref="ArgumentException">An unknown order.</exception>
    /// <exception cref="InvalidOperationException">The order is not <c>PENDING</c>.</exception>
    public void Accept(string orderId)
    {
        State.Accept(orderId);
        State.Drain();
    }

    /// <summary>Rejects an open order with <paramref name="message"/> as the reason.</summary>
    /// <param name="orderId">The order id.</param>
    /// <param name="message">The reason.</param>
    /// <exception cref="ArgumentException">An unknown order.</exception>
    /// <exception cref="InvalidOperationException">The order is not open.</exception>
    public void Reject(string orderId, string message)
    {
        State.Reject(orderId, message);
        State.Drain();
    }

    /// <summary>
    /// Fills <paramref name="quantity"/> (all that is open when <see langword="null"/>) at <paramref name="price"/>;
    /// partial fills accumulate and the order is <c>COMPLETE</c> once filled. A fill adds a trade-book row and updates
    /// the position (no funds change).
    /// </summary>
    /// <param name="orderId">The order id.</param>
    /// <param name="price">The fill price.</param>
    /// <param name="quantity">1 to the open quantity; <see langword="null"/> for all of it.</param>
    /// <exception cref="ArgumentException">An unknown order, a bad quantity or a price that is not a number.</exception>
    /// <exception cref="InvalidOperationException">The order is not <c>OPEN</c> or <c>TRIGGER_PENDING</c>.</exception>
    public void Fill(string orderId, PriceInput price, int? quantity = null)
    {
        State.Fill(orderId, price, quantity);
        State.Drain();
    }

    /// <summary>Cancels an open order, as the exchange would.</summary>
    /// <param name="orderId">The order id.</param>
    /// <exception cref="ArgumentException">An unknown order.</exception>
    /// <exception cref="InvalidOperationException">The order is not open.</exception>
    public void Cancel(string orderId)
    {
        State.Cancel(orderId);
        State.Drain();
    }

    /// <summary><c>TRIGGER_PENDING</c> to <c>OPEN</c>.</summary>
    /// <param name="orderId">The order id.</param>
    /// <exception cref="ArgumentException">An unknown order.</exception>
    /// <exception cref="InvalidOperationException">The order is not <c>TRIGGER_PENDING</c>.</exception>
    public void Trigger(string orderId)
    {
        State.Trigger(orderId);
        State.Drain();
    }

    /// <summary>
    /// Fires a pending GTT: its order is placed as <see cref="DefaultPlace"/> says (with <c>add_ord_id</c> = the alert
    /// id) and the GTT moves to <c>TriggeredGtts()</c>. A GTT never fires by itself.
    /// </summary>
    /// <param name="alertId">The alert id.</param>
    /// <returns>The new order id.</returns>
    /// <exception cref="ArgumentException">No GTT with that id is pending.</exception>
    /// <exception cref="InvalidOperationException">
    /// An OCO alert: OCO alerts are never triggered by the offline broker (no fired OCO has been observed).
    /// </exception>
    public string TriggerGtt(string alertId)
    {
        string orderId = State.TriggerGtt(alertId);
        State.Drain();
        return orderId;
    }

    /// <summary>
    /// Arms <paramref name="drill"/> for the next call of <paramref name="endpoint"/>; drills armed for one endpoint
    /// fire in the order they were armed.
    /// </summary>
    /// <param name="endpoint">The endpoint, such as <c>PlaceOrder</c>.</param>
    /// <param name="drill">The drill, from <see cref="Drills"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public void FailNext(string endpoint, Drill drill) => State.FailNext(endpoint, drill);

    // ------------------------------------------------------------------ the stream, driven by the test

    /// <summary>
    /// Updates the quote and pushes the change to the streams subscribed to the instrument: a touchline feed (<c>tf</c>) to
    /// those with a touchline subscription, a depth feed (<c>df</c>) to those with a depth one. Fields as in
    /// <see cref="SetQuote"/>; a later subscription acknowledgement (<c>tk</c>, <c>dk</c>) and <c>GetQuotes</c> carry them.
    /// </summary>
    /// <param name="exchange">The exchange code.</param>
    /// <param name="token">The token.</param>
    /// <param name="fields">The changed fields.</param>
    /// <exception cref="ArgumentException">At once, for an unknown field or a non-numeric value (nothing changes).</exception>
    public void Tick(string exchange, string token, IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(fields);
        State.Tick(exchange, token, fields);
        State.Drain();
    }

    /// <summary>Cuts every stream connection at once (no closing handshake); the real streams reconnect and resubscribe.</summary>
    public void DropStream() => _streamServer.DropAll();

    /// <summary>Answers the next stream connect with <c>s="Not_Ok"</c>: that stream gets <see cref="AuthenticationException"/>.</summary>
    public void RefuseStreamLogin() => _streamServer.Routes.RefuseNextLogin();

    /// <summary>Stops answering heartbeats, so the streams' silence detection fires (after twice their heartbeat interval).</summary>
    public void SilenceStream() => _streamServer.Routes.Silenced = true;

    /// <summary>Answers heartbeats again.</summary>
    public void ResumeStream() => _streamServer.Routes.Silenced = false;

    /// <summary>
    /// What a broker leaves behind, and its cleanup (contract §16 "Lifecycle"): the servers are stopped and the private
    /// script-master folder deleted, by the broker's <see cref="OfflineBroker.Dispose"/> or, for a broker never disposed,
    /// by this object's finalizer once neither the broker nor any client or stream it built is reachable. It refers to the
    /// servers and the folder only, never to the broker, or the broker could never be collected. Runs once.
    /// </summary>
    private sealed class BrokerCleanup : IDisposable
    {
        private readonly HttpServer _server;
        private readonly WsServer _streamServer;
        private readonly string _folder;
        private int _done;

        public BrokerCleanup(HttpServer server, WsServer streamServer, string folder)
        {
            _server = server;
            _streamServer = streamServer;
            _folder = folder;
        }

        ~BrokerCleanup() => Clean();

        public void Dispose()
        {
            Clean();
            GC.SuppressFinalize(this);
        }

        private void Clean()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1)
            {
                return;
            }

            Quietly(_streamServer.Dispose);
            Quietly(_server.Dispose);
            Quietly(() => Directory.Delete(_folder, recursive: true));
        }

        /// <summary>Runs one step; a failure never stops the others or escapes (it may run on the finalizer thread).</summary>
        private static void Quietly(Action step)
        {
            try
            {
                step();
            }
#pragma warning disable CA1031 // never throw from a finalizer: a folder that cannot be removed stays (synthetic data only)
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}

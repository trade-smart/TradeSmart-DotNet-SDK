using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The stream engine behind the public stream, one per stream object (contract §9.1–9.6), on
/// <see cref="System.Net.WebSockets.ClientWebSocket"/>: connect and the connect acknowledgement, the auth timeout,
/// heartbeat and liveness, reconnect with back-off and resubscription, snapshots, the 1000-subscription limit and the
/// state machine.
/// </summary>
/// <remarks>
/// <para>
/// Everything the stream reports goes to one sink as <see cref="StreamEvent"/>s in one total order: messages in arrival
/// order, each state change once, and <see cref="StreamEvent.Ended"/> last. The sink is called while the engine's lock
/// is held, from the reader thread (<c>tradesmart-stream</c>) for messages and from whichever thread changes the state;
/// it must only enqueue and return (§9.7: the reader is never blocked by user code), and must not wait for another
/// thread that calls into the engine. A sink that throws is logged at ERROR and ignored.
/// </para>
/// <para>
/// Threads: each socket's reader is a background thread named <c>tradesmart-stream</c>; sends, timers (heartbeat,
/// liveness, timeouts, back-off, all on the <see cref="TimeProvider"/> of the seams) and reconnects run on the thread
/// pool. No lock is held across network I/O: sends are queued and made by each socket's writer.
/// </para>
/// <para>
/// Single-use: <see cref="ConnectAsync"/> once; after <c>CLOSED</c> every subscription change throws. Never logs a frame
/// or the token (§13).
/// </para>
/// </remarks>
internal sealed partial class StreamEngine : IAsyncDisposable, Connection.IEvents
{
    private readonly string _clientId;
    private readonly Secret _token;
    private readonly AccessToken? _accessToken;
    private readonly ClientConfig _config;
    private readonly Action<StreamEvent> _sink;
    private readonly SdkLog _log;
    private readonly TimeProvider _time;
    private readonly string _userAgent;
    private readonly TimeSpan _authTimeout;
    private readonly Lock _gate = new();
    private readonly StateMachine _machine;
    private readonly Subscriptions _registry = new();
    private readonly SnapshotStore _snapshots = new();
    private readonly ReconnectPolicy _reconnect;
    private readonly Heartbeat _heartbeat;
    private readonly CancellationTokenSource _closingSource = new();

    /// <summary>
    /// <see cref="_closingSource"/>'s token, read once: it stays usable after the source is disposed at the end (a
    /// late wait then finds the stream closing through <see cref="_closing"/>).
    /// </summary>
    private readonly CancellationToken _closingToken;

    /// <summary>Guards cancelling and disposing <see cref="_closingSource"/> (taken outside <see cref="_gate"/> only).</summary>
    private readonly Lock _closingGate = new();
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The sockets not yet released (the current one, and any still closing); dropped at the end.</summary>
    private readonly ConcurrentDictionary<Connection, byte> _links = new();

    private long _heartbeatAcks;
    private int _reconnects;

    // Guarded by _gate.
    private Connection? _current;
    private ITimer? _reconnectTimer;
    private bool _connectCalled;
    private bool _ended;
    private long _connectedAt;

    // Guarded by _closingGate.
    private bool _closingDisposed;

    // Written under _gate, read anywhere.
    private volatile bool _closing;
    private volatile TradeSmartException? _terminalError;

    /// <summary>An engine in <c>DISCONNECTED</c>; nothing is opened and no thread is started until <see cref="ConnectAsync"/>.</summary>
    /// <param name="credentials">Who connects.</param>
    /// <param name="config">The configuration (validated here).</param>
    /// <param name="sink">Where the events go (see the remarks).</param>
    /// <param name="seams">The loggers, clock and jitter; <see langword="null"/> for the real ones.</param>
    /// <exception cref="ConfigurationException">The configuration is invalid.</exception>
    public StreamEngine(
        StreamCredentials credentials, ClientConfig config, Action<StreamEvent> sink, StreamSeams? seams = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sink);
        _config = config.Validate();
        _closingToken = _closingSource.Token;
        seams ??= StreamSeams.For(_config);
        _clientId = credentials.ClientId;
        _token = credentials.Token;
        _accessToken = credentials.AccessToken;
        _sink = sink;
        _log = seams.Log;
        _time = seams.Time;
        _userAgent = HandlerTransport.UserAgent(_config.UserAgent);
        _authTimeout = Durations.Of(_config.WsAuthTimeout);
        _machine = new StateMachine(ReportState);
        _reconnect = new ReconnectPolicy(
            _config.ReconnectMaxAttempts, _config.ReconnectBackoffBase, _config.ReconnectBackoffCap, seams.Random);
        _heartbeat = new Heartbeat(_time, Durations.Of(_config.HeartbeatInterval), HeartbeatTick);
    }

    /// <summary>The current state (§9.6).</summary>
    public StreamState State => _machine.State;

    /// <summary>Successful reconnects; incremented before the <c>CONNECTED</c> that follows is reported.</summary>
    public int ReconnectCount => Volatile.Read(ref _reconnects);

    /// <summary>The <c>hk</c> replies received over all connections of the stream.</summary>
    public long HeartbeatAcks => Interlocked.Read(ref _heartbeatAcks);

    /// <summary>The terminal error once the stream ended with one, else <see langword="null"/>.</summary>
    public TradeSmartException? TerminalError => _terminalError;

    /// <summary>Completes once the stream has ended (<c>CLOSED</c> and <see cref="StreamEvent.Ended"/> reported).</summary>
    public Task Completion => _done.Task;

    /// <summary>
    /// The latest merged fields of one instrument (§9.3): an <c>EXCH|TOKEN</c> key as the server reports it, or else
    /// normalised like a subscription (<c>"nse|22"</c> finds <c>NSE|22</c>).
    /// </summary>
    /// <returns>A read-only map of wire key to exact wire text that never changes, or <see langword="null"/> when never seen.</returns>
    /// <exception cref="RequestValidationException">The key is invalid (or <see langword="null"/>).</exception>
    public IReadOnlyDictionary<string, string>? Snapshot(string key)
    {
        if (key is not null && _snapshots.Get(key) is { } exact)
        {
            return exact;
        }

        return _snapshots.Get(ScripKeys.One(key).ToString());
    }

    /// <summary>As <see cref="Snapshot(string)"/> for a <see cref="ScripKey"/> (the <see langword="default"/> one is refused).</summary>
    public IReadOnlyDictionary<string, string>? Snapshot(ScripKey key) =>
        _snapshots.Get(ScripKeys.One(key).ToString());

    /// <summary>Only the client id and the state (contract §13).</summary>
    public override string ToString() => "StreamEngine(client_id=" + _clientId + ", state=" + State.Value() + ")";

    // --- lifecycle

    /// <summary>
    /// Opens the socket, authenticates and replays the subscriptions (§9.1); then the heartbeat runs. The initial connect
    /// is never retried: on failure the stream is <c>CLOSED</c> and this throws <see cref="AuthenticationException"/>
    /// (an expired token, or an <c>ak</c> rejection with endpoint <c>WebSocket</c>), <see cref="RequestTimeoutException"/>
    /// (no <c>ak</c> within <c>ws_auth_timeout</c>), <see cref="NetworkException"/>, or
    /// <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is cancelled. When
    /// <see cref="CloseAsync()"/> interrupts it, it completes normally. A second call throws
    /// <see cref="TradeSmartException"/>.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_connectCalled || _machine.State != StreamState.DISCONNECTED)
            {
                throw new TradeSmartException("connect() can only be called once per stream");
            }

            _connectCalled = true;
        }

        Connection? link = null;
        try
        {
            CheckExpiry();
            link = await OpenAndAuthenticateAsync(initial: true, cancellationToken).ConfigureAwait(false);
            Activate(link, reconnected: false);
        }
        catch (StreamClosedSignal)
        {
            // close() interrupted the connect: quietly (it ends the stream).
        }
        catch (Exception e) when (e is TradeSmartException or OperationCanceledException)
        {
            FailInitial(link);
            throw;
        }
        catch (Exception e) // an unexpected failure never leaves the stream half-connected
        {
            FailInitial(link);
            throw new NetworkException("Stream failed: " + e.GetType().Name);
        }
    }

    /// <summary><see cref="CloseAsync(TimeSpan)"/> with <c>CLOSE_TIMEOUT</c> (2 s).</summary>
    public Task CloseAsync() => CloseAsync(Protocol.CloseTimeout);

    /// <summary>
    /// Stops the stream: ends every wait and timer, closes the socket with a closing handshake (a peer that does not
    /// answer within <paramref name="handshakeTimeout"/> is disconnected), then reports <c>CLOSED</c> and
    /// <see cref="StreamEvent.Ended"/> with no error. Idempotent: later calls (and a call while a terminal error is
    /// ending the stream) wait for the same end.
    /// </summary>
    public async Task CloseAsync(TimeSpan handshakeTimeout)
    {
        Connection? link = null;
        bool first = false;
        lock (_gate)
        {
            if (!_closing)
            {
                first = true;
                _closing = true;
                link = _current;
                _current = null;
                StopTimersLocked();
            }
        }

        if (first)
        {
            CancelClosing();
            await EndAsync(link, handshakeTimeout, null).ConfigureAwait(false);
        }

        await _done.Task.ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    // --- subscriptions (§9.4)

    /// <summary>
    /// Subscribes: the registry is updated and, when <c>CONNECTED</c>, the request is queued, in one step under the
    /// send lock the (re)connect replay also holds, so it is sent exactly once. While not <c>CONNECTED</c> only the
    /// registry changes; the replay sends it. An empty key list does nothing (touchline, depth); duplicates are sent
    /// once.
    /// </summary>
    /// <param name="kind">What to subscribe to.</param>
    /// <param name="keys">The instruments for touchline and depth (ignored otherwise).</param>
    /// <exception cref="SubscriptionLimitException">
    /// The distinct touchline keys plus the distinct depth keys would exceed 1000; nothing is sent or registered.
    /// </exception>
    /// <exception cref="RequestValidationException">A key is the <see langword="default"/> <see cref="ScripKey"/>.</exception>
    /// <exception cref="TradeSmartException">The stream is closed (or closing).</exception>
    public void Subscribe(SubscriptionKind kind, IReadOnlyList<ScripKey> keys) => Change(kind, keys, add: true);

    /// <summary>Unsubscribes, as <see cref="Subscribe"/> does (the registry, then the request when <c>CONNECTED</c>).</summary>
    /// <exception cref="TradeSmartException">The stream is closed (or closing).</exception>
    public void Unsubscribe(SubscriptionKind kind, IReadOnlyList<ScripKey> keys) => Change(kind, keys, add: false);

    /// <summary>
    /// <see cref="Subscribe"/> as a task (it never waits: the request is queued); its errors surface when awaited.
    /// </summary>
    public Task SubscribeAsync(
        SubscriptionKind kind, IReadOnlyList<ScripKey> keys, CancellationToken cancellationToken = default) =>
        AsTask(() => Change(kind, keys, add: true), cancellationToken);

    /// <summary><see cref="Unsubscribe"/> as a task; its errors surface when awaited.</summary>
    public Task UnsubscribeAsync(
        SubscriptionKind kind, IReadOnlyList<ScripKey> keys, CancellationToken cancellationToken = default) =>
        AsTask(() => Change(kind, keys, add: false), cancellationToken);

    private static Task AsTask(Action action, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        try
        {
            action();
            return Task.CompletedTask;
        }
        catch (Exception e) // surfaces when awaited
        {
            return Task.FromException(e);
        }
    }

    private void Change(SubscriptionKind kind, IReadOnlyList<ScripKey> keys, bool add)
    {
        ArgumentNullException.ThrowIfNull(keys);
        List<string> wire = Distinct(keys);
        lock (_gate)
        {
            if (_ended || _closing || _machine.State == StreamState.CLOSED)
            {
                throw new TradeSmartException("stream is closed; create a new stream");
            }

            string? frame = Apply(kind, wire, add);
            if (frame is not null && _current is { } link && _machine.State == StreamState.CONNECTED)
            {
                link.Send(frame);
            }
        }
    }

    /// <summary>Updates the registry (under the lock); the request to send, or <see langword="null"/> for none.</summary>
    private string? Apply(SubscriptionKind kind, List<string> keys, bool add)
    {
        switch (kind)
        {
            case SubscriptionKind.Touchline:
                if (keys.Count == 0)
                {
                    return null;
                }

                if (add)
                {
                    // §9.4: the client's subscribe sends t for every key given, held or not.
                    _registry.EnsureCapacity(keys, []);
                    _registry.AddClientTouchline(keys);
                    return Protocol.Touchline(keys);
                }

                // ... and its unsubscribe sends u only for the keys no live option chain holds.
                IReadOnlyList<string> unsubscribe = _registry.RemoveClientTouchline(keys);
                return unsubscribe.Count == 0 ? null : Protocol.UnsubscribeTouchline(unsubscribe);
            case SubscriptionKind.Depth:
                if (keys.Count == 0)
                {
                    return null;
                }

                if (add)
                {
                    _registry.EnsureCapacity([], keys);
                }

                _registry.Depth(keys, add);
                return add ? Protocol.Depth(keys) : Protocol.UnsubscribeDepth(keys);
            case SubscriptionKind.Orders:
                _registry.Orders(add);
                return add ? Protocol.Orders(_clientId) : Protocol.UnsubscribeOrders();
            case SubscriptionKind.Positions:
                _registry.Positions(add);
                return add ? Protocol.Positions(_clientId) : Protocol.UnsubscribePositions();
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private static List<string> Distinct(IReadOnlyList<ScripKey> keys)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var wire = new List<string>(keys.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            string key = ScripKeys.One(keys[i], i).ToString();
            if (seen.Add(key))
            {
                wire.Add(key);
            }
        }

        return wire;
    }

    // --- connection (§9.1)

    /// <summary>
    /// Opens a socket and authenticates (§9.1 steps 2-5): <see cref="NetworkException"/> when it does not open within
    /// <c>ws_auth_timeout</c>, then the connect frame and up to <c>ws_auth_timeout</c> for the <c>ak</c>
    /// (<see cref="RequestTimeoutException"/>; a socket closed meanwhile is <see cref="NetworkException"/>). Frames
    /// arriving before the <c>ak</c> are delivered normally. On failure the socket is closed (gracefully after an
    /// <c>ak</c> rejection or timeout) before the exception leaves.
    /// </summary>
    /// <exception cref="StreamClosedSignal">The stream started closing.</exception>
    private async Task<Connection> OpenAndAuthenticateAsync(bool initial, CancellationToken cancellationToken)
    {
        var link = new Connection(this, _log, _time, _userAgent);
        bool closed;
        lock (_gate)
        {
            closed = _closing;
            if (!closed)
            {
                _current = link;
                _links.TryAdd(link, 0);
                if (initial)
                {
                    _machine.Transition(StreamState.CONNECTING);
                }
            }
        }

        if (closed)
        {
            link.Abort(); // never opened: its socket is released here
            throw new StreamClosedSignal();
        }

        try
        {
            await OpenAsync(link, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (_closing)
                {
                    throw new StreamClosedSignal();
                }

                if (initial)
                {
                    _machine.Transition(StreamState.AUTHENTICATING);
                }
            }

            await AuthenticateAsync(link, cancellationToken).ConfigureAwait(false);
            return link;
        }
        catch (Exception e)
        {
            await DiscardAsync(link, e).ConfigureAwait(false);
            throw;
        }
    }

    private async Task OpenAsync(Connection link, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(_config.WsUrl, UriKind.Absolute, out Uri? uri))
        {
            throw new NetworkException("WebSocket connection failed: UriFormatException");
        }

        using var timeout = new CancellationTokenSource(_authTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            _closingToken, cancellationToken, timeout.Token);
        try
        {
            await link.OpenAsync(uri, linked.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (_closing)
            {
                throw new StreamClosedSignal();
            }

            cancellationToken.ThrowIfCancellationRequested();
            string kind = timeout.IsCancellationRequested ? nameof(TimeoutException) : e.GetType().Name;
            throw new NetworkException("WebSocket connection failed: " + kind);
        }
    }

    private async Task AuthenticateAsync(Connection link, CancellationToken cancellationToken)
    {
        // The timer starts before the connect frame is queued: once the server has the frame, the wait is running.
        using var timeout = new CancellationTokenSource(_authTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            _closingToken, cancellationToken, timeout.Token);
        link.Send(Protocol.Connect(_clientId, _token.Reveal()));
        ConnectAck ack;
        try
        {
            ack = await link.AckOrLost.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (_closing)
            {
                throw new StreamClosedSignal();
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new RequestTimeoutException(
                "No connect acknowledgement within " + Seconds(_config.WsAuthTimeout) + "s");
        }

        if (!Protocol.AckAccepted(ack.Status))
        {
            throw new AuthenticationException(
                "WebSocket authentication rejected (s=" + ack.Status + ")" + Environments.AuthNote(_config, stream: true),
                "WebSocket",
                null,
                null,
                null,
                ack.Raw);
        }
    }

    /// <summary>
    /// Forgets a failed socket and closes it: gracefully after an <c>ak</c> rejection or timeout (it is open), at once
    /// otherwise; nothing for one the closing stream already took.
    /// </summary>
    private async Task DiscardAsync(Connection link, Exception cause)
    {
        lock (_gate)
        {
            if (_current == link)
            {
                _current = null;
            }
        }

        if (cause is StreamClosedSignal)
        {
            return;
        }

        if (cause is AuthenticationException or RequestTimeoutException)
        {
            await CloseLinkAsync(link, Protocol.CloseTimeout).ConfigureAwait(false);
        }
        else
        {
            Drop(link);
        }
    }

    /// <summary>
    /// Replays the registry and goes <c>CONNECTED</c>, in one step under the send lock (§9.1 step 6, §9.4); then the
    /// heartbeat and the liveness watch run.
    /// </summary>
    /// <exception cref="StreamClosedSignal">The stream is closing.</exception>
    /// <exception cref="NetworkException">The socket was lost before the replay (a failed attempt).</exception>
    private void Activate(Connection link, bool reconnected)
    {
        lock (_gate)
        {
            if (_closing)
            {
                throw new StreamClosedSignal();
            }

            if (link != _current || link.IsLost)
            {
                if (_current == link)
                {
                    _current = null;
                }

                throw new NetworkException("WebSocket closed while restoring subscriptions");
            }

            foreach (string frame in _registry.Replay(_clientId))
            {
                link.Send(frame);
            }

            long now = _time.GetTimestamp();
            _connectedAt = now;
            link.MarkFrame(now);
            if (reconnected)
            {
                Interlocked.Increment(ref _reconnects);
            }

            _machine.Transition(StreamState.CONNECTED);
            _heartbeat.Start(link, OnSilent);
        }
    }

    /// <summary>A failed initial connect: <c>CLOSED</c> (the caller then throws the error).</summary>
    private void FailInitial(Connection? attempt)
    {
        Connection? link;
        lock (_gate)
        {
            _closing = true;
            link = _current;
            _current = null;
            StopTimersLocked();
        }

        CancelClosing();
        if (link is not null)
        {
            Drop(link);
        }

        if (attempt is not null)
        {
            Drop(attempt);
        }

        Finish(null);
    }

    // --- reader (each socket's reader thread)

    /// <inheritdoc/>
    public void OnFrame(Connection connection, string text)
    {
        Inbound inbound = Protocol.Parse(text, _log);
        ConnectAck? ack = null;
        lock (_gate)
        {
            if (connection != _current || _ended)
            {
                return;
            }

            switch (inbound.Message)
            {
                case HeartbeatAck:
                    Interlocked.Increment(ref _heartbeatAcks);
                    return;
                case ConnectAck connectAck:
                    ack = connectAck; // consumed, never delivered
                    break;
                default:
                    bool delivered = true;
                    if (inbound.Wire is { } wire
                        && inbound.Message is TouchlineAck or TouchlineFeed or DepthAck or DepthFeed)
                    {
                        _snapshots.Update(wire); // before the message is delivered, whoever holds the key
                        delivered = FeedChains(inbound.Message, wire); // StreamEngine.Chains.cs
                    }

                    if (delivered)
                    {
                        Emit(new StreamEvent.Received(inbound.Message, inbound.Wire));
                    }

                    break;
            }
        }

        if (ack is not null)
        {
            connection.Acknowledge(ack);
        }
    }

    /// <inheritdoc/>
    public void OnLost(Connection connection) => HandleLoss(connection, silent: false);

    private void OnSilent(Connection connection) => HandleLoss(connection, silent: true);

    // --- liveness and reconnect (§9.5)

    /// <summary>The log line of a normal close (1000) by the server: what it does to an older stream of a login.</summary>
    private const string ClosedByServer =
        "WebSocket connection closed by the server (code 1000); reconnecting. "
        + "If this repeats, another stream is probably using this login: "
        + "TradeSmart keeps only the newest stream connection of a login";

    /// <summary>The current socket was lost (closed, failed, or silent for 2 × heartbeat): reconnect.</summary>
    private void HandleLoss(Connection link, bool silent)
    {
        lock (_gate)
        {
            if (_closing || link != _current || _machine.State != StreamState.CONNECTED)
            {
                return;
            }

            _log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                silent
                    ? "No WebSocket message for "
                      + (2 * _config.HeartbeatInterval).ToString("0.0", CultureInfo.InvariantCulture) + "s; reconnecting"
                    : link.ClosedNormally ? ClosedByServer : "WebSocket connection lost; reconnecting");

            // Only a connection that held for 2 × heartbeat (a healthy one, however it ended) refills the budget.
            if (_time.GetElapsedTime(_connectedAt) >= _heartbeat.Silence)
            {
                _reconnect.Reset();
            }

            _current = null;
            _heartbeat.Stop();
            _machine.Transition(StreamState.RECONNECTING);
        }

        if (link.ClosedByPeer)
        {
            _ = CloseLinkAsync(link, Protocol.CloseTimeout); // answers the server's close frame
        }
        else
        {
            Drop(link);
        }

        ScheduleReconnect();
    }

    /// <summary>Sleeps the back-off before the next attempt, or ends the stream when the budget is spent.</summary>
    private void ScheduleReconnect()
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            if (_reconnect.HasAttemptsLeft)
            {
                _reconnectTimer?.Dispose();
                _reconnectTimer = _time.CreateTimer(
                    static state => ThreadPool.UnsafeQueueUserWorkItem(
                        static engine => _ = ((StreamEngine)engine!).AttemptReconnectAsync(), state),
                    this,
                    _reconnect.NextDelay(),
                    Timeout.InfiniteTimeSpan);
                return;
            }
        }

        Terminate(new NetworkException("reconnect attempts exhausted"));
    }

    /// <summary>One attempt, after its delay: the token check, then open, authenticate and replay.</summary>
    private async Task AttemptReconnectAsync()
    {
        if (_closing)
        {
            return;
        }

        try
        {
            CheckExpiry();
        }
        catch (AuthenticationException e)
        {
            Terminate(e); // terminal, without opening a socket
            return;
        }

        int attempt;
        lock (_gate)
        {
            _reconnectTimer?.Dispose();
            _reconnectTimer = null;
            if (_closing)
            {
                return;
            }

            attempt = _reconnect.RecordAttempt();
        }

        Connection? link = null;
        try
        {
            link = await OpenAndAuthenticateAsync(initial: false, CancellationToken.None).ConfigureAwait(false);
            Activate(link, reconnected: true);
        }
        catch (StreamClosedSignal)
        {
            // The stream is closing: no more attempts.
        }
        catch (TransportException e)
        {
            // Transport errors and ack timeouts are failed attempts; an ack rejection is terminal.
            if (link is not null)
            {
                Drop(link);
            }

            _log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "Reconnect attempt " + attempt.ToString(CultureInfo.InvariantCulture) + " failed: " + e.Message);
            ScheduleReconnect();
        }
        catch (Exception e)
        {
            if (link is not null)
            {
                Drop(link);
            }

            Terminate(e as TradeSmartException ?? new NetworkException("Stream failed: " + e.GetType().Name));
        }
    }

    /// <summary>Queues <c>{"t":"h"}</c> while <c>CONNECTED</c>; a failure ends the stream with <see cref="NetworkException"/>.</summary>
    private void HeartbeatTick()
    {
        try
        {
            lock (_gate)
            {
                if (!_closing && _current is { } link && _machine.State == StreamState.CONNECTED)
                {
                    link.Send(Protocol.Heartbeat());
                }
            }
        }
        catch (Exception e) // §9.5: a heartbeat failure terminates the stream
        {
            _log.Write(LogCategory.Stream, LogLevel.Error, "stream heartbeat failed: " + e.GetType().Name);
            Terminate(new NetworkException("Stream heartbeat failed: " + e.GetType().Name));
        }
    }

    /// <summary>An expired <see cref="AccessToken"/> (under <c>CheckTokenExpiry</c>): §9.1, §9.5.</summary>
    /// <exception cref="AuthenticationException">The token has expired.</exception>
    private void CheckExpiry()
    {
        if (_accessToken is { } held && _config.CheckTokenExpiry && held.IsExpired(_time))
        {
            throw new AuthenticationException(
                "Access token expired at " + TokenFile.FormatTimestamp(held.ExpiresAt)
                    + " (tokens are valid until 06:00 IST); log in again, e.g. "
                    + Environments.LoginHint(Environments.Effective(_config)),
                "",
                null,
                null,
                null,
                null);
        }
    }

    // --- ending

    /// <summary>Ends a running stream with a terminal error (once): close the socket, then finish.</summary>
    private void Terminate(TradeSmartException error)
    {
        Connection? link;
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            link = _current;
            _current = null;
            StopTimersLocked();
        }

        _log.Write(LogCategory.Stream, LogLevel.Error, "Stream stopped: " + error.Message);
        CancelClosing();
        _ = EndAsync(link, Protocol.CloseTimeout, error);
    }

    private async Task EndAsync(Connection? link, TimeSpan handshakeTimeout, TradeSmartException? error)
    {
        if (link is not null)
        {
            await CloseLinkAsync(link, handshakeTimeout).ConfigureAwait(false);
        }

        Finish(error);
    }

    /// <summary><c>CLOSED</c> (terminal): report it, then <see cref="StreamEvent.Ended"/>, once; drop every socket left.</summary>
    private void Finish(TradeSmartException? error)
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            _closing = true;
            _terminalError = error;
            StopTimersLocked();
            _machine.Transition(StreamState.CLOSED);
            Emit(new StreamEvent.Ended(error));
        }

        foreach (Connection link in _links.Keys)
        {
            Drop(link); // a socket still closing (a failed attempt, a server close): drop it now
        }

        lock (_closingGate)
        {
            if (!_closingDisposed)
            {
                _closingSource.Cancel();
                _closingSource.Dispose();
                _closingDisposed = true;
            }
        }

        _done.TrySetResult();
    }

    /// <summary>Ends every pending wait (the stream is closing); nothing once the source is disposed at the end.</summary>
    private void CancelClosing()
    {
        lock (_closingGate)
        {
            if (!_closingDisposed)
            {
                _closingSource.Cancel();
            }
        }
    }

    private void StopTimersLocked()
    {
        _heartbeat.Stop();
        _reconnectTimer?.Dispose();
        _reconnectTimer = null;
    }

    private async Task CloseLinkAsync(Connection link, TimeSpan timeout)
    {
        await link.CloseGracefullyAsync(timeout).ConfigureAwait(false);
        _links.TryRemove(link, out _);
    }

    private void Drop(Connection link)
    {
        link.Abort();
        _links.TryRemove(link, out _);
    }

    // --- helpers

    private void ReportState(StreamState state)
    {
        _log.Write(LogCategory.Stream, LogLevel.Debug, "stream state -> " + state.Value());
        Emit(new StreamEvent.StateChanged(state));
    }

    /// <summary>Hands one event to the sink (the lock is held); a sink that throws is logged and ignored.</summary>
    private void Emit(StreamEvent streamEvent)
    {
        try
        {
            _sink(streamEvent);
        }
        catch (Exception e) // the reader and the state changes go on
        {
            _log.Write(LogCategory.Stream, LogLevel.Error, "stream sink raised: " + e.GetType().Name);
        }
    }

    /// <summary>Seconds as Python prints a float (<c>10.0</c>, <c>0.3</c>).</summary>
    private static string Seconds(double value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal)
            ? text
            : text + ".0";
    }

    /// <summary>The stream started closing while a wait was pending; never leaves the engine.</summary>
    private sealed class StreamClosedSignal : Exception
    {
        public StreamClosedSignal()
            : base("stream closed")
        {
        }
    }
}

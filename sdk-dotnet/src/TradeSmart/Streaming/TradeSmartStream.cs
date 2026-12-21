using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>
/// The TradeSmart WebSocket stream (contract §2.6, §9): market data (touchline, depth), order and position updates,
/// delivered as .NET events, to async handlers, or through <c>await foreach</c> over <see cref="ReadAllAsync"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Start"/> (or <see cref="StartAsync"/>) connects, authenticates and returns once <c>CONNECTED</c>. The stream
/// then reads, answers heartbeats and reconnects with back-off on its own background threads, and replays the
/// subscriptions after every reconnect. A stream is single-use: after <see cref="Stop"/> create a new one.
/// </para>
/// <para>
/// Delivery: the reader only parses and queues; every event handler runs on one background thread,
/// <c>tradesmart-callbacks</c>, one at a time and in arrival order: <see cref="Message"/>, then <see cref="MessageAsync"/>
/// (its task awaited), then the typed event (<see cref="Touchline"/> for <c>tk</c>/<c>tf</c>, <see cref="Depth"/> for
/// <c>dk</c>/<c>df</c>, <see cref="OrderUpdate"/> for <c>om</c>, <see cref="Position"/> for <c>pk</c>/<c>pm</c>); then
/// the message goes on to <see cref="ReadAllAsync"/>. <see cref="StateChanged"/> (and <see cref="StateChangedAsync"/>,
/// not awaited), <see cref="Connected"/>, <see cref="Reconnected"/>, <see cref="Disconnected"/> and <see cref="Error"/>
/// run on the same thread, in order with the messages. A slow or blocked handler never delays reading, heartbeats or
/// reconnects: the messages waiting for it are kept in a backlog that merges market-data updates per instrument once
/// <c>StreamBacklogLimit</c> wait.
/// </para>
/// <para>
/// Errors: a handler that throws is logged at ERROR and its exception passed to <see cref="Error"/> (an exception from an
/// <see cref="Error"/> or <see cref="StateChanged"/> handler is only logged); the stream goes on. <see cref="Error"/> also
/// gets the terminal error that ends the stream (after the messages received before it). A failed first connect is
/// thrown by <see cref="Start"/>, never passed to <see cref="Error"/>, and raises no <see cref="Disconnected"/>.
/// </para>
/// <para>
/// UI programs: events are raised on <c>tradesmart-callbacks</c>, never on the UI thread; marshal to it with
/// <c>Control.BeginInvoke</c> or <c>Dispatcher.InvokeAsync</c>. The blocking members wait only on SDK primitives, so they
/// never deadlock a UI thread, but they freeze the window while they wait: prefer the <c>Async</c> forms there.
/// </para>
/// <para>Thread-safe: every member may be called from any thread; the subscription methods and <see cref="Stop"/> also from inside a handler.</para>
/// </remarks>
[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The contract's public name (§2.6); it is a WebSocket stream, not a System.IO.Stream.")]
public sealed partial class TradeSmartStream : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(5);

    private readonly StreamEngine _engine;
    private readonly ClientConfig _config;
    private readonly SdkLog _log;
    private readonly string _clientId;
    private readonly StreamCredentials _credentials;
    private readonly Backlog<Control> _backlog;
    private readonly Dispatcher<Control> _dispatcher;
    private readonly MessageChannel _channel;
    private readonly Latch _engineEnded = new();

    /// <summary>Set once delivery is over: the dispatcher finished every entry, or was abandoned at close.</summary>
    private readonly Latch _deliveryDone = new();

    private readonly Lock _lifecycle = new();
    private readonly Lock _delivery = new();
    private readonly AsyncLocal<bool> _inHandler = new();

    /// <summary>The running <see cref="StateChangedAsync"/> tasks (each entry completes after its task, never faults).</summary>
    private readonly ConcurrentDictionary<Task, byte> _stateTasks = new();

    /// <summary>
    /// Cancelled once when <c>Stop</c> is requested: it ends a script-master download a chain factory is waiting for.
    /// Never disposed (it has no timer and no wait handle), so a factory racing <c>Dispose</c> can still read its token.
    /// </summary>
    private readonly CancellationTokenSource _stopping = new();

    // Guarded by _lifecycle.
    private bool _started;
    private Task? _afterClose;

    /// <summary><c>Stop</c> was requested: no message reaches a handler any more.</summary>
    private volatile bool _stopRequested;

    /// <summary><c>CONNECTED</c> was reached once (the first connect succeeded).</summary>
    private volatile bool _everConnected;

    private volatile TradeSmartException? _terminal;
    private volatile Func<StreamMessage, Task>? _messageAsync;
    private volatile Func<StreamState, Task>? _stateChangedAsync;

    // Touched only by the engine's sink (one event at a time, under the engine's lock).
    private bool _wasConnected;
    private bool _connectedBefore;

    // Guarded by _delivery.
    private StreamMessage? _inFlight;
    private IReadOnlyDictionary<string, object?>? _inFlightWire;
    private Latch? _awaiting;
    private bool _abandoned;
    private long _skipped;
    private long _skippedUpdates;
    private bool _skipLogged;

    /// <summary>A stream with a plain token (its expiry is never checked).</summary>
    /// <param name="clientId">The client id (<c>uid</c> and <c>actid</c> of the connect frame).</param>
    /// <param name="accessToken">The access token.</param>
    /// <param name="options">The configuration; <see langword="null"/> for the defaults.</param>
    /// <exception cref="ConfigurationException">The client id is empty, the token blank, or the configuration invalid.</exception>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The text-token and AccessToken constructors differ in their required parameter.")]
    public TradeSmartStream(string clientId, string accessToken, TradeSmartStreamOptions? options = null)
        : this(PlainCredentials(clientId, accessToken), options?.Config ?? ClientConfig.Default, null)
    {
    }

    /// <summary>
    /// A stream with an <see cref="Sdk.AccessToken"/>: when <c>CheckTokenExpiry</c> is on, an expired token is refused
    /// before connecting and before every reconnect (<see cref="AuthenticationException"/>).
    /// </summary>
    /// <param name="clientId">The client id.</param>
    /// <param name="accessToken">The access token.</param>
    /// <param name="options">The configuration; <see langword="null"/> for the defaults.</param>
    /// <exception cref="ConfigurationException">The client id is empty, or the configuration invalid.</exception>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The text-token and AccessToken constructors differ in their required parameter.")]
    public TradeSmartStream(string clientId, AccessToken accessToken, TradeSmartStreamOptions? options = null)
        : this(TypedCredentials(clientId, accessToken), options?.Config ?? ClientConfig.Default, null)
    {
    }

    /// <summary>A stream on test seams (loggers, clock, jitter); <see langword="null"/> for the real ones.</summary>
    internal TradeSmartStream(StreamCredentials credentials, ClientConfig config, StreamSeams? seams)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(config);
        _config = Environments.Resolve(config.Validate(), null);
        _credentials = credentials;
        _clientId = credentials.ClientId;
        _log = seams?.Log ?? new SdkLog(_config.LoggerFactory);
        Environments.Announce(_config, _log);
        _backlog = new Backlog<Control>(_config.StreamBacklogLimit, _log);
        _channel = new MessageChannel(_config.StreamBacklogLimit, _log);
        _dispatcher = new Dispatcher<Control>(_backlog, Claim, Handle, Finished, _log);
        _engine = new StreamEngine(credentials, _config, OnEngineEvent, seams);
    }

    /// <summary>Every message the stream delivers (<c>ak</c> and <c>hk</c> are consumed), before its typed event.</summary>
    public event EventHandler<StreamMessage>? Message;

    /// <summary>Touchline messages: <see cref="TouchlineAck"/> (<c>tk</c>) and <see cref="TouchlineFeed"/> (<c>tf</c>).</summary>
    public event EventHandler<StreamMessage>? Touchline;

    /// <summary>Depth messages: <see cref="DepthAck"/> (<c>dk</c>) and <see cref="DepthFeed"/> (<c>df</c>).</summary>
    public event EventHandler<StreamMessage>? Depth;

    /// <summary>Order updates (<c>om</c>).</summary>
    public event EventHandler<OrderUpdate>? OrderUpdate;

    /// <summary>Position messages: <see cref="PositionAck"/> (<c>pk</c>) and <see cref="PositionUpdate"/> (<c>pm</c>).</summary>
    public event EventHandler<StreamMessage>? Position;

    /// <summary>Every time <c>CONNECTED</c> is reached (the first connect and each reconnect).</summary>
    public event EventHandler? Connected;

    /// <summary>
    /// Once each time <c>CONNECTED</c> is left (paired with an earlier <see cref="Connected"/>); never after a failed
    /// first connect.
    /// </summary>
    public event EventHandler? Disconnected;

    /// <summary>Right after <see cref="Connected"/> when <c>CONNECTED</c> is reached again after a reconnect.</summary>
    public event EventHandler? Reconnected;

    /// <summary>
    /// The terminal error that ended the stream (after the messages received before it), and the exceptions thrown by
    /// the other handlers. An exception thrown by an <see cref="Error"/> handler is only logged.
    /// </summary>
    public event EventHandler<Exception>? Error;

    /// <summary>Each state transition (contract §9.6), once; an exception thrown by a handler is only logged.</summary>
    public event EventHandler<StreamState>? StateChanged;

    /// <summary>
    /// An async message handler, called after <see cref="Message"/> with each message; its task is awaited before the
    /// next handler runs (on the <c>tradesmart-callbacks</c> thread, which it never blocks the reader of). A task that
    /// fails is logged and passed to <see cref="Error"/>. At close, a task still running is given <c>CLOSE_TIMEOUT</c>
    /// (2 s) by <see cref="StopAsync"/> and <see cref="DisposeAsync"/>, then abandoned with one WARNING.
    /// </summary>
    public Func<StreamMessage, Task>? MessageAsync
    {
        get => _messageAsync;
        set => _messageAsync = value;
    }

    /// <summary>
    /// An async state handler, called after <see cref="StateChanged"/> with each transition; its task is not awaited
    /// (each runs on its own) and a failure is logged. At close, the tasks still running are given <c>CLOSE_TIMEOUT</c>
    /// (2 s) by <see cref="StopAsync"/> and <see cref="DisposeAsync"/>, then abandoned with one WARNING.
    /// </summary>
    public Func<StreamState, Task>? StateChangedAsync
    {
        get => _stateChangedAsync;
        set => _stateChangedAsync = value;
    }

    /// <summary>The current state (contract §9.6).</summary>
    public StreamState State => _engine.State;

    /// <summary>
    /// The environment this stream talks to (contract §6.8): <see cref="TradeSmartEnvironment.Production"/> unless its
    /// configuration (or, for <see cref="FromEnv(TradeSmartStreamOptions?)"/>, <c>TRADESMART_ENVIRONMENT</c>) chose the
    /// sandbox; a stream from <see cref="FromClient"/> has its client's.
    /// </summary>
    public TradeSmartEnvironment Environment => Environments.Effective(_config);

    /// <summary>The resolved configuration the stream uses (tests).</summary>
    internal ClientConfig Config => _config;

    /// <summary>The client id and token the stream sends in its connect frame (tests).</summary>
    internal StreamCredentials Credentials => _credentials;

    /// <summary>Successful reconnects so far (0 until the first one).</summary>
    public int ReconnectCount => _engine.ReconnectCount;

    /// <summary>The heartbeat acknowledgements (<c>hk</c>) received over all connections of the stream.</summary>
    public long HeartbeatAcks => _engine.HeartbeatAcks;

    /// <summary>Whether a <see cref="ReadAllAsync"/> loop is attached (tests).</summary>
    internal bool IsReading => _channel.Active;

    private bool InHandler => _inHandler.Value || _dispatcher.IsCurrentThread;

    /// <summary>
    /// The default <see cref="Start"/> timeout: <c>2 × WsAuthTimeout + 5</c> seconds (socket open plus connect
    /// acknowledgement).
    /// </summary>
    private TimeSpan DefaultStartTimeout => TimeSpan.FromSeconds((2 * _config.WsAuthTimeout) + 5);

    private bool HasHandlers =>
        Message is not null || Touchline is not null || Depth is not null || OrderUpdate is not null
        || Position is not null || _messageAsync is not null;

    // --- factories (§2.6)

    /// <summary>
    /// A stream from the <c>TRADESMART_*</c> environment variables or the saved login, like
    /// <see cref="TradeSmart.FromEnv(ClientConfig?)"/> (contract §6.4); a stream ignores <c>TRADESMART_APP_KEY</c>.
    /// </summary>
    /// <param name="options">The configuration; <see langword="null"/> for the defaults.</param>
    /// <returns>The stream (not connected).</returns>
    /// <exception cref="ConfigurationException">No client id or no usable token (the message names the login command).</exception>
    /// <exception cref="AuthenticationException">The saved login has expired.</exception>
    public static TradeSmartStream FromEnv(TradeSmartStreamOptions? options = null) =>
        FromEnv(options, new ProcessEnvironment(), TimeProvider.System);

    /// <summary><see cref="FromEnv(TradeSmartStreamOptions?)"/> on a test environment and clock.</summary>
    internal static TradeSmartStream FromEnv(TradeSmartStreamOptions? options, IEnvironment environment, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(time);
        ClientConfig given = (options?.Config ?? ClientConfig.Default).Validate();
        ClientConfig config = Environments.Resolve(given, environment);
        ResolvedCredentials found = EnvResolver.Resolve(
            environment,
            time,
            EnvResolver.Kind.Stream,
            config.CheckTokenExpiry,
            Environments.Effective(config),
            Environments.SourceOf(given, environment));
        StreamCredentials credentials = found switch
        {
            { SavedToken: { } saved } => StreamCredentials.Of(found.ClientId, saved),
            { EnvToken: { } text } => StreamCredentials.Of(found.ClientId, text.Reveal()),
            _ => throw new ConfigurationException(
                "No access token for the stream; " + Environments.LoginHint(Environments.Effective(config))),
        };
        return new TradeSmartStream(credentials, config, null);
    }

    /// <summary>
    /// A stream for <paramref name="client"/>: its client id and held token (an <see cref="Sdk.AccessToken"/> keeps its
    /// expiry check), and its configuration unless <paramref name="options"/> passes one.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="options">The configuration; <see langword="null"/> for the client's.</param>
    /// <returns>The stream (not connected).</returns>
    /// <exception cref="AuthenticationException">The client has no token, or its <see cref="Sdk.AccessToken"/> has expired (under <c>CheckTokenExpiry</c>); nothing is connected.</exception>
    /// <exception cref="ConfigurationException">The passed configuration names the other environment than the client's.</exception>
    public static TradeSmartStream FromClient(TradeSmart client, TradeSmartStreamOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        Credentials held = client.HeldCredentials;
        string token = held.Bearer("WebSocket");
        StreamCredentials credentials = held.AccessToken is { } typed
            ? StreamCredentials.Of(held.ClientId, typed)
            : StreamCredentials.Of(held.ClientId, token);
        ClientConfig config = options?.Config is { } passed ? ForClient(client, passed.Validate()) : client.Config;
        return new TradeSmartStream(credentials, config, null);
    }

    /// <summary>
    /// A configuration passed with a client: it takes the client's environment when it names none; one that names the
    /// other environment is refused (a stream is always in its client's environment).
    /// </summary>
    private static ClientConfig ForClient(TradeSmart client, ClientConfig passed)
    {
        TradeSmartEnvironment environment = client.Environment;
        if (passed.Environment is { } named && named != environment)
        {
            throw new ConfigurationException(
                "the config's environment '" + Environments.Wire(named) + "' differs from the client's '"
                + Environments.Wire(environment)
                + "'; leave Environment unset in the stream's config (or pass no config) and the stream takes the client's");
        }

        return passed with { Environment = environment };
    }

    // --- state

    /// <summary>
    /// The latest merged fields of one instrument (contract §9.3): <c>"EXCH|TOKEN"</c>, normalised like a subscription
    /// (<c>"nse|22"</c> finds <c>NSE|22</c>).
    /// </summary>
    /// <param name="key">One instrument key.</param>
    /// <returns>A read-only map of wire key to exact wire text, or <see langword="null"/> when never seen.</returns>
    /// <exception cref="RequestValidationException">The key is invalid.</exception>
    public IReadOnlyDictionary<string, string>? Snapshot(string key) => _engine.Snapshot(key);

    /// <summary>As <see cref="Snapshot(string)"/> for a <see cref="ScripKey"/>.</summary>
    /// <param name="key">One instrument.</param>
    /// <returns>A read-only map of wire key to exact wire text, or <see langword="null"/> when never seen.</returns>
    /// <exception cref="RequestValidationException">The key is the <see langword="default"/> one.</exception>
    public IReadOnlyDictionary<string, string>? Snapshot(ScripKey key) => _engine.Snapshot(key);

    /// <summary>Only the client id, the environment and the state; never the token.</summary>
    /// <returns><c>TradeSmartStream(client_id=..., environment=..., state=...)</c>.</returns>
    public override string ToString() =>
        "TradeSmartStream(client_id=" + _clientId + ", environment=" + Environments.Wire(Environment) + ", state="
        + State.Value() + ")";

    // --- lifecycle

    /// <summary>
    /// Connects and returns once <c>CONNECTED</c> (contract §9.1, §9.8); does nothing while the stream is already running.
    /// The first connect is never retried.
    /// </summary>
    /// <param name="timeout">The longest wait; <see langword="null"/> for <c>2 × WsAuthTimeout + 5</c> seconds.</param>
    /// <exception cref="RequestTimeoutException">Not <c>CONNECTED</c> within the timeout (the stream is then stopped), or no connect acknowledgement within <c>WsAuthTimeout</c>.</exception>
    /// <exception cref="AuthenticationException">An expired token, or the server rejected the connect.</exception>
    /// <exception cref="NetworkException">The socket could not be opened.</exception>
    /// <exception cref="TradeSmartException">The stream was stopped (create a new one).</exception>
    public void Start(TimeSpan? timeout = null)
    {
        TimeSpan limit = Checked(timeout ?? DefaultStartTimeout, nameof(timeout));
        Task? connect = BeginStart(CancellationToken.None);
        if (connect is null)
        {
            return;
        }

        var done = new Latch();
        _ = connect.ContinueWith(
            static (_, state) => ((Latch)state!).Set(),
            done,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        if (!done.Wait(limit))
        {
            _ = connect.ContinueWith(
                static t => _ = t.Exception, // observed: the connect may still fail after the timeout
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            Stop();
            throw new RequestTimeoutException("Stream did not connect within " + Seconds(limit.TotalSeconds) + "s");
        }

        if (connect.Exception is { } failure)
        {
            Stop();
            ExceptionDispatchInfo.Throw(StartFailure(failure.InnerException ?? failure));
        }

        if (!_everConnected)
        {
            Stop(); // Stop() raced the handshake
            throw new TradeSmartException("stream stopped before it connected");
        }
    }

    /// <summary>
    /// Connects; completes once <c>CONNECTED</c> (contract §9.1). Does nothing while the stream is already running. Its
    /// errors are those of <see cref="Start"/> (bounded by <c>WsAuthTimeout</c> for the socket and again for the
    /// acknowledgement), surfacing when awaited.
    /// </summary>
    /// <param name="cancellationToken">Cancels the connect: the stream is then closed and the task throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>Completes once <c>CONNECTED</c>.</returns>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        Task? connect = BeginStart(cancellationToken);
        if (connect is null)
        {
            return;
        }

        try
        {
            await connect.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await StopAsync().ConfigureAwait(false);
            Exception error = StartFailure(e);
            if (ReferenceEquals(error, e))
            {
                throw;
            }

            throw error;
        }

        if (!_everConnected)
        {
            await StopAsync().ConfigureAwait(false);
            throw new TradeSmartException("stream stopped before it connected");
        }
    }

    /// <summary>
    /// Closes the stream and waits up to <paramref name="timeout"/> for it and its handlers. Idempotent; called before
    /// <see cref="Start"/>, it does nothing.
    /// </summary>
    /// <remarks>
    /// From the moment <c>Stop</c> is called no further message reaches a handler: messages still waiting are discarded
    /// and their count logged once, at Warning when a <see cref="MessageAsync"/> handler is set, else at Debug. A message
    /// whose handlers are running finishes them, and <see cref="Disconnected"/> and <see cref="StateChanged"/> still
    /// run. A handler still running when the timeout expires (one that blocks) is not interrupted and the remaining ones
    /// may run after <c>Stop</c> returns; its thread is a background thread. Called from a handler, it only requests the
    /// close and returns at once. The closing handshake takes at most <c>CLOSE_TIMEOUT</c> (2 s).
    /// </remarks>
    /// <param name="timeout">The longest wait; <see langword="null"/> for 5 seconds.</param>
    public void Stop(TimeSpan? timeout = null) => StopBlocking(Checked(timeout ?? DefaultStopTimeout, nameof(timeout)), dispose: false);

    /// <summary>
    /// Closes the stream (contract §9.7): no handler gets a message any more, the socket is closed with a closing handshake
    /// of at most <c>CLOSE_TIMEOUT</c> (2 s), and <see cref="ReadAllAsync"/> ends after the messages already received.
    /// The running handlers (with a <see cref="MessageAsync"/> task) and the running <see cref="StateChangedAsync"/>
    /// tasks get <c>CLOSE_TIMEOUT</c> each, then are abandoned with one WARNING each. Idempotent; called from a handler
    /// (or from a task one started), it completes at once and the same waits run in the background; called before
    /// <see cref="Start"/>, it does nothing.
    /// </summary>
    /// <returns>Completes once the stream is <c>CLOSED</c> and the waits above are over.</returns>
    public Task StopAsync() => StopCoreAsync(dispose: false);

    /// <summary>
    /// Starts the stream if needed and blocks until it is <c>CLOSED</c> and every queued handler (<see cref="Error"/>
    /// for a terminal error included) has run.
    /// </summary>
    /// <exception cref="InvalidOperationException">Called from a stream event handler.</exception>
    /// <exception cref="TradeSmartException">
    /// The stream had already ended (stopped, or failed for good) before the call, for example between <see cref="Start"/>
    /// and this call: a stream never restarts; create a new one.
    /// </exception>
    public void RunForever()
    {
        if (InHandler)
        {
            throw new InvalidOperationException("RunForever() cannot be called from a stream event handler");
        }

        Start();
        _deliveryDone.Wait(Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Starts the stream if needed and completes once it is <c>CLOSED</c> and every queued handler has run.
    /// </summary>
    /// <param name="cancellationToken">Stops the stream, then the task throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>Completes once the stream has ended.</returns>
    /// <exception cref="InvalidOperationException">Called from a stream event handler (or a task one started).</exception>
    /// <exception cref="TradeSmartException">The stream had already ended before the call (create a new one).</exception>
    public async Task RunForeverAsync(CancellationToken cancellationToken = default)
    {
        if (InHandler)
        {
            throw new InvalidOperationException("RunForeverAsync() cannot be called from a stream event handler");
        }

        await StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _deliveryDone.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary><see cref="Stop"/> with its 5 s timeout; a stream never started cannot be started afterwards.</summary>
    public void Dispose() => StopBlocking(DefaultStopTimeout, dispose: true);

    /// <summary><see cref="StopAsync()"/>; a stream never started cannot be started afterwards.</summary>
    /// <returns>Completes as <see cref="StopAsync()"/> does.</returns>
    public ValueTask DisposeAsync() => new(StopCoreAsync(dispose: true));

    // --- iteration (§9.7)

    /// <summary>
    /// The delivered messages, in arrival order, for <c>await foreach</c> (the async stream's <c>async for</c>): each one
    /// after its handlers. Messages are kept from the first <c>MoveNextAsync</c> on, with the backlog limit and merge rule
    /// applied to those not yet read. The loop ends once the stream has ended and every message received before was
    /// read; after a terminal error it then throws that error. One loop at a time.
    /// </summary>
    /// <param name="cancellationToken">Ends the wait with <see cref="OperationCanceledException"/>.</param>
    /// <returns>The messages.</returns>
    /// <exception cref="InvalidOperationException">Another loop is reading (thrown by its first <c>MoveNextAsync</c>).</exception>
    public async IAsyncEnumerable<StreamMessage> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        MessageChannel.Reader reader = _channel.Attach();
        try
        {
            while (await reader.NextAsync(cancellationToken).ConfigureAwait(false) is { } message)
            {
                yield return message;
            }
        }
        finally
        {
            reader.Release();
        }
    }

    // --- subscriptions (§9.4)

    /// <summary>
    /// Subscribes to touchline (<c>tk</c>, then <c>tf</c>). Before <c>CONNECTED</c> only the subscription list changes;
    /// the request is sent on (re)connect. Never waits for the network; usable inside a handler.
    /// </summary>
    /// <param name="instruments"><c>"EXCH|TOKEN"</c>, a <see cref="ScripKey"/>, or a sequence of either.</param>
    /// <exception cref="RequestValidationException">Any other argument (<see langword="null"/> included) or an invalid instrument.</exception>
    /// <exception cref="SubscriptionLimitException">More than 1000 touchline and depth subscriptions; nothing is sent.</exception>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void SubscribeTouchline(object instruments) =>
        Change(SubscriptionKind.Touchline, ScripKeys.Parse(instruments), add: true);

    /// <summary>Unsubscribes from touchline (<c>uk</c>).</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <exception cref="RequestValidationException">An invalid argument.</exception>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void UnsubscribeTouchline(object instruments) =>
        Change(SubscriptionKind.Touchline, ScripKeys.Parse(instruments), add: false);

    /// <summary>Subscribes to depth (<c>dk</c>, then <c>df</c>), as <see cref="SubscribeTouchline"/>.</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <exception cref="RequestValidationException">An invalid argument.</exception>
    /// <exception cref="SubscriptionLimitException">More than 1000 touchline and depth subscriptions; nothing is sent.</exception>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void SubscribeDepth(object instruments) =>
        Change(SubscriptionKind.Depth, ScripKeys.Parse(instruments), add: true);

    /// <summary>Unsubscribes from depth (<c>udk</c>).</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <exception cref="RequestValidationException">An invalid argument.</exception>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void UnsubscribeDepth(object instruments) =>
        Change(SubscriptionKind.Depth, ScripKeys.Parse(instruments), add: false);

    /// <summary>Subscribes to order updates (<c>om</c>).</summary>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void SubscribeOrders() => Change(SubscriptionKind.Orders, [], add: true);

    /// <summary>Unsubscribes from order updates.</summary>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void UnsubscribeOrders() => Change(SubscriptionKind.Orders, [], add: false);

    /// <summary>Subscribes to position updates (<c>pk</c>, then <c>pm</c>).</summary>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void SubscribePositions() => Change(SubscriptionKind.Positions, [], add: true);

    /// <summary>Unsubscribes from position updates.</summary>
    /// <exception cref="TradeSmartException">The stream is stopped.</exception>
    public void UnsubscribePositions() => Change(SubscriptionKind.Positions, [], add: false);

    /// <summary><see cref="SubscribeTouchline"/> as a task (it never waits); its errors surface when awaited.</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task SubscribeTouchlineAsync(object instruments, CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Touchline, instruments, add: true, cancellationToken);

    /// <summary><see cref="UnsubscribeTouchline"/> as a task; its errors surface when awaited.</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task UnsubscribeTouchlineAsync(object instruments, CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Touchline, instruments, add: false, cancellationToken);

    /// <summary><see cref="SubscribeDepth"/> as a task; its errors surface when awaited.</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task SubscribeDepthAsync(object instruments, CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Depth, instruments, add: true, cancellationToken);

    /// <summary><see cref="UnsubscribeDepth"/> as a task; its errors surface when awaited.</summary>
    /// <param name="instruments">As <see cref="SubscribeTouchline"/>.</param>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task UnsubscribeDepthAsync(object instruments, CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Depth, instruments, add: false, cancellationToken);

    /// <summary><see cref="SubscribeOrders"/> as a task; its errors surface when awaited.</summary>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task SubscribeOrdersAsync(CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Orders, null, add: true, cancellationToken);

    /// <summary><see cref="UnsubscribeOrders"/> as a task; its errors surface when awaited.</summary>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task UnsubscribeOrdersAsync(CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Orders, null, add: false, cancellationToken);

    /// <summary><see cref="SubscribePositions"/> as a task; its errors surface when awaited.</summary>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task SubscribePositionsAsync(CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Positions, null, add: true, cancellationToken);

    /// <summary><see cref="UnsubscribePositions"/> as a task; its errors surface when awaited.</summary>
    /// <param name="cancellationToken">A token already cancelled gives a cancelled task.</param>
    /// <returns>A completed task, or a failed one.</returns>
    public Task UnsubscribePositionsAsync(CancellationToken cancellationToken = default) =>
        ChangeAsync(SubscriptionKind.Positions, null, add: false, cancellationToken);

    // --- internals: construction

    private static StreamCredentials PlainCredentials(string clientId, string accessToken)
    {
        CheckClientId(clientId);
        ArgumentNullException.ThrowIfNull(accessToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new ConfigurationException("No access token for the stream");
        }

        return StreamCredentials.Of(clientId, accessToken);
    }

    private static StreamCredentials TypedCredentials(string clientId, AccessToken accessToken)
    {
        CheckClientId(clientId);
        ArgumentNullException.ThrowIfNull(accessToken);
        return StreamCredentials.Of(clientId, accessToken);
    }

    private static void CheckClientId(string clientId)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        if (clientId.Length == 0)
        {
            throw new ConfigurationException("client_id must not be empty");
        }
    }

    // --- internals: lifecycle

    /// <summary>Starts the dispatcher and the connect; <see langword="null"/> when already running.</summary>
    /// <exception cref="TradeSmartException">The stream was stopped.</exception>
    private Task? BeginStart(CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            if (_started)
            {
                if (!_stopRequested && _engine.State != StreamState.CLOSED)
                {
                    return null;
                }

                throw new TradeSmartException("stream already stopped; create a new TradeSmartStream");
            }

            _started = true;
            _dispatcher.Start();
        }

        // On the thread pool: nothing of the connect runs on the caller's thread or context.
        return Task.Run(() => _engine.ConnectAsync(cancellationToken), CancellationToken.None);
    }

    /// <summary>Requests the close once; <see langword="false"/> when there is nothing to stop (never started, not disposing).</summary>
    private bool RequestStop(bool dispose)
    {
        bool first = false;
        lock (_lifecycle)
        {
            if (!_started && !dispose)
            {
                return false;
            }

            _started = true; // a stream stopped by Dispose before Start cannot start afterwards
            if (!_stopRequested)
            {
                first = true;
                _stopRequested = true;
                _dispatcher.Start(); // so delivery ends (and ReadAllAsync with it) even for a stream never connected
                _ = Task.Run(() => _engine.CloseAsync(), CancellationToken.None);
            }
        }

        if (first)
        {
            DropChains(); // the socket is closing: the chains go without u (contract §9.9)
            try
            {
                _stopping.Cancel(); // a chain factory's script-master download ends now, not at its read timeout
            }
            catch (AggregateException error)
            {
                // Every callback ran; one failing only means that download ends at its own read timeout instead.
                _log.Write(
                    LogCategory.Stream,
                    LogLevel.Debug,
                    "a stop callback failed: " + error.InnerExceptions[0].GetType().Name);
            }
        }

        return true;
    }

    private void StopBlocking(TimeSpan timeout, bool dispose)
    {
        if (!RequestStop(dispose) || InHandler)
        {
            return; // waiting for ourselves would deadlock: the close completes on its own
        }

        long start = System.Environment.TickCount64;
        if (!_engineEnded.Wait(timeout))
        {
            _log.Write(LogCategory.Stream, LogLevel.Warning, "stream thread did not stop within " + OneDecimal(timeout) + "s");
            return;
        }

        TimeSpan left = timeout == Timeout.InfiniteTimeSpan
            ? timeout
            : TimeSpan.FromMilliseconds(Math.Max(0, timeout.TotalMilliseconds - (System.Environment.TickCount64 - start)));
        if (!_deliveryDone.Wait(left))
        {
            _log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "a stream handler is still running after " + OneDecimal(timeout)
                    + "s; remaining handlers may run after Stop() returns");
        }
    }

    private async Task StopCoreAsync(bool dispose)
    {
        if (!RequestStop(dispose))
        {
            return;
        }

        Task afterClose;
        lock (_lifecycle)
        {
            afterClose = _afterClose ??= Task.Run(AfterCloseAsync, CancellationToken.None);
        }

        if (InHandler)
        {
            // Contract §9.6: from a handler (or a task one started) return at once; the bounded waits and the
            // abandonment run in the background (waiting here would wait for ourselves).
            return;
        }

        await afterClose.ConfigureAwait(false);
    }

    /// <summary>
    /// The error a failed start throws: the engine's refusal of a connect that a close (<c>Dispose</c>/<c>Stop</c>)
    /// overtook becomes "stream stopped before it connected"; any other error as it is.
    /// </summary>
    private Exception StartFailure(Exception error) =>
        _stopRequested && !_everConnected && error.GetType() == typeof(TradeSmartException)
            ? new TradeSmartException("stream stopped before it connected")
            : error;

    /// <summary>The bounded waits of <see cref="StopAsync()"/>, once: the handlers, then the state tasks.</summary>
    private async Task AfterCloseAsync()
    {
        await _engineEnded.Task.ConfigureAwait(false);
        if (!await Within(_deliveryDone.Task, Protocol.CloseTimeout).ConfigureAwait(false))
        {
            Abandon();
        }

        Task[] running = [.. _stateTasks.Keys];
        if (running.Length > 0 && !await Within(Task.WhenAll(running), Protocol.CloseTimeout).ConfigureAwait(false))
        {
            int left = running.Count(t => !t.IsCompleted);
            if (left > 0)
            {
                _log.Write(
                    LogCategory.Stream,
                    LogLevel.Warning,
                    left.ToString(CultureInfo.InvariantCulture) + " StateChangedAsync handler(s) still running "
                        + OneDecimal(Protocol.CloseTimeout) + "s after close; abandoned");
            }
        }
    }

    private static async Task<bool> Within(Task task, TimeSpan timeout)
    {
        try
        {
            await task.WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    // --- internals: subscriptions

    private void Change(SubscriptionKind kind, IReadOnlyList<ScripKey> keys, bool add)
    {
        if (_stopRequested)
        {
            throw new TradeSmartException("stream is closed; create a new stream");
        }

        if (add)
        {
            _engine.Subscribe(kind, keys);
        }
        else
        {
            _engine.Unsubscribe(kind, keys);
        }
    }

    private Task ChangeAsync(SubscriptionKind kind, object? instruments, bool add, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        try
        {
            IReadOnlyList<ScripKey> keys = kind is SubscriptionKind.Touchline or SubscriptionKind.Depth
                ? ScripKeys.Parse(instruments)
                : [];
            Change(kind, keys, add);
            return Task.CompletedTask;
        }
        catch (Exception e) // surfaces when awaited
        {
            return Task.FromException(e);
        }
    }

    // --- helpers

    private static TimeSpan Checked(TimeSpan timeout, string name)
    {
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(name, "the timeout must not be negative");
        }

        return timeout;
    }

    /// <summary>Seconds as Python prints a float (<c>25.0</c>, <c>0.3</c>).</summary>
    private static string Seconds(double value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal)
            ? text
            : text + ".0";
    }

    private static string OneDecimal(TimeSpan timeout) =>
        timeout == Timeout.InfiniteTimeSpan ? "inf" : timeout.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);

    private enum ControlKind
    {
        State,
        Connected,
        Reconnected,
        Disconnected,
        Failed,

        /// <summary>A live option chain has updates waiting (a signal, not a barrier).</summary>
        Chain,

        /// <summary>A live option chain's automatic move was refused in the receive path (for <see cref="Error"/>).</summary>
        Refused,
    }

    /// <summary>
    /// A connection event for the dispatcher, in order with the messages (a barrier in the backlog); or a live option
    /// chain's waiting updates.
    /// </summary>
    private sealed record Control(ControlKind Kind, StreamState StreamState, TradeSmartException? Error, ChainCore? Chain = null)
    {
        public static readonly Control Connected = new(ControlKind.Connected, default, null);
        public static readonly Control Reconnected = new(ControlKind.Reconnected, default, null);
        public static readonly Control Disconnected = new(ControlKind.Disconnected, default, null);

        public static Control State(StreamState state) => new(ControlKind.State, state, null);

        public static Control Failed(TradeSmartException error) => new(ControlKind.Failed, default, error);

        public static Control ForChain(ChainCore chain) => new(ControlKind.Chain, default, null, chain);

        public static Control Refused(TradeSmartException error) => new(ControlKind.Refused, default, error);
    }
}

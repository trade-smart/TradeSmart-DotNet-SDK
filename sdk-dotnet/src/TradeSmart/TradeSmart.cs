using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk;

/// <summary>
/// The TradeSmart API V2 REST client. Thread-safe: one client per account, shared by every thread; it keeps one
/// connection pool and the client-side rate limits.
/// </summary>
/// <remarks>
/// <para>
/// Every method has a blocking form and an <c>...Async</c> form that takes the same parameters plus an optional
/// <see cref="CancellationToken"/>. The async form throws the same exception, unwrapped, when awaited; a parameter
/// error surfaces when the task is awaited, never from the call itself.
/// </para>
/// <para>
/// Order safety: a state-changing call (an order, GTT, OCO or iceberg write, <c>GenAcsTok</c>) is sent at most once and
/// never retried; when its outcome is ambiguous it throws <see cref="OrderStatusUnknownException"/>: check the order
/// book before trying again. Reads are retried on network errors, timeouts, a server 429 and server errors.
/// </para>
/// <para>
/// Cancellation: a call cancelled before its request is handed over (while it waits for the rate limiter or a
/// connection) sends nothing and throws <see cref="OperationCanceledException"/>; cancelled after that, an order may be
/// live: it is logged as <c>unknown</c> and never resent.
/// </para>
/// <para>
/// UI programs: a blocking call never waits on a task, so calling it on a WinForms or WPF UI thread cannot deadlock,
/// but it freezes the window while it waits; prefer the <c>...Async</c> forms there.
/// </para>
/// </remarks>
public sealed partial class TradeSmart : IDisposable, IAsyncDisposable
{
    /// <summary>The login endpoint.</summary>
    private const string GenAcsTok = "GenAcsTok";

    private readonly Credentials _credentials;
    private readonly TimeProvider _time;

    /// <summary>A client for <paramref name="clientId"/> (contract §2.2).</summary>
    /// <param name="clientId">The client id (<c>uid</c> and <c>actid</c> on the wire); must not be empty.</param>
    /// <param name="options">The token, keys and configuration; <see langword="null"/> for none and the defaults.</param>
    /// <exception cref="ConfigurationException">
    /// The client id is empty; both <see cref="TradeSmartOptions.AccessToken"/> and <see cref="TradeSmartOptions.Token"/>
    /// are set; the token is not visible ASCII (the value is never shown); or the configuration is not valid.
    /// </exception>
    public TradeSmart(string clientId, TradeSmartOptions? options = null)
        : this(clientId, options, null, new ProcessEnvironment(), TimeProvider.System, null)
    {
    }

    /// <summary>A client wired to a test transport, environment, clock and sleeper.</summary>
    /// <param name="clientId">The client id.</param>
    /// <param name="options">The options.</param>
    /// <param name="transport">The transport; <see langword="null"/> builds the production one (after every check).</param>
    /// <param name="environment">The environment (<c>FromEnv</c>, and the script master's cache folder).</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="sleeper">How waits wait; <see langword="null"/> for the clock's own timers.</param>
    /// <param name="missingToken">Why <c>FromEnv</c> found no token, or <see langword="null"/>.</param>
    internal TradeSmart(
        string clientId,
        TradeSmartOptions? options,
        ITransport? transport,
        IEnvironment environment,
        TimeProvider timeProvider,
        ISleeper? sleeper,
        MissingToken? missingToken = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        options ??= new TradeSmartOptions();
        if (options.AccessToken is not null && options.Token is not null)
        {
            throw new ConfigurationException("set either TradeSmartOptions.AccessToken or TradeSmartOptions.Token, not both");
        }

        ClientConfig config = Environments.Resolve((options.Config ?? ClientConfig.Default).Validate(), null);
        _credentials = new Credentials(
            clientId,
            (object?)options.Token ?? options.AccessToken,
            options.AppKey is null ? null : new Secret(options.AppKey),
            options.SecretKey is null ? null : new Secret(options.SecretKey),
            config,
            timeProvider,
            missingToken);
        _time = timeProvider;
        Config = config;
        var log = new SdkLog(config.LoggerFactory);
        Environments.Announce(config, log);
        Engine = new CallEngine(
            config,
            transport ?? new HandlerTransport(config),
            _credentials,
            timeProvider,
            sleeper ?? new TimeProviderSleeper(timeProvider),
            log);
        CallEngine engine = Engine;
        ScriptMaster = new Core.Instruments.ScriptMaster(
            config, Core.Instruments.ScriptMaster.Transports(transport, config), timeProvider, log, environment, () => engine.IsClosed);
    }

    /// <summary>The client id (<c>uid</c> and <c>actid</c> on the wire).</summary>
    public string ClientId => _credentials.ClientId;

    /// <summary>The configuration (validated).</summary>
    public ClientConfig Config { get; }

    /// <summary>
    /// The environment this client talks to (contract §6.8): <see cref="TradeSmartEnvironment.Production"/> unless the
    /// configuration (or, for <see cref="FromEnv(ClientConfig?)"/>, <c>TRADESMART_ENVIRONMENT</c>) chose the sandbox.
    /// </summary>
    public TradeSmartEnvironment Environment => Environments.Effective(Config);

    /// <summary>
    /// The token when it was set as an <see cref="Sdk.AccessToken"/> (by <see cref="GenerateSession"/>,
    /// <see cref="SetAccessToken(Sdk.AccessToken)"/>, the options or the saved login); <see langword="null"/> when there
    /// is none or it was set as text.
    /// </summary>
    public AccessToken? AccessToken => _credentials.AccessToken;

    /// <summary>The one call path of every method.</summary>
    internal CallEngine Engine { get; }

    /// <summary>The client id and held token, for <c>TradeSmartStream.FromClient</c>.</summary>
    internal Credentials HeldCredentials => _credentials;

    /// <summary>
    /// A client from the <c>TRADESMART_*</c> environment variables or the saved login (contract §6.4). With an App Key
    /// but no usable token the client is built, and its first authenticated call names the reason.
    /// </summary>
    /// <param name="config">The configuration; <see langword="null"/> for <see cref="ClientConfig.Default"/>.</param>
    /// <returns>The client.</returns>
    /// <exception cref="ConfigurationException">
    /// No client id; no usable token and no App Key (the message names the login command); or an environment token
    /// that is not visible ASCII.
    /// </exception>
    /// <exception cref="AuthenticationException">The saved login has expired and there is no App Key.</exception>
    public static TradeSmart FromEnv(ClientConfig? config = null) =>
        FromEnv(config, null, new ProcessEnvironment(), TimeProvider.System, null);

    /// <summary><see cref="FromEnv(ClientConfig?)"/> wired to a test transport, environment, clock and sleeper.</summary>
    internal static TradeSmart FromEnv(
        ClientConfig? config, ITransport? transport, IEnvironment environment, TimeProvider timeProvider, ISleeper? sleeper)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ClientConfig given = (config ?? ClientConfig.Default).Validate();
        ClientConfig validated = Environments.Resolve(given, environment);
        ResolvedCredentials found = EnvResolver.Resolve(
            environment,
            timeProvider,
            EnvResolver.Kind.Client,
            validated.CheckTokenExpiry,
            Environments.Effective(validated),
            Environments.SourceOf(given, environment));
        var options = new TradeSmartOptions
        {
            AccessToken = found.EnvToken?.Reveal(),
            Token = found.SavedToken,
            AppKey = found.AppKey?.Reveal(),
            SecretKey = found.SecretKey?.Reveal(),
            Config = validated,
        };
        return new TradeSmart(
            found.ClientId, options, transport, environment, timeProvider, sleeper, found.Missing);
    }

    /// <summary>
    /// Replaces the token with text (contract §6.3): stripped of surrounding whitespace; a blank one means no token. A
    /// text token is not checked for expiry.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <exception cref="ConfigurationException">The token is not visible ASCII (never shown); the old token stays.</exception>
    public void SetAccessToken(string token) => _credentials.Set(token);

    /// <summary>
    /// Replaces the token (contract §6.3). With <see cref="ClientConfig.CheckTokenExpiry"/> on, an expired token fails
    /// every authenticated call with <see cref="AuthenticationException"/> before anything is sent.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <exception cref="ConfigurationException">Its value is not visible ASCII; the old token stays.</exception>
    public void SetAccessToken(AccessToken token) => _credentials.Set(token);

    /// <summary>The URL to open in a browser so the user can authorise the app (contract §6.1).</summary>
    /// <returns><c>&lt;authorize_url&gt;?client_id=&lt;app key&gt;</c>.</returns>
    /// <exception cref="ConfigurationException">There is no App Key.</exception>
    public string LoginUrl() => AuthorizeUrl.Build(Config, _credentials.RequireAppKey());

    /// <summary>
    /// Exchanges a single-use authorisation code for an access token (<c>GenAcsTok</c>: no <c>Authorization</c> header,
    /// sent at most once) and stores it on the client (contract §6.1, §6.3).
    /// </summary>
    /// <param name="code">The code from the login redirect.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The token, valid until the next 06:00 IST.</returns>
    /// <exception cref="ConfigurationException">There is no App Key or Secret Key, or the code is empty; nothing is sent.</exception>
    /// <exception cref="AuthenticationException">
    /// The server refused the code; or the outcome is unknown or the answer unreadable (the code is spent: restart the
    /// login).
    /// </exception>
    /// <exception cref="NetworkException">No connection could be made (the code was not used; also
    /// <see cref="RequestTimeoutException"/> for a connect timeout).</exception>
    public AccessToken GenerateSession(string code, CancellationToken cancellationToken = default)
    {
        CallSpec<AccessToken> spec = SessionSpec(code);
        AccessToken token;
        try
        {
            token = Engine.Call(spec, cancellationToken);
        }
        catch (TradeSmartException error)
            when (SessionError(error, Environments.AuthNote(Config, stream: false)) is { } mapped)
        {
            throw mapped;
        }

        _credentials.Set(token);
        return token;
    }

    /// <summary>The async form of <see cref="GenerateSession"/>.</summary>
    /// <param name="code">The code from the login redirect.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The token, valid until the next 06:00 IST.</returns>
    public async Task<AccessToken> GenerateSessionAsync(string code, CancellationToken cancellationToken = default)
    {
        CallSpec<AccessToken> spec = SessionSpec(code);
        AccessToken token;
        try
        {
            token = await Engine.CallAsync(spec, cancellationToken).ConfigureAwait(false);
        }
        catch (TradeSmartException error)
            when (SessionError(error, Environments.AuthNote(Config, stream: false)) is { } mapped)
        {
            throw mapped;
        }

        _credentials.Set(token);
        return token;
    }

    /// <summary>
    /// Calls any endpoint (contract §2.5). The name is trimmed of whitespace and slashes and must then be ASCII letters;
    /// a name the safety rules know takes its documented spelling (<c>"placeorder"</c> is the never-retried
    /// <c>PlaceOrder</c>, with its rate limit and outcome log), any other is sent as given. <c>uid</c> is added when
    /// absent. The call is always authenticated, and a <c>Not_Ok</c> "no data" reply is an
    /// <see cref="ApiException"/>, never an empty list.
    /// </summary>
    /// <param name="endpoint">The endpoint name, such as <c>"Limits"</c>.</param>
    /// <param name="payload">
    /// Wire keys to values, sent in the dictionary's order: <see cref="string"/>, <see cref="decimal"/> (its plain text
    /// with its scale), <see cref="long"/> / <see cref="int"/>, <see cref="bool"/> (<c>Yes</c> / <c>No</c>), or a
    /// dictionary (string keys) or list of such values, at any depth (the OCO bodies).
    /// </param>
    /// <param name="parameters">Whether the call is state-changing (required) and the expected shape.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>
    /// The parsed body: a read-only <see cref="IReadOnlyDictionary{TKey,TValue}"/> of string to value (in wire order)
    /// or a read-only <see cref="IReadOnlyList{T}"/>; a JSON number is its exact text (<see cref="string"/>), strings,
    /// booleans and <see langword="null"/> are as received.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <see cref="RequestParams.StateChanging"/> is not set, or a value at any depth is <see langword="null"/>, a
    /// <see cref="double"/> / <see cref="float"/> or another type; nothing is sent.
    /// </exception>
    /// <exception cref="ConfigurationException">The name is not ASCII letters, or the client is closed.</exception>
    /// <exception cref="RequestValidationException">A string holds a lone surrogate; nothing is sent.</exception>
    /// <exception cref="OrderStatusUnknownException">A state-changing call may have been executed.</exception>
    public object? Request(
        string endpoint,
        IReadOnlyDictionary<string, object?> payload,
        RequestParams parameters,
        CancellationToken cancellationToken = default) =>
        Engine.Call(RequestSpec(endpoint, payload, parameters), cancellationToken);

    /// <summary>The async form of <see cref="Request"/>.</summary>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="payload">Wire keys to values.</param>
    /// <param name="parameters">Whether the call is state-changing (required) and the expected shape.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The parsed body, as <see cref="Request"/> returns it.</returns>
    public async Task<object?> RequestAsync(
        string endpoint,
        IReadOnlyDictionary<string, object?> payload,
        RequestParams parameters,
        CancellationToken cancellationToken = default)
    {
        CallSpec<object?> spec = RequestSpec(endpoint, payload, parameters);
        return await Engine.CallAsync(spec, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases the connections. Every later call throws <see cref="ConfigurationException"/> (<c>client is closed;
    /// create a new client</c>) and sends nothing; an order call logs <c>not_sent</c>. Idempotent.
    /// </summary>
    public void Dispose() => Engine.Dispose();

    /// <summary>As <see cref="Dispose"/>.</summary>
    /// <returns>A completed task.</returns>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The client id and environment only; never a token or key.</summary>
    /// <returns><c>TradeSmart(client_id=&lt;id&gt;, environment=&lt;production|sandbox&gt;)</c>.</returns>
    public override string ToString() => "TradeSmart(client_id=" + ClientId + ", environment=" + Environments.Wire(Environment) + ")";

    /// <summary>
    /// What a failed login becomes (contract §6.3): an API error is <see cref="AuthenticationException"/> with
    /// <c>GenAcsTok failed: &lt;emsg&gt;</c> and the client's environment note <paramref name="note"/> (contract §4.2; an
    /// <see cref="AuthenticationException"/> from the reply has it already); an unknown outcome or an unreadable answer is
    /// <see cref="AuthenticationException"/> telling to restart the login (the code is single-use); a provably unsent
    /// failure (no connection, a closed client, a cancellation) keeps its type. Nothing is chained.
    /// </summary>
    private static AuthenticationException? SessionError(TradeSmartException error, string note) => error switch
    {
        AuthenticationException => null,
        ApiException api => new AuthenticationException(
            api.Emsg is { } emsg && !Whitespace.IsBlank(emsg)
                ? GenAcsTok + " failed: " + emsg + note
                : GenAcsTok + " failed (no error message from the server)" + note,
            api.Endpoint,
            api.HttpStatus,
            api.Emsg,
            api.RequestTime,
            api.Raw),
        OrderStatusUnknownException unknown => new AuthenticationException(
            GenAcsTok + " outcome unknown: the authorisation code is single-use; restart the login",
            GenAcsTok,
            unknown.HttpStatus,
            null,
            null,
            null),
        ResponseParseException parse => new AuthenticationException(
            GenAcsTok + " response could not be parsed; the authorisation code is single-use; restart the login",
            GenAcsTok,
            parse.HttpStatus,
            null,
            null,
            null),
        _ => null,
    };

    /// <summary>The ack id of a <c>Request()</c> result: its <c>norenordno</c> (<c>al_id</c> for the GTT and OCO writes).</summary>
    private static Func<object?, string?> RequestAckId(string endpoint)
    {
        string key = SuccessWords.AckField(endpoint) ?? "norenordno";
        return result => result is IReadOnlyDictionary<string, object?> map && map.TryGetValue(key, out object? id)
            ? id as string
            : null;
    }

    /// <summary>The <c>GenAcsTok</c> call: the keys and a non-empty code are required before anything is built.</summary>
    private CallSpec<AccessToken> SessionSpec(string code)
    {
        (string appKey, string secretKey) = _credentials.RequireKeys();
        string checksum = Checksum.Compute(appKey, secretKey, code);
        var payload = new OrderedMap();
        payload.Set("code", code);
        payload.Set("checksum", checksum);
        return new CallSpec<AccessToken>(
            GenAcsTok,
            payload,
            (result, response) =>
            {
                try
                {
                    return result is Classified.Ok { Body: IReadOnlyDictionary<string, object?> body }
                        ? AccessToken.FromResponse(body, _time.GetUtcNow())
                        : throw new ModelParseException(nameof(Sdk.AccessToken), GenAcsTok, [], protectedKey: false);
                }
                catch (ModelParseException failure)
                {
                    throw new ResponseParseException(failure.Message, GenAcsTok, response.HttpStatus, response.BodyText);
                }
            },
            stateChanging: true,
            authenticated: false);
    }

    /// <summary>The <c>Request()</c> call: every argument is checked before the call path (no outcome line).</summary>
    private CallSpec<object?> RequestSpec(
        string endpoint, IReadOnlyDictionary<string, object?> payload, RequestParams parameters)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.StateChanging is not { } stateChanging)
        {
            throw new ArgumentException(
                "RequestParams.StateChanging must be set: true for a call that changes state (sent at most once, never"
                    + " retried), false for a read",
                nameof(parameters));
        }

        CanonicalName name = RequestNames.Canonical(endpoint);
        OrderedMap wire = RequestValues.ToWire(payload);
        if (!wire.ContainsKey("uid"))
        {
            wire.Set("uid", ClientId);
        }

        return new CallSpec<object?>(
            name.Endpoint,
            wire,
            static (result, _) => result is Classified.Ok ok ? ModelSupport.Plain(ok.Body) : null,
            stateChanging,
            parameters.Expect,
            allowEmpty: false,
            rateGroup: name.RateGroup,
            authenticated: true,
            ackId: RequestAckId(name.Endpoint));
    }
}

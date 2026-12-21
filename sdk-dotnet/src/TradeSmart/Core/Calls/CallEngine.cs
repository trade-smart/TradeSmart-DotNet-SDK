using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>
/// The one call path every client method uses (contract §2.5, §3.4, §4.2, §5.1-5.6, §6.3). One
/// per client; thread-safe.
/// </summary>
/// <remarks>
/// <para>
/// Per attempt: the closed check, the token check, the rate limit (acquired before every attempt, retries included; its
/// own refusal is never retried), a cancellation check, the build (body bytes and headers, before anything counts as
/// sent), the send (the transport waits for a connection permit, then hands the request over and reports it through
/// <see cref="SendOptions.OnSent"/>), the classification with the canonical endpoint name and flag, and the decoding. A
/// read is retried by contract §5.1 (never after an error from a hook, a cancellation or the client limiter); a
/// state-changing call is sent at most once. An order endpoint gets one outcome line (§5.6): the closed and token
/// checks are inside the logged block (<c>not_sent</c>); a validation error raised while the caller builds the
/// <see cref="CallSpec{T}"/> is before it (no line).
/// </para>
/// <para>
/// Cancellation: cancelled before the hand-over (the rate-limit wait, the permit wait, or already
/// cancelled), nothing is sent, nothing is logged and <see cref="OperationCanceledException"/> passes through; after
/// it, an order logs <c>unknown</c> with the Warning <c>&lt;Endpoint&gt;: outcome unknown - check orders()</c> (timed
/// from the hand-over), the exception passes through, and nothing is ever resent.
/// </para>
/// <para>
/// <see cref="Call{T}"/> and <see cref="CallAsync{T}"/> share every step except waiting: the blocking form waits only
/// on primitives (<see cref="ISleeper.Sleep"/>, the transport's synchronous send and permit wait) and never on a
/// <see cref="Task"/>, so a WinForms or WPF UI thread calling it cannot deadlock; the async form awaits with
/// <c>ConfigureAwait(false)</c> throughout.
/// </para>
/// </remarks>
internal sealed class CallEngine : IDisposable
{
    /// <summary>The message of every call on a disposed client (contract §2.2).</summary>
    public const string ClosedMessage = "client is closed; create a new client";

    private readonly ITransport _transport;
    private readonly Credentials _credentials;
    private readonly RetryPolicy _policy;
    private readonly ISleeper _sleeper;
    private readonly TimeProvider _time;
    private readonly SdkLog _log;
    private readonly OutcomeLog _outcomes;
    private readonly string _baseUrl;
    private readonly string _authNote;
    private readonly bool _logPayloads;
    private int _closed;

    /// <summary>The call path of one client.</summary>
    /// <param name="config">The validated configuration.</param>
    /// <param name="transport">The transport; disposed with the engine.</param>
    /// <param name="credentials">The client's token (the bearer of authenticated calls).</param>
    /// <param name="time">The clock: the rate limits, the expiry check and the outcome times.</param>
    /// <param name="sleeper">How the rate limiter and the retry back-off wait.</param>
    /// <param name="log">The SDK's loggers.</param>
    /// <param name="policy">The retry policy; <see langword="null"/> for the configuration's.</param>
    public CallEngine(
        ClientConfig config,
        ITransport transport,
        Credentials credentials,
        TimeProvider time,
        ISleeper sleeper,
        SdkLog log,
        RetryPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(sleeper);
        ArgumentNullException.ThrowIfNull(log);
        _transport = transport;
        _credentials = credentials;
        _time = time;
        _sleeper = sleeper;
        _log = log;
        _policy = policy ?? new RetryPolicy(config);
        _outcomes = new OutcomeLog(log);
        _baseUrl = config.BaseUrl;
        _authNote = Environments.AuthNote(config, stream: false);
        _logPayloads = config.LogPayloads;
        Limiter = new RateLimiter(config, time, sleeper, log);
    }

    /// <summary>The client's rate limiter (one state for every thread and both forms).</summary>
    public RateLimiter Limiter { get; }

    /// <summary>The SDK's loggers.</summary>
    public SdkLog Log => _log;

    /// <summary>Whether <see cref="Dispose"/> ran.</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>
    /// How long until <paramref name="n"/> more order calls fit the per-minute window of the orders rate
    /// group; read only (nothing is recorded). <c>PlaceSlicedOrder</c> checks it before its first slice (contract §5.7).
    /// </summary>
    /// <param name="n">The number of slices, at least 1.</param>
    /// <returns>
    /// Zero when they fit now, the wait otherwise, or <see langword="null"/> when <paramref name="n"/> is more than
    /// <c>OrderRateLimitPerMinute</c>.
    /// </returns>
    public TimeSpan? OrderRoomWait(int n) => Limiter.WaitFor(RequestNames.OrdersGroup, n, TimeSpan.FromSeconds(60));

    /// <summary>Runs <paramref name="spec"/> on the calling thread.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="spec">The call.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The decoded result.</returns>
    /// <exception cref="TradeSmartException">The call's SDK error.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public T Call<T>(CallSpec<T> spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var progress = new Progress(_time);
        T result;
        try
        {
            result = Run(spec, progress, cancellationToken);
        }
        catch (Exception error)
        {
            Failed(spec, progress, error);
            throw;
        }

        Accepted(spec, progress, result);
        return result;
    }

    /// <summary>Runs <paramref name="spec"/> without blocking; fails as <see cref="Call{T}"/> throws.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="spec">The call.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The decoded result.</returns>
    public async Task<T> CallAsync<T>(CallSpec<T> spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var progress = new Progress(_time);
        T result;
        try
        {
            result = await RunAsync(spec, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Failed(spec, progress, error);
            throw;
        }

        Accepted(spec, progress, result);
        return result;
    }

    /// <summary>Closes the client: every later call is refused with nothing sent; the transport is disposed. Idempotent.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _transport.Dispose();
        }
    }

    /// <summary>The kind of an SDK exception raised by the classification or the decoding, for the retry decision.</summary>
    private static FailureKind KindOf(TradeSmartException error) => error switch
    {
        RateLimitException { HttpStatus: not null } => FailureKind.RateLimit,
        ServerException => FailureKind.Server,
        AuthenticationException => FailureKind.Authentication,
        NotFoundException => FailureKind.NotFound,
        ResponseParseException => FailureKind.ResponseParse,
        NetworkException => FailureKind.Network,
        RequestTimeoutException => FailureKind.RequestTimeout,
        _ => FailureKind.Api, // never retried
    };

    /// <summary>A server 429's <c>Retry-After</c>; never the client limiter's (it is not retried anyway).</summary>
    private static TimeSpan? RetryAfterOf(TradeSmartException error) =>
        error is RateLimitException { HttpStatus: not null } limited ? limited.RetryAfter : null;

    /// <summary>Throws <paramref name="error"/>, keeping its stack when it was thrown before.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Throw(TradeSmartException error) => ExceptionDispatchInfo.Throw(error);

    private T Run<T>(CallSpec<T> spec, Progress progress, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            Dictionary<string, string> headers = Open(spec);
            Limiter.Acquire(spec.RateGroup, spec.Endpoint, cancellationToken);
            PreparedRequest request = Build(spec, headers, cancellationToken);
            Failure failure;
            try
            {
                RawResponse response = _transport.Send(request, progress.Options(spec.StateChanging), cancellationToken);
                return Finish(spec, response, progress);
            }
            catch (TransportFailure sendFailure)
            {
                failure = progress.Of(sendFailure, spec);
            }
            catch (TradeSmartException error)
            {
                failure = new Failure(error, KindOf(error));
            }

            TimeSpan delay = RetryDelay(spec, attempt, failure);
            LogRetry(spec, attempt, failure, delay);
            _sleeper.Sleep(delay, cancellationToken);
        }
    }

    private async Task<T> RunAsync<T>(CallSpec<T> spec, Progress progress, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            Dictionary<string, string> headers = Open(spec);
            await Limiter.AcquireAsync(spec.RateGroup, spec.Endpoint, cancellationToken).ConfigureAwait(false);
            PreparedRequest request = Build(spec, headers, cancellationToken);
            Failure failure;
            try
            {
                RawResponse response = await _transport
                    .SendAsync(request, progress.Options(spec.StateChanging), cancellationToken)
                    .ConfigureAwait(false);
                return Finish(spec, response, progress);
            }
            catch (TransportFailure sendFailure)
            {
                failure = progress.Of(sendFailure, spec);
            }
            catch (TradeSmartException error)
            {
                failure = new Failure(error, KindOf(error));
            }

            TimeSpan delay = RetryDelay(spec, attempt, failure);
            LogRetry(spec, attempt, failure, delay);
            await _sleeper.SleepAsync(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The closed check and the headers: the bearer token unless the call is unauthenticated (contract §6.3).</summary>
    private Dictionary<string, string> Open<T>(CallSpec<T> spec)
    {
        EnsureOpen();
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (spec.Authenticated)
        {
            headers["Authorization"] = "Bearer " + _credentials.Bearer(spec.Endpoint);
        }

        return headers;
    }

    private void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new ConfigurationException(ClosedMessage);
        }
    }

    /// <summary>
    /// The request, built in full before anything counts as sent (contract §5.2): the body bytes
    /// (<see cref="RequestValidationException"/> for text that is not valid UTF-8) and the URL. A cancellation that
    /// landed just after the rate-limit wait, or a <see cref="Dispose"/> during it, stops the call here: nothing sent.
    /// </summary>
    private PreparedRequest Build<T>(CallSpec<T> spec, Dictionary<string, string> headers, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOpen();
        byte[] body = spec.Body();
        LogPayload(spec);
        return new PreparedRequest(new Uri(_baseUrl + "/" + spec.Endpoint, UriKind.Absolute), headers, body);
    }

    /// <summary>
    /// Classifies the response (contract §4.2, with the spec's canonical endpoint and flag) and decodes a success. An
    /// internal <see cref="ModelParseException"/> from the decoding, or any other non-SDK exception (named by its type
    /// only), becomes <see cref="ResponseParseException"/> on a read and <see cref="OrderStatusUnknownException"/> on a
    /// state-changing call, never chained (contract §4.1, §13).
    /// </summary>
    private T Finish<T>(CallSpec<T> spec, RawResponse response, Progress progress)
    {
        string text = response.BodyText;
        ParsedBody body = Classifier.Parse(text);
        LogResponse(spec, response, body, progress);
        TimeSpan? retryAfter = RetryPolicy.RetryAfterHeader(response.Status, First(response.Header("Retry-After")));
        Classified classified = Classifier.Classify(
            spec.Endpoint, response.Status, body, spec.StateChanging, spec.Expect, spec.AllowEmpty, retryAfter);
        if (classified is Classified.Failed failed)
        {
            // An authentication refusal the server sent names this client's environment and host (contract §4.2).
            throw failed.Error is AuthenticationException refused
                ? new AuthenticationException(
                    refused.Message + _authNote,
                    refused.Endpoint,
                    refused.HttpStatus,
                    refused.Emsg,
                    refused.RequestTime,
                    refused.Raw)
                : failed.Error;
        }

        try
        {
            return spec.Decode(classified, new ResponseInfo(response.Status, text));
        }
        catch (ModelParseException error)
        {
            throw spec.StateChanging
                ? new OrderStatusUnknownException(
                    spec.Endpoint,
                    error.Message + "; the request may have been executed; check " + SuccessWords.CheckHint(spec.Endpoint)
                        + " before retrying",
                    response.Status,
                    text)
                : new ResponseParseException(error.Message, spec.Endpoint, response.Status, text);
        }
        catch (Exception error) when (error is not (TradeSmartException or OperationCanceledException))
        {
            // Any other decoding failure: only its type name is shown (its message may hold body text).
            string type = error.GetType().Name;
            throw spec.StateChanging
                ? new OrderStatusUnknownException(
                    spec.Endpoint,
                    "the acknowledgement could not be read (" + type + "); the request may have been executed; check "
                        + SuccessWords.CheckHint(spec.Endpoint) + " before retrying",
                    response.Status,
                    text)
                : new ResponseParseException(
                    spec.Endpoint + ": the response could not be read (" + type + ")", spec.Endpoint, response.Status, text);
        }
    }

    /// <summary>The delay before the next attempt (contract §5.1), or the failure thrown when it is final.</summary>
    private TimeSpan RetryDelay<T>(CallSpec<T> spec, int attempt, Failure failure)
    {
        TimeSpan? delay = failure.Retryable
            ? _policy.Next(attempt, RetryAfterOf(failure.Error), failure.Kind, spec.StateChanging)
            : null; // a body over max_response_bytes would come again
        if (delay is null)
        {
            Throw(failure.Error);
        }

        return delay.Value;
    }

    private void Accepted<T>(CallSpec<T> spec, Progress progress, T result)
    {
        if (OutcomeLog.IsLogged(spec.Endpoint))
        {
            _outcomes.Accepted(spec.Endpoint, OutcomeLog.Id(spec.Endpoint, spec.Payload, spec.AckId(result)), progress.SinceStart);
        }
    }

    private void Failed<T>(CallSpec<T> spec, Progress progress, Exception error)
    {
        if (!OutcomeLog.IsLogged(spec.Endpoint))
        {
            return;
        }

        string id = OutcomeLog.Id(spec.Endpoint, spec.Payload, null);
        if (error is TradeSmartException sdkError)
        {
            _outcomes.Failure(spec.Endpoint, sdkError, progress.Sent, id, progress.SinceStart);
        }
        else if (progress.Sent)
        {
            // A cancellation (or any other non-SDK exception) after the hand-over: the order may be live.
            _outcomes.Interrupted(spec.Endpoint, id, progress.SinceSent);
        }
    }

    /// <summary>DEBUG <c>POST /&lt;Endpoint&gt; -&gt; HTTP &lt;status&gt; stat=&lt;stat&gt; in &lt;ms&gt; ms</c>; never the body.</summary>
    private void LogResponse<T>(CallSpec<T> spec, RawResponse response, ParsedBody body, Progress progress)
    {
        if (!_log.IsEnabled(LogCategory.Transport, LogLevel.Debug))
        {
            return;
        }

        _log.Write(
            LogCategory.Transport,
            LogLevel.Debug,
            string.Create(
                CultureInfo.InvariantCulture,
                $"POST /{spec.Endpoint} -> HTTP {response.Status} stat={body.Stat ?? "None"} in {Milliseconds(progress.SinceSent)} ms"));
    }

    /// <summary>
    /// DEBUG <c>POST /&lt;Endpoint&gt; attempt &lt;n&gt; failed (&lt;kind&gt;); retrying in &lt;ms&gt; ms</c>, just before
    /// the back-off of a retried read: the 1-based number of the attempt that failed, its failure kind word
    /// (<see cref="FailureKinds.Word"/>) and the delay. Never a body, a header or an exception message; a
    /// state-changing call never gets here (it is never retried).
    /// </summary>
    private void LogRetry<T>(CallSpec<T> spec, int attempt, Failure failure, TimeSpan delay)
    {
        if (!_log.IsEnabled(LogCategory.Transport, LogLevel.Debug))
        {
            return;
        }

        _log.Write(
            LogCategory.Transport,
            LogLevel.Debug,
            string.Create(
                CultureInfo.InvariantCulture,
                $"POST /{spec.Endpoint} attempt {attempt + 1} failed ({FailureKinds.Word(failure.Kind)}); retrying in {SdkLog.WaitMilliseconds(delay)} ms"));
    }

    /// <summary>With <c>LogPayloads</c> on, the payload at DEBUG, redacted (contract §12, §13); off by default.</summary>
    private void LogPayload<T>(CallSpec<T> spec)
    {
        if (!_logPayloads || !_log.IsEnabled(LogCategory.Transport, LogLevel.Debug))
        {
            return;
        }

        string payload;
        try
        {
            payload = Encoding.UTF8.GetString(JData.Encode(Redactor.RedactMap(spec.Payload)));
        }
        catch (Exception error) when (error is RequestValidationException or ArgumentException)
        {
            payload = "<not shown>";
        }

        _log.Write(LogCategory.Transport, LogLevel.Debug, "POST /" + spec.Endpoint + " payload=" + payload);
    }

    private static string? First(IReadOnlyList<string> values) => values.Count > 0 ? values[0] : null;

    private static long Milliseconds(TimeSpan elapsed) =>
        (long)Math.Round(Math.Max(0, elapsed.TotalMilliseconds), MidpointRounding.ToEven);

    /// <summary>A failed attempt: the SDK exception and its kind (which decides whether a read is retried).</summary>
    private readonly record struct Failure(TradeSmartException Error, FailureKind Kind, bool Retryable = true);

    /// <summary>One call's progress: when it started, and whether (and when) the request was handed over.</summary>
    private sealed class Progress(TimeProvider time)
    {
        private readonly long _started = time.GetTimestamp();
        private long _sentAt;
        private int _sent;

        /// <summary>Whether the request may have reached the server.</summary>
        public bool Sent => Volatile.Read(ref _sent) != 0;

        /// <summary>The time since the call started (rate-limit waits included).</summary>
        public TimeSpan SinceStart => time.GetElapsedTime(_started);

        /// <summary>The time since the request was handed over.</summary>
        public TimeSpan SinceSent => time.GetElapsedTime(Volatile.Read(ref _sentAt));

        /// <summary>The send options of one attempt, reporting the hand-over here.</summary>
        public SendOptions Options(bool stateChanging) => new(stateChanging, MarkSent);

        /// <summary>
        /// A send failure: whether the request may have reached the server is the failure's word (a connect-phase failure
        /// after the hand-over still proves nothing was sent), and its SDK exception.
        /// </summary>
        public Failure Of<T>(TransportFailure failure, CallSpec<T> spec)
        {
            Volatile.Write(ref _sent, failure.SendStarted ? 1 : 0);
            return new Failure(failure.ToException(spec.StateChanging, spec.Endpoint), failure.Kind, failure.Retryable);
        }

        private void MarkSent()
        {
            Volatile.Write(ref _sentAt, time.GetTimestamp());
            Volatile.Write(ref _sent, 1);
        }
    }
}

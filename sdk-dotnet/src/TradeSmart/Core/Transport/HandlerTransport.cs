using System.Net;
using System.Net.Http.Headers;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// The production transport: one <see cref="HttpClient"/> over the SDK's own
/// <see cref="SocketsHttpHandler"/> (no redirects, HTTP/1.1 exactly, <c>max_connections</c>, <c>keepalive_expiry</c>,
/// <c>connect_timeout</c>), the connection permits in front of it, and the read deadline. State-changing calls send
/// their body through <see cref="WriteOnceContent"/>, over the shared handler or over one that opens a new connection
/// per request, as <see cref="HandlerFactory.WriteMode"/> says. Thread-safe; no lock is held across I/O.
/// </summary>
/// <remarks>
/// Order of a send: build the request in full (§5.2 "build before send"), wait for a permit (the pool wait: the connect
/// timeout for a state-changing call, the read timeout for a read, §3.3), check the closed state and the caller's
/// cancellation again (the permit wait can grant a permit to a waiter cancelled at that moment; such a call ends
/// cancelled with nothing sent), run <see cref="SendOptions.OnSent"/>, then
/// hand it to the handler under a deadline of <c>read_timeout</c> that covers sending, the headers and the whole body
/// (<see cref="HttpClient.Timeout"/> is infinite, so the SDK's deadline is told apart from the caller's cancellation).
/// The body is read into one buffer (sized from <c>Content-Length</c> when the server announces it) and refused past
/// <c>max_response_bytes</c> while it is read, or at once when the announced length is longer. The blocking path uses
/// <see cref="HttpClient.Send(HttpRequestMessage, HttpCompletionOption, CancellationToken)"/> and blocking reads, so it
/// never waits on a task.
/// </remarks>
internal sealed class HandlerTransport : ITransport
{
    private const string ClosedMessage = "client is closed; create a new client";

    /// <summary>Headers the SDK or the handler decide; one in a <see cref="PreparedRequest"/> is refused.</summary>
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Expect", "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive", "Host", "TE", "Trailer", "Upgrade",
        "Proxy-Connection",
    };

    private readonly HttpClient _reads;
    private readonly HttpClient _writes;
    private readonly ConnectionPermits _permits;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _readTimeout;
    private readonly string _userAgent;
    private readonly int _maxResponseBytes;
    private readonly bool _singleUse;
    private int _closed;
    private int _used;

    /// <summary>Creates the transport for <paramref name="config"/> (validated here).</summary>
    public HandlerTransport(ClientConfig config)
        : this(config, HandlerFactory.WriteMode)
    {
    }

    /// <summary>Creates the transport with an explicit write mode (the loopback tests run both).</summary>
    internal HandlerTransport(ClientConfig config, WriteMode writeMode)
        : this(config, writeMode, singleUse: false)
    {
    }

    private HandlerTransport(ClientConfig config, WriteMode writeMode, bool singleUse)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        _connectTimeout = HandlerFactory.Duration(config.ConnectTimeout);
        _readTimeout = HandlerFactory.Duration(config.ReadTimeout);
        _userAgent = UserAgent(config.UserAgent);
        _maxResponseBytes = config.MaxResponseBytes;
        _permits = new ConnectionPermits(config.MaxConnections);
        _singleUse = singleUse;
        _reads = NewClient(singleUse ? HandlerFactory.CreateFresh(config) : HandlerFactory.CreateShared(config));
        _writes = singleUse || writeMode == WriteMode.Pooled
            ? _reads
            : NewClient(HandlerFactory.CreateFresh(config));
    }

    /// <summary>
    /// A transport for one request on a new connection (the script-master GET, contract §8.1: a single attempt); it
    /// closes itself once that request is done, and refuses another as closed.
    /// </summary>
    public static HandlerTransport ForSingleDownload(ClientConfig config) =>
        new(config, WriteMode.FreshConnection, singleUse: true);

    /// <summary>
    /// The <c>User-Agent</c> sent: the configured text with the SDK token <c>tradesmart-dotnet/&lt;version&gt;</c>
    /// appended after a space unless it already holds it (contract §3.1; as Python's <c>header_user_agent</c>).
    /// </summary>
    public static string UserAgent(string configured)
    {
        const string SdkToken = "tradesmart-dotnet/" + SdkVersion.Version;
        ArgumentNullException.ThrowIfNull(configured);
        return configured.Contains(SdkToken, StringComparison.Ordinal)
            ? configured
            : (configured + " " + SdkToken).Trim();
    }

    /// <summary>
    /// Test seam: runs on the sending thread right after a connection permit is taken, before anything else. A test
    /// cancels the caller's token here to reproduce a cancellation that lands as a permit frees (the permit wait can
    /// return a permit to a waiter whose token was cancelled at that moment). <see langword="null"/> outside tests.
    /// </summary>
    internal Action? PermitTaken { get; init; }

    /// <summary>
    /// Test seam: runs on the sending thread once the closed check passed and the request is built, right before the call
    /// waits for a connection permit (a test disposes the transport from here on, to reach the closed check after the
    /// wait). <see langword="null"/> outside tests.
    /// </summary>
    internal Action? PermitWaitStarting { get; init; }

    /// <summary>
    /// Test seam: runs on the receiving thread after each part of a response body is read, before the wait for the next
    /// part (a test cancels the caller's token here to cancel during an idle body read). <see langword="null"/> outside
    /// tests.
    /// </summary>
    internal Action? BodyPartRead { get; set; }

    /// <summary>The pool-wait timeout (§3.3): the connect timeout for a state-changing call, else the read timeout.</summary>
    internal TimeSpan PoolWait(bool stateChanging) => stateChanging ? _connectTimeout : _readTimeout;

    /// <inheritdoc/>
    public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        Open();
        try
        {
            using HttpRequestMessage message = BuildMessage(request, options.StateChanging, out WriteOnceContent? body);
            PermitWaitStarting?.Invoke();
            using ConnectionPermits.Permit permit = _permits.Acquire(PoolWait(options.StateChanging), cancellationToken);
            PermitTaken?.Invoke();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            EnsureOpenAfterPermit(); // a Dispose during the permit wait: nothing is sent
            cancellationToken.ThrowIfCancellationRequested(); // a cancellation that won the permit race: nothing is sent
            options.OnSent();
            try
            {
                deadline.CancelAfter(_readTimeout);
                return Receive(message, options, deadline);
            }
            catch (Exception error)
            {
                throw Failure(error, body, deadline, cancellationToken);
            }
        }
        finally
        {
            CloseIfSingleUse();
        }
    }

    /// <inheritdoc/>
    public async Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        Open();
        try
        {
            using HttpRequestMessage message = BuildMessage(request, options.StateChanging, out WriteOnceContent? body);
            PermitWaitStarting?.Invoke();
            using ConnectionPermits.Permit permit = await _permits
                .AcquireAsync(PoolWait(options.StateChanging), cancellationToken)
                .ConfigureAwait(false);
            PermitTaken?.Invoke();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            EnsureOpenAfterPermit(); // a Dispose during the permit wait: nothing is sent
            cancellationToken.ThrowIfCancellationRequested(); // a cancellation that won the permit race: nothing is sent
            options.OnSent();
            try
            {
                deadline.CancelAfter(_readTimeout);
                return await ReceiveAsync(message, options, deadline).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                throw Failure(error, body, deadline, cancellationToken);
            }
        }
        finally
        {
            CloseIfSingleUse();
        }
    }

    /// <summary>Closes the transport: later sends are refused; a send in flight fails. Idempotent.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _reads.Dispose();
        if (!ReferenceEquals(_writes, _reads))
        {
            _writes.Dispose();
        }
    }

    private static HttpClient NewClient(SocketsHttpHandler handler) =>
        new(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

    /// <summary>The response headers and content headers, as sent (not parsed or validated).</summary>
    private static Dictionary<string, IReadOnlyList<string>> Headers(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (HttpHeaders group in (HttpHeaders[])[response.Headers, response.Content.Headers])
        {
            foreach ((string name, HeaderStringValues values) in group.NonValidated)
            {
                headers[name] = headers.TryGetValue(name, out IReadOnlyList<string>? earlier)
                    ? [.. earlier, .. values]
                    : [.. values];
            }
        }

        return headers;
    }

    /// <summary>
    /// The exception for a failure after handing over: the caller's cancellation passes through as
    /// <see cref="OperationCanceledException"/> on the caller's token; the SDK's deadline is a read timeout; anything else
    /// is classified (<see cref="FailureKinds"/>).
    /// </summary>
    private static Exception Failure(
        Exception error,
        WriteOnceContent? body,
        CancellationTokenSource deadline,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new OperationCanceledException(cancellationToken);
        }

        if (error is ResponseTooLargeException tooLarge)
        {
            return TransportFailure.TooLarge(tooLarge.Limit);
        }

        bool taken = body?.Taken == true;
        return deadline.IsCancellationRequested
            ? TransportFailure.Of(new TimeoutException(), FailureKinds.Phase.Sent, taken)
            : TransportFailure.Of(error, FailureKinds.Phase.Sent, taken);
    }

    /// <summary>The endpoint a REST URL names (<c>{base}/{Endpoint}</c>, §3.1), for build-error messages.</summary>
    private static string EndpointOf(Uri uri)
    {
        string path = uri.AbsolutePath;
        return path[(path.LastIndexOf('/') + 1)..];
    }

    /// <summary>Whether <paramref name="name"/> is an HTTP token (RFC 9110 <c>tchar</c>s).</summary>
    private static bool IsToken(string name) =>
        name.Length > 0 && name.All(c => c < 0x7F && (char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)));

    /// <summary>Whether <paramref name="value"/> can be sent as a header value: printable ASCII or tab only.</summary>
    private static bool IsSendable(string value) => value.All(c => c == '\t' || (c >= ' ' && c <= '~'));

    private HttpClient Client(SendOptions options) => options.StateChanging ? _writes : _reads;

    /// <summary>
    /// The response, blocking: the headers by the deadline already running, then the body into one
    /// <see cref="BodyBuffer"/>, refused past <c>max_response_bytes</c> while it is read. With
    /// <see cref="SendOptions.IdleBodyTimeout"/> each part of the body must come within <c>read_timeout</c> of the
    /// previous one (the deadline moves on with every part); otherwise the one deadline covers the whole body. A blocking
    /// read of the body watches no token, so the deadline (or the caller's cancellation, linked to it) aborts it by
    /// disposing the response, which closes the connection.
    /// </summary>
    private RawResponse Receive(HttpRequestMessage message, SendOptions options, CancellationTokenSource deadline)
    {
        using HttpResponseMessage response = Client(options).Send(
            message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        using CancellationTokenRegistration abort =
            deadline.Token.Register(static state => ((HttpResponseMessage)state!).Dispose(), response);
        var body = new BodyBuffer(_maxResponseBytes, response.Content.Headers.ContentLength);
        using Stream stream = response.Content.ReadAsStream(deadline.Token);
        while (true)
        {
            if (options.IdleBodyTimeout)
            {
                deadline.CancelAfter(_readTimeout);
            }

            int read = stream.Read(body.Free.Span);
            deadline.Token.ThrowIfCancellationRequested();
            if (read == 0)
            {
                break;
            }

            body.Advance(read);
            BodyPartRead?.Invoke();
        }

        // The body is complete: stop the deadline, so it cannot dispose the response while its headers are copied.
        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
        deadline.Token.ThrowIfCancellationRequested();
        return RawResponse.FromWire((int)response.StatusCode, Headers(response), body.Bytes);
    }

    /// <summary>The async form of <see cref="Receive"/>: each read watches the deadline itself.</summary>
    private async Task<RawResponse> ReceiveAsync(HttpRequestMessage message, SendOptions options, CancellationTokenSource deadline)
    {
        using HttpResponseMessage response = await Client(options)
            .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        var body = new BodyBuffer(_maxResponseBytes, response.Content.Headers.ContentLength);
        Stream stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            while (true)
            {
                if (options.IdleBodyTimeout)
                {
                    deadline.CancelAfter(_readTimeout);
                }

                int read = await stream.ReadAsync(body.Free, deadline.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                body.Advance(read);
                BodyPartRead?.Invoke();
            }

            deadline.CancelAfter(Timeout.InfiniteTimeSpan); // the body is complete
            return RawResponse.FromWire((int)response.StatusCode, Headers(response), body.Bytes);
        }
    }

    /// <summary>
    /// The request in full, before anything is sent (§5.2): HTTP/1.1 exactly, no <c>Expect: 100-continue</c>, the body
    /// of a state-changing call write-once, every header checked.
    /// </summary>
    internal HttpRequestMessage BuildMessage(PreparedRequest request, bool stateChanging, out WriteOnceContent? once)
    {
        once = null;
        if (stateChanging && request.Body is null)
        {
            throw new ArgumentException("a state-changing request always has a body", nameof(request));
        }

        HttpContent? content = request.Body switch
        {
            null => null,
            _ when stateChanging => once = new WriteOnceContent(request.Body),
            _ => new ByteArrayContent(request.Body),
        };
        var message = new HttpRequestMessage(request.Method, request.Uri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = content,
        };
        message.Headers.ExpectContinue = false;
        foreach ((string name, string value) in request.Headers)
        {
            if (name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
            {
                continue; // the transport's own, below
            }

            string? problem = !IsToken(name) ? "a header name is not a token"
                : ReservedHeaders.Contains(name) ? "header " + name + " is set by the transport"
                : !IsSendable(value) ? "a header value is not printable ASCII"
                : null;
            if (problem is null
                && !message.Headers.TryAddWithoutValidation(name, value)
                && content?.Headers.TryAddWithoutValidation(name, value) != true)
            {
                problem = "header " + name + " cannot be sent";
            }

            if (problem is not null)
            {
                message.Dispose();
                throw new ConfigurationException(
                    EndpointOf(request.Uri) + ": the request could not be built (" + problem
                    + "); check the access token and user_agent; nothing was sent");
            }
        }

        message.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        return message;
    }

    /// <summary>Refuses a closed transport, and a single-use one that was used.</summary>
    private void Open()
    {
        if (Volatile.Read(ref _closed) != 0 || (_singleUse && Interlocked.Exchange(ref _used, 1) != 0))
        {
            throw new ConfigurationException(ClosedMessage);
        }
    }

    /// <summary>
    /// The closed check again once the permit is held and before <see cref="SendOptions.OnSent"/>: a
    /// <see cref="Dispose"/> while the call waited for its permit refuses it as closed with nothing sent (rather than
    /// handing it to the disposed client, which would read as an unknown outcome).
    /// </summary>
    private void EnsureOpenAfterPermit()
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            throw new ConfigurationException(ClosedMessage);
        }
    }

    private void CloseIfSingleUse()
    {
        if (_singleUse)
        {
            Dispose();
        }
    }
}

using System.Text;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>One scripted answer of an <see cref="InMemoryTransport"/>.</summary>
/// <param name="Status">The HTTP status of a response.</param>
/// <param name="Body">The response body.</param>
/// <param name="Failure">A failure kind of <c>transport_failures.json</c> instead of a response, or <see langword="null"/>.</param>
/// <param name="Headers">Response headers, or <see langword="null"/>.</param>
internal sealed record ScriptedReply(int Status, string Body, string? Failure, IReadOnlyDictionary<string, string>? Headers)
{
    /// <summary>A 200 response with <paramref name="body"/>.</summary>
    public static ScriptedReply Ok(string body) => new(200, body, null, null);

    /// <summary>A response with <paramref name="status"/> and <paramref name="body"/>.</summary>
    public static ScriptedReply Of(int status, string body) => new(status, body, null, null);

    /// <summary>A failure of the vector's <paramref name="kind"/> (<c>keyboard_interrupt</c>: waits for the caller's cancellation).</summary>
    public static ScriptedReply Failing(string kind) => new(0, "", kind, null);

    /// <summary>A response with <paramref name="status"/>, a binary <paramref name="body"/> (a zip) and <paramref name="headers"/>.</summary>
    public static ScriptedReply Binary(int status, byte[] body, IReadOnlyDictionary<string, string>? headers = null) =>
        new(status, "", null, headers) { Bytes = body };

    /// <summary>The body as bytes, sent instead of <see cref="Body"/> when set.</summary>
    public byte[]? Bytes { get; init; }
}

/// <summary>
/// An <see cref="ITransport"/> that answers from a script, for the conformance vectors and the client tests (design
/// §7.5). It keeps the transport rules: it counts every request handed to it (as the vectors do, a pool timeout
/// included), runs <see cref="SendOptions.OnSent"/> exactly when the production transport would (not before a pool
/// timeout), raises the failure kinds through <see cref="TransportFailure.Of"/> with the .NET exceptions the production
/// transport sees for them, and passes the caller's cancellation through.
/// </summary>
/// <remarks>
/// The vectors' <c>write_timeout</c> is the production transport's read deadline (it covers sending too), so it raises
/// the same <see cref="TimeoutException"/> as <c>read_timeout</c>. <c>keyboard_interrupt</c> hangs until the caller's
/// token is cancelled (a test cancels it from <see cref="AfterSent"/>).
/// </remarks>
internal sealed class InMemoryTransport : ITransport
{
    private readonly Lock _gate = new();
    private readonly Queue<ScriptedReply> _replies = new();
    private readonly List<PreparedRequest> _requests = [];
    private int _closed;

    /// <summary>Runs right after <see cref="SendOptions.OnSent"/> (on the sending thread), or <see langword="null"/>.</summary>
    public Action? AfterSent { get; set; }

    /// <summary>Every request handed to the transport, in order.</summary>
    public IReadOnlyList<PreparedRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>How many requests were handed to the transport.</summary>
    public int Count => Requests.Count;

    /// <summary>Whether <see cref="Dispose"/> ran.</summary>
    public bool IsDisposed => Volatile.Read(ref _closed) != 0;

    /// <summary>Queues <paramref name="reply"/> for the next request.</summary>
    public InMemoryTransport Reply(ScriptedReply reply)
    {
        lock (_gate)
        {
            _replies.Enqueue(reply);
        }

        return this;
    }

    /// <summary>Queues <paramref name="count"/> copies of <paramref name="reply"/>.</summary>
    public InMemoryTransport Reply(ScriptedReply reply, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Reply(reply);
        }

        return this;
    }

    /// <summary>Forgets the requests seen so far (the replies still queued stay).</summary>
    public void ClearRequests()
    {
        lock (_gate)
        {
            _requests.Clear();
        }
    }

    public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
    {
        ScriptedReply reply = Take(request, options, cancellationToken);
        if (reply.Failure == "keyboard_interrupt")
        {
            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            throw new OperationCanceledException(cancellationToken);
        }

        return Answer(reply);
    }

    public async Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
    {
        // Genuinely asynchronous, without capturing the caller's context (as the production transport).
        await Task.Delay(1, CancellationToken.None).ConfigureAwait(false);
        ScriptedReply reply = Take(request, options, cancellationToken);
        if (reply.Failure == "keyboard_interrupt")
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The caller's cancellation, as below.
            }

            throw new OperationCanceledException(cancellationToken);
        }

        return Answer(reply);
    }

    public void Dispose() => Interlocked.Exchange(ref _closed, 1);

    private static RawResponse Answer(ScriptedReply reply)
    {
        var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in reply.Headers ?? new Dictionary<string, string>())
        {
            headers[name] = [value];
        }

        return reply.Bytes is { } bytes
            ? RawResponse.FromWire(reply.Status, headers, bytes)
            : new RawResponse(reply.Status, headers, reply.Body);
    }

    private static Exception FailureOf(string kind) => kind switch
    {
        "connect_error" => new HttpRequestException(HttpRequestError.ConnectionError),
        "connect_timeout" => new OperationCanceledException("connect", new TimeoutException()),
        "read_timeout" or "write_timeout" => new TimeoutException(),
        "connection_reset" => new HttpRequestException(HttpRequestError.ResponseEnded),
        "remote_protocol_error" => new HttpRequestException(HttpRequestError.InvalidResponse),
        "decoding_error" => new DecoderFallbackException(),
        "hook_exception" => new InvalidOperationException("synthetic hook failure"),
        "hook_sdk_error" => new ServerException("Limits failed: HTTP 500", "Limits", 500, null, null, null),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown failure kind"),
    };

    private ScriptedReply Take(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
    {
        if (IsDisposed)
        {
            throw new ConfigurationException("client is closed; create a new client");
        }

        ScriptedReply reply;
        lock (_gate)
        {
            _requests.Add(request);
            reply = _replies.Count > 0
                ? _replies.Dequeue()
                : throw new InvalidOperationException("no reply scripted for request " + _requests.Count);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (reply.Failure == "pool_timeout")
        {
            throw TransportFailure.Of(new TimeoutException(), FailureKinds.Phase.Pool);
        }

        options.OnSent();
        AfterSent?.Invoke();
        if (reply.Failure is { } kind && kind != "keyboard_interrupt")
        {
            throw TransportFailure.Of(FailureOf(kind), FailureKinds.Phase.Sent);
        }

        return reply;
    }
}

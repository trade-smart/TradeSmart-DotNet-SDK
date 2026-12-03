namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// What one attempt of a call failed with, as far as the retry decision (contract §5.1) and the send-time mapping
/// (§5.2) are concerned. The members are exactly the failure kinds of <c>transport_failures.json</c> and the error
/// types of <c>retry_schedule.json</c>; the classification of a .NET exception into a kind belongs to the transport
/// (<c>FailureKinds</c>).
/// </summary>
internal enum FailureKind
{
    /// <summary>Connect refused, DNS or TLS before sending (<c>connect_error</c>): nothing reached the server.</summary>
    ConnectError,

    /// <summary>The connect timed out (<c>connect_timeout</c>): nothing reached the server.</summary>
    ConnectTimeout,

    /// <summary>No connection became free in time (<c>pool_timeout</c>): nothing was sent.</summary>
    PoolTimeout,

    /// <summary>The response did not arrive in time (<c>read_timeout</c>): the request may have been executed.</summary>
    ReadTimeout,

    /// <summary>The request could not be written in time (<c>write_timeout</c>): it may have been executed.</summary>
    WriteTimeout,

    /// <summary>The connection was reset (<c>connection_reset</c>): the request may have been executed.</summary>
    ConnectionReset,

    /// <summary>The server broke the HTTP protocol (<c>remote_protocol_error</c>): it may have been executed.</summary>
    RemoteProtocolError,

    /// <summary>The response body could not be decoded (<c>decoding_error</c>): the request may have been executed.</summary>
    DecodingError,

    /// <summary>
    /// A non-SDK exception from the caller's own HTTP hook or handler (<c>hook_exception</c>): deterministic, never
    /// retried.
    /// </summary>
    HookException,

    /// <summary>An SDK exception from the caller's own hook or handler (<c>hook_sdk_error</c>): never retried.</summary>
    HookSdkError,

    /// <summary>
    /// The caller's cancellation (the vectors' <c>keyboard_interrupt</c>, which .NET maps to the
    /// <see cref="System.Threading.CancellationToken"/>): passes through, never retried.
    /// </summary>
    Cancelled,

    /// <summary>A <c>NetworkException</c> (<c>NetworkError</c>) not classified more precisely: retried on a read.</summary>
    Network,

    /// <summary>A <c>RequestTimeoutException</c> (<c>RequestTimeoutError</c>) not classified more precisely: retried on a read.</summary>
    RequestTimeout,

    /// <summary>
    /// A server HTTP 429 <c>RateLimitException</c> (<c>RateLimitError</c>): retried on a read. The client-side limiter's
    /// refusal is never a failure kind: it is thrown before the attempt and not retried (§3.4).
    /// </summary>
    RateLimit,

    /// <summary>A <c>ServerException</c> (<c>ServerError</c>) from the response: retried on a read.</summary>
    Server,

    /// <summary>Any other <c>ApiException</c> (<c>APIError</c>): never retried.</summary>
    Api,

    /// <summary>An <c>AuthenticationException</c> (<c>AuthenticationError</c>): never retried.</summary>
    Authentication,

    /// <summary>A <c>NotFoundException</c> (<c>NotFoundError</c>): never retried.</summary>
    NotFound,

    /// <summary>A <c>ResponseParseException</c> (<c>ResponseParseError</c>): never retried.</summary>
    ResponseParse,
}

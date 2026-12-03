using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Errors;
using TlsAuthenticationException = System.Security.Authentication.AuthenticationException;

namespace TradeSmartOnline.Sdk.Core.Transport;

/*
 * .NET exception and phase -> failure kind (contract §5.1, §5.2; vector transport_failures.json, whose failure words
 * are FailureKinds.Word). The exception is what HttpClient.Send / SendAsync throws through the SDK's handler
 * (SocketsHttpHandler, HTTP/1.1 exactly, no redirects), or the SDK's own wait. Rows are tried in this order; the
 * first match wins. "Sent?" is whether the request may have reached the server once it was handed to the handler.
 * Measured on .NET 10 and 11 over loopback (HandlerTransportTests); the HttpRequestError of each case is in brackets.
 *
 *  # | Exception                                                       | Phase | Kind                  | Sent?
 * ---+-----------------------------------------------------------------+-------+-----------------------+------
 *  1 | TimeoutException: the SDK's own wait for a connection permit    | Pool  | pool_timeout          | no
 *  2 | TimeoutException: the SDK's own read deadline (the transport    | other | read_timeout          | maybe
 *    | passes one in place of the handler's cancellation; it covers    |       |                       |
 *    | sending, the headers and the body, so a write timeout is one)   |       |                       |
 *  3 | OperationCanceledException whose inner exception is a           | other | connect_timeout       | no
 *    | TimeoutException: the handler's ConnectTimeout (HttpClient's    |       |                       |
 *    | own Timeout is infinite, so it is the only such timeout)        |       |                       |
 *  4 | any other OperationCanceledException: the caller's cancellation | any   | keyboard_interrupt    | -
 *    | (the transport checks the caller's token and the deadline       |       | (Cancelled)           |
 *    | first, and rethrows the caller's own cancellation itself)       |       |                       |
 *  5 | TradeSmartException (none expected: .NET has no injected        | any   | hook_sdk_error        | maybe
 *    | handler or hook, contract §2.2)                                 |       |                       |
 *  6 | HttpRequestException [NameResolutionError, ConnectionError      | any   | connect_error         | no
 *    | (refused: SocketException ConnectionRefused), SecureConnection- |       |                       |
 *    | Error (TLS handshake: AuthenticationException), ProxyTunnel-    |       |                       |
 *    | Error]: raised only while opening a connection                  |       |                       |
 *  7 | HttpRequestException [InvalidResponse (bad status line),        | any   | remote_protocol_error | maybe
 *    | HttpProtocolError, ConfigurationLimitExceeded]                  |       |                       |
 *  8 | HttpRequestException [ResponseEnded] (closed without an answer, | any   | connection_reset      | maybe
 *    | or a body shorter than its Content-Length)                      |       |                       |
 *  9 | HttpRequestException [Unknown and the rest]: by its cause chain | any   | rows 11-15, else      | maybe
 *    | (rows 11-15; a refusing SocketException or an                   |       | network (no cause) or |
 *    | AuthenticationException there is after the connection was up:  |       | hook_exception (a     |
 *    | connection_reset / network, never connect_error)                |       | non-I/O cause, e.g.   |
 *    |                                                                 |       | the write-once body's |
 *    |                                                                 |       | InvalidOperationExc.) |
 * 10 | SocketException ConnectionRefused, HostNotFound, HostUnreachable,| any  | connect_error         | no
 *    | NetworkUnreachable, NetworkDown, AddressNotAvailable, TryAgain, |       |                       |
 *    | NoData (only as the outermost exception)                        |       |                       |
 * 11 | HttpIOException: by its HttpRequestError (InvalidResponse,      | any   | remote_protocol_error | maybe
 *    | HttpProtocolError, ConfigurationLimitExceeded; else)            |       | / connection_reset    |
 * 12 | SocketException (other codes: ConnectionReset, ...); IOException| any   | connection_reset      | maybe
 *    | ("Unable to read data from the transport connection")           |       |                       |
 * 13 | AuthenticationException (TLS) as the outermost exception        | any   | connect_error         | no
 * 14 | DecoderFallbackException (none expected: the SDK decodes with   | any   | decoding_error        | maybe
 *    | replacement and turns decompression off)                        |       |                       |
 * 15 | any other exception (ObjectDisposedException after Dispose, the | any   | hook_exception        | maybe
 *    | write-once body's InvalidOperationException, ...): contract     |       |                       |
 *    | §5.2 "any other exception while sending"                        |       |                       |
 *  - | (no separate .NET exception: the read deadline covers sending)  |       | write_timeout (kept for the vector)
 *
 * Why rows 3, 6, 10 and 13 prove nothing was sent: SocketsHttpHandler writes no request byte before the TCP connect,
 * a proxy tunnel and the TLS handshake have finished (HTTP/1.1, no 0-RTT), and raises these only from those steps.
 * One more guard makes this hold even if a future runtime re-sends a request on its own (a first attempt went out,
 * then the re-send's connect failed): state-changing calls send their body through WriteOnceContent, and a "nothing
 * sent" kind after that body was taken becomes network (maybe sent) in TransportFailure.Of. Everything that cannot be
 * told apart gets the safer outcome: OrderStatusUnknownException for a state-changing call. Phases Connect and Sent
 * classify identically (the handler does not report its progress per request; the exception decides).
 */

/// <summary>
/// The transport's failure kinds: which .NET exception means what (the table at the top of this file), the vector's
/// word for each kind, and the SDK exception each kind becomes (contract §5.1, §5.2; <c>transport_failures.json</c>).
/// </summary>
internal static class FailureKinds
{
    /// <summary>How many causes a chain search follows.</summary>
    private const int MaxCauses = 32;

    /// <summary>Where the transport was when the failure was seen.</summary>
    public enum Phase
    {
        /// <summary>Waiting for a connection permit: nothing was handed to the handler.</summary>
        Pool,

        /// <summary>Handed over and known to be connecting (classified like <see cref="Sent"/>).</summary>
        Connect,

        /// <summary>Handed to the handler: the exception decides whether anything may have been sent.</summary>
        Sent,
    }

    /// <summary>Classifies <paramref name="error"/> seen in <paramref name="phase"/> by the table at the top of this file.</summary>
    public static FailureKind Classify(Exception error, Phase phase)
    {
        ArgumentNullException.ThrowIfNull(error);
        switch (error)
        {
            case TimeoutException:
                return phase == Phase.Pool ? FailureKind.PoolTimeout : FailureKind.ReadTimeout; // rows 1, 2
            case OperationCanceledException:
                return error.InnerException is TimeoutException && phase != Phase.Pool
                    ? FailureKind.ConnectTimeout // row 3
                    : FailureKind.Cancelled; // row 4
            case TradeSmartException:
                return FailureKind.HookSdkError; // row 5
            case HttpRequestException http:
                return http.HttpRequestError switch
                {
                    HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                        or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError =>
                        FailureKind.ConnectError, // row 6
                    HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError
                        or HttpRequestError.ConfigurationLimitExceeded => FailureKind.RemoteProtocolError, // row 7
                    HttpRequestError.ResponseEnded => FailureKind.ConnectionReset, // row 8
                    _ => http.InnerException is null ? FailureKind.Network : ByCause(http.InnerException), // row 9
                };
            case SocketException socket when IsRefusal(socket.SocketErrorCode):
                return FailureKind.ConnectError; // row 10
            case TlsAuthenticationException:
                return FailureKind.ConnectError; // row 13
            default:
                return ByCause(error); // rows 11, 12, 14, 15
        }
    }

    /// <summary>
    /// The SDK exception for a failure of <paramref name="kind"/> (contract §5.1, §5.2; <c>transport_failures.json</c>).
    /// Messages name the endpoint and the underlying type (or the kind's word) only; nothing is chained (§4.1, §13). An
    /// SDK exception raised while sending is passed through on a read by <see cref="TransportFailure.ToException"/>,
    /// not here.
    /// </summary>
    /// <param name="kind">What went wrong; a transport kind (the error kinds and <see cref="FailureKind.Cancelled"/> are refused).</param>
    /// <param name="stateChanging">Whether the call is state-changing.</param>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    /// <param name="typeName">The underlying exception's type name; <see langword="null"/> uses the kind's word.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a transport failure.</exception>
    public static TradeSmartException ToException(FailureKind kind, bool stateChanging, string endpoint, string? typeName = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string name = typeName ?? Word(kind);
        string hint = SuccessWords.CheckHint(endpoint);
        return kind switch
        {
            FailureKind.PoolTimeout =>
                new RequestTimeoutException(endpoint + ": timed out waiting for a free connection; nothing was sent"),
            FailureKind.ConnectTimeout => new RequestTimeoutException(endpoint + ": connect timed out"),
            FailureKind.ConnectError => new NetworkException(endpoint + ": could not connect (" + name + ")"),
            FailureKind.HookException or FailureKind.HookSdkError => stateChanging
                ? new OrderStatusUnknownException(endpoint, name + " during the request; check " + hint + " before retrying")
                : new NetworkException(endpoint + ": unexpected error (" + name + ")"),
            FailureKind.ReadTimeout or FailureKind.WriteTimeout or FailureKind.RequestTimeout => stateChanging
                ? UnknownAfterSend(endpoint, name, hint)
                : new RequestTimeoutException(endpoint + ": request timed out"),
            FailureKind.ConnectionReset or FailureKind.RemoteProtocolError or FailureKind.DecodingError
                or FailureKind.Network => stateChanging
                ? UnknownAfterSend(endpoint, name, hint)
                : new NetworkException(endpoint + ": network error (" + name + ")"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a transport failure kind"),
        };
    }

    /// <summary>
    /// The SDK exception for a response body longer than <c>max_response_bytes</c>: the setting and its value, never
    /// the body. A state-changing call's outcome is unknown (it may have been executed); a read is a network error that
    /// is not retried.
    /// </summary>
    /// <param name="stateChanging">Whether the call is state-changing.</param>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    /// <param name="limit">The <c>max_response_bytes</c> that was passed.</param>
    public static TradeSmartException TooLarge(bool stateChanging, string endpoint, int limit)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string what = "the response body exceeded max_response_bytes ("
            + limit.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes)";
        return stateChanging
            ? new OrderStatusUnknownException(
                endpoint,
                what + " after the request may have been sent; check " + SuccessWords.CheckHint(endpoint) + " before retrying")
            : new NetworkException(endpoint + ": " + what + "; not retried");
    }

    /// <summary>Whether <paramref name="kind"/> proves that nothing reached the server (definitive for an order, §5.2).</summary>
    public static bool ProvesNotSent(FailureKind kind) =>
        kind is FailureKind.PoolTimeout or FailureKind.ConnectError or FailureKind.ConnectTimeout;

    /// <summary>
    /// The vector's word for <paramref name="kind"/> (<c>transport_failures.json</c>, <c>retry_schedule.json</c>):
    /// <c>connect_error</c>, ..., <c>keyboard_interrupt</c> for <see cref="FailureKind.Cancelled"/>.
    /// </summary>
    public static string Word(FailureKind kind) => kind switch
    {
        FailureKind.ConnectError => "connect_error",
        FailureKind.ConnectTimeout => "connect_timeout",
        FailureKind.PoolTimeout => "pool_timeout",
        FailureKind.ReadTimeout => "read_timeout",
        FailureKind.WriteTimeout => "write_timeout",
        FailureKind.ConnectionReset => "connection_reset",
        FailureKind.RemoteProtocolError => "remote_protocol_error",
        FailureKind.DecodingError => "decoding_error",
        FailureKind.HookException => "hook_exception",
        FailureKind.HookSdkError => "hook_sdk_error",
        FailureKind.Cancelled => "keyboard_interrupt",
        FailureKind.Network => "network",
        FailureKind.RequestTimeout => "request_timeout",
        FailureKind.RateLimit => "rate_limit",
        FailureKind.Server => "server",
        FailureKind.Api => "api",
        FailureKind.Authentication => "authentication",
        FailureKind.NotFound => "not_found",
        FailureKind.ResponseParse => "response_parse",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown failure kind"),
    };

    /// <summary>The simple type name of the innermost exception of <paramref name="error"/>'s chain; never a message.</summary>
    public static string TypeName(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Exception current = error;
        for (int i = 0; i < MaxCauses && current.InnerException is { } inner; i++)
        {
            current = inner;
        }

        return current.GetType().Name;
    }

    /// <summary>Rows 11, 12, 14 and 15: the first exception of the chain from <paramref name="error"/> that tells.</summary>
    private static FailureKind ByCause(Exception error)
    {
        Exception? current = error;
        for (int i = 0; current is not null && i < MaxCauses; i++, current = current.InnerException)
        {
            switch (current)
            {
                case HttpIOException io:
                    return io.HttpRequestError is HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError
                        or HttpRequestError.ConfigurationLimitExceeded
                        ? FailureKind.RemoteProtocolError
                        : FailureKind.ConnectionReset; // row 11
                case SocketException or IOException:
                    return FailureKind.ConnectionReset; // row 12
                case DecoderFallbackException:
                    return FailureKind.DecodingError; // row 14
                case TlsAuthenticationException:
                    return FailureKind.Network; // TLS after the connection was up (row 9): maybe sent
                default:
                    if (current.InnerException is null || current is not (HttpRequestException or AggregateException))
                    {
                        return FailureKind.HookException; // row 15
                    }

                    break;
            }
        }

        return FailureKind.HookException;
    }

    private static bool IsRefusal(SocketError code) => code is SocketError.ConnectionRefused or SocketError.HostNotFound
        or SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.NetworkDown
        or SocketError.AddressNotAvailable or SocketError.TryAgain or SocketError.NoData;

    private static OrderStatusUnknownException UnknownAfterSend(string endpoint, string name, string hint) =>
        new(endpoint, name + " after the request may have been sent; check " + hint + " before retrying");
}

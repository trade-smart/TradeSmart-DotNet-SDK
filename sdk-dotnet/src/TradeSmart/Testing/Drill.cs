namespace TradeSmartOnline.Sdk.Testing;

/// <summary>What an armed <see cref="Drill"/> does when its endpoint is next called (contract §16 "REST drills").</summary>
public enum DrillKind
{
    /// <summary><c>Not_Ok</c> with the drill's message as <c>emsg</c>; nothing takes effect.</summary>
    Reject,

    /// <summary>
    /// The call takes effect (an order is placed), then the reply is lost: the offline broker cuts the connection
    /// without answering, so the client cannot tell whether the call reached the server (an order gets
    /// <see cref="Errors.OrderStatusUnknownException"/>; a read is retried).
    /// </summary>
    TimeoutAfterSend,

    /// <summary>
    /// The call is neither recorded nor applied and the connection is cut without an answer (a read gets
    /// <see cref="Errors.NetworkException"/> after its retries; an order, which reached the socket, gets
    /// <see cref="Errors.OrderStatusUnknownException"/> and is never booked).
    /// </summary>
    ConnectError,

    /// <summary>HTTP 429 with a JSON <c>Not_Ok</c> body (assumed shape), and <c>Retry-After</c> when set.</summary>
    RateLimit,

    /// <summary>An HTTP server error: an HTML gateway page by default, or a JSON <c>Not_Ok</c> body.</summary>
    ServerError,

    /// <summary>A reply body that is not JSON.</summary>
    BadBody,

    /// <summary><c>Not_Ok</c> <c>Session Expired :  Invalid Session Key</c> (HTTP 401).</summary>
    SessionExpired,
}

/// <summary>
/// One armed failure for <see cref="OfflineBroker.FailNext"/>; build it with <see cref="Drills"/>. It fires once, on
/// the next call of its endpoint, and no test waits for a real timeout. Immutable.
/// </summary>
public sealed class Drill
{
    internal Drill(DrillKind kind, string message = "", int status = 0, TimeSpan? retryAfter = null, bool json = false)
    {
        Kind = kind;
        Message = message;
        Status = status;
        RetryAfter = retryAfter;
        Json = json;
    }

    /// <summary>What the drill does.</summary>
    public DrillKind Kind { get; }

    /// <summary>The <c>emsg</c> of a <see cref="DrillKind.Reject"/> drill; empty for the others.</summary>
    public string Message { get; }

    /// <summary>The HTTP status of a <see cref="DrillKind.ServerError"/> drill; 0 for the others.</summary>
    public int Status { get; }

    /// <summary>The <c>Retry-After</c> of a <see cref="DrillKind.RateLimit"/> drill, or <see langword="null"/>.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Whether a <see cref="DrillKind.ServerError"/> drill sends a JSON <c>Not_Ok</c> body.</summary>
    public bool Json { get; }

    /// <summary>The drill's kind, never its message.</summary>
    /// <returns>For example <c>Drill(ServerError)</c>.</returns>
    public override string ToString() => "Drill(" + Kind + ")";
}

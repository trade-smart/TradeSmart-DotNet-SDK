namespace TradeSmartOnline.Sdk.Testing;

/// <summary>
/// The failure drills of the offline broker (contract §16 "REST drills"): arm one with
/// <see cref="OfflineBroker.FailNext"/>; it fires once, on the next call of that endpoint.
/// </summary>
public static class Drills
{
    /// <summary>The server answers <c>Not_Ok</c> with <paramref name="message"/> as <c>emsg</c>; nothing takes effect.</summary>
    /// <param name="message">The <c>emsg</c> (empty for <c>Rejected by OfflineBroker</c>).</param>
    /// <returns>The drill.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
    public static Drill Reject(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new Drill(DrillKind.Reject, message);
    }

    /// <summary>The call takes effect (an order IS placed), then the reply is lost (see <see cref="DrillKind.TimeoutAfterSend"/>).</summary>
    /// <returns>The drill.</returns>
    public static Drill TimeoutAfterSend() => new(DrillKind.TimeoutAfterSend);

    /// <summary>Nothing is recorded or applied and no answer comes (see <see cref="DrillKind.ConnectError"/>).</summary>
    /// <returns>The drill.</returns>
    public static Drill ConnectError() => new(DrillKind.ConnectError);

    /// <summary>HTTP 429 with a JSON <c>Not_Ok</c> body (assumed), and a <c>Retry-After</c> header when given.</summary>
    /// <param name="retryAfter">The wait the server asks for, sent in whole seconds (rounded up); not negative.</param>
    /// <returns>The drill.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="retryAfter"/> is negative.</exception>
    public static Drill RateLimit(TimeSpan? retryAfter = null)
    {
        if (retryAfter is { } wait)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.Zero, nameof(retryAfter));
        }

        return new Drill(DrillKind.RateLimit, retryAfter: retryAfter);
    }

    /// <summary>
    /// An HTTP server error with this status. By default the body is an HTML gateway page, as a real gateway 5xx
    /// normally is: on an order the outcome is unknown (<see cref="Errors.OrderStatusUnknownException"/>), on a read a
    /// <see cref="Errors.ServerException"/>. <paramref name="json"/> sends a JSON <c>Not_Ok</c> body instead (assumed
    /// shape): on an order, a definite rejection (<see cref="Errors.OrderRejectedException"/>).
    /// </summary>
    /// <param name="status">The HTTP status, 500 to 599 (503 by default, as the contract's drill).</param>
    /// <param name="json">Whether the body is a JSON <c>Not_Ok</c> instead of an HTML page.</param>
    /// <returns>The drill.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is not 500 to 599.</exception>
    public static Drill ServerError(int status = 503, bool json = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(status, 500);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(status, 599);
        return new Drill(DrillKind.ServerError, status: status, json: json);
    }

    /// <summary>A reply body that is not JSON (an HTML page with HTTP 200).</summary>
    /// <returns>The drill.</returns>
    public static Drill BadBody() => new(DrillKind.BadBody);

    /// <summary><c>Not_Ok</c> <c>Session Expired :  Invalid Session Key</c>: the login is no longer valid.</summary>
    /// <returns>The drill.</returns>
    public static Drill SessionExpired() => new(DrillKind.SessionExpired);
}

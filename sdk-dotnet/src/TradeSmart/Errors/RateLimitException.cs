namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// A server 429 or the client-side rate limiter. <see cref="ApiException.Endpoint"/> is the endpoint name
/// (<c>PlaceOrder</c>) for the client limiter too; the limiter group appears only in the message.
/// </summary>
public class RateLimitException : ApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="httpStatus">The HTTP status, or <see langword="null"/> for the client limiter.</param>
    /// <param name="emsg">The server's <c>emsg</c> as it is, or <see langword="null"/>.</param>
    /// <param name="requestTime">The server's <c>request_time</c>, when present.</param>
    /// <param name="raw">The response body (parsed JSON or text); it is redacted.</param>
    /// <param name="retryAfter">How long to wait before trying again, when known.</param>
    public RateLimitException(
        string message, string endpoint, int? httpStatus, string? emsg, string? requestTime, object? raw, TimeSpan? retryAfter)
        : base(message, endpoint, httpStatus, emsg, requestTime, raw)
    {
        RetryAfter = retryAfter;
    }

    /// <summary>
    /// How long to wait before trying again: a finite numeric <c>Retry-After</c> header of a 429, or the client
    /// limiter's wait; <see langword="null"/> when not known.
    /// </summary>
    public TimeSpan? RetryAfter { get; }
}

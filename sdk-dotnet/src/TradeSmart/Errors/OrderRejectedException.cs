namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// A state-changing call was answered <c>Not_Ok</c> (or <c>Invalid Oi</c> on a GTT or OCO modify or cancel): it was
/// not accepted.
/// </summary>
public class OrderRejectedException : ApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="emsg">The server's <c>emsg</c> as it is, or <see langword="null"/>.</param>
    /// <param name="requestTime">The server's <c>request_time</c>, when present.</param>
    /// <param name="raw">The response body (parsed JSON or text); it is redacted.</param>
    public OrderRejectedException(string message, string endpoint, int? httpStatus, string? emsg, string? requestTime, object? raw)
        : base(message, endpoint, httpStatus, emsg, requestTime, raw)
    {
    }
}

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>HTTP 5xx on a read: the server failed to process the request.</summary>
public class ServerException : ApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="emsg">The server's <c>emsg</c> as it is, or <see langword="null"/>.</param>
    /// <param name="requestTime">The server's <c>request_time</c>, when present.</param>
    /// <param name="raw">The response body (parsed JSON or text); it is redacted.</param>
    public ServerException(string message, string endpoint, int? httpStatus, string? emsg, string? requestTime, object? raw)
        : base(message, endpoint, httpStatus, emsg, requestTime, raw)
    {
    }
}

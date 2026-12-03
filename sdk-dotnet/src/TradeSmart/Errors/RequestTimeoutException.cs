namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// The request timed out. For an order, thrown only for a connect or connection-pool timeout (nothing was sent).
/// </summary>
public class RequestTimeoutException : TransportException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public RequestTimeoutException(string message)
        : base(message)
    {
    }
}

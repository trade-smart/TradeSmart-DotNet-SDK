namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// The connection could not be opened or was lost. For an order, thrown only when the connection never opened.
/// </summary>
public class NetworkException : TransportException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public NetworkException(string message)
        : base(message)
    {
    }
}

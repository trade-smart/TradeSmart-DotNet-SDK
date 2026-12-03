namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// A network-level failure: the base of <see cref="NetworkException"/> and <see cref="RequestTimeoutException"/>. For
/// a state-changing call, one is thrown only when the request provably never reached the server; otherwise the call
/// throws <see cref="OrderStatusUnknownException"/>.
/// </summary>
public class TransportException : TradeSmartException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public TransportException(string message)
        : base(message)
    {
    }
}

using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// The base of every exception the SDK throws (contract §4.1). The message is redacted (contract §13): it never holds
/// a token, a secret key, a checksum or an auth code. No SDK exception carries an inner exception: the underlying error
/// can embed raw values, the unredacted body or the request headers.
/// </summary>
public class TradeSmartException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public TradeSmartException(string message)
        : base(Redactor.Redact(message))
    {
    }
}

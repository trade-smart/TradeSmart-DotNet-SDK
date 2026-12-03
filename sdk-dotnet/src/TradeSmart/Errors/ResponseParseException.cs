using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>The response body of a read is not the expected JSON. Definite for reads only.</summary>
public class ResponseParseException : TradeSmartException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    /// <param name="endpoint">The endpoint name, such as <c>Limits</c>.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="body">The response body; it is redacted and cut to 2000 characters.</param>
    public ResponseParseException(string message, string endpoint, int? httpStatus, string body)
        : base(message)
    {
        Endpoint = endpoint;
        HttpStatus = httpStatus;
        Body = Redactor.Redact(body, Redactor.BodyLimit);
    }

    /// <summary>The endpoint name.</summary>
    public string Endpoint { get; }

    /// <summary>The HTTP status, or <see langword="null"/>.</summary>
    public int? HttpStatus { get; }

    /// <summary>The response body, redacted and at most 2000 characters.</summary>
    public string Body { get; }
}

using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// The API answered with an error: a <c>stat</c> other than the endpoint's success word, or an HTTP error status.
/// Definite: the request was not executed.
/// </summary>
/// <remarks>
/// The message is <c>"&lt;Endpoint&gt; failed: &lt;emsg&gt;"</c>, <c>"&lt;Endpoint&gt; failed (no error message from
/// the server)"</c> or <c>"&lt;Endpoint&gt; failed: HTTP &lt;status&gt;"</c> (contract §4.2).
/// </remarks>
public class ApiException : TradeSmartException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    /// <param name="endpoint">The endpoint name, such as <c>UserDetails</c>.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="emsg">The server's <c>emsg</c> as it is, or <see langword="null"/> when missing or not a string.</param>
    /// <param name="requestTime">The server's <c>request_time</c>, when present.</param>
    /// <param name="raw">
    /// The response body: the parsed JSON object or array, or the text of a body that is not JSON; it is redacted (a
    /// text is also cut to 2000 characters).
    /// </param>
    public ApiException(string message, string endpoint, int? httpStatus, string? emsg, string? requestTime, object? raw)
        : base(message)
    {
        Endpoint = endpoint;
        HttpStatus = httpStatus;
        Emsg = emsg;
        RequestTime = requestTime;
        Raw = raw is string text ? Redactor.Redact(text, Redactor.BodyLimit) : Redactor.RedactValue(raw);
    }

    /// <summary>The endpoint name, such as <c>UserDetails</c>.</summary>
    public string Endpoint { get; }

    /// <summary>The HTTP status, or <see langword="null"/> when there was no response (the client rate limiter).</summary>
    public int? HttpStatus { get; }

    /// <summary>The server's <c>emsg</c> as it is (possibly blank), or <see langword="null"/>.</summary>
    public string? Emsg { get; }

    /// <summary>The server's <c>request_time</c>, or <see langword="null"/>.</summary>
    public string? RequestTime { get; }

    /// <summary>
    /// The response body, redacted: a read-only <see cref="IReadOnlyDictionary{TKey,TValue}"/> of wire key to value
    /// for a JSON object (in wire order; a JSON number is its exact text, a JSON string a <see cref="string"/>,
    /// <c>true</c>/<c>false</c> a <see cref="bool"/>, <c>null</c> a <see langword="null"/>), a read-only
    /// <see cref="IReadOnlyList{T}"/> for a JSON array, a <see cref="string"/> for a body that is not JSON (at most
    /// 2000 characters, or a fixed text for one nested too deeply to show), or <see langword="null"/>.
    /// </summary>
    public object? Raw { get; }
}

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// A response body longer than <c>max_response_bytes</c> (<see cref="BodyBuffer"/>); the transport turns it into
/// <see cref="TransportFailure.TooLarge"/>. Carries the limit, never the body.
/// </summary>
internal sealed class ResponseTooLargeException : Exception
{
    /// <summary>The exception for a body longer than <paramref name="limit"/> bytes.</summary>
    /// <param name="limit">The <c>max_response_bytes</c> that was passed.</param>
    public ResponseTooLargeException(int limit)
        : base("the response body is longer than max_response_bytes")
    {
        Limit = limit;
    }

    /// <summary>The <c>max_response_bytes</c> that was passed.</summary>
    public int Limit { get; }
}

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// An order was refused for its price: the exchange's price band (LPP) or circuit limit (contract §4.2.2). It is an
/// <see cref="OrderRejectedException"/> in every other respect, with the same fields, so code that catches
/// <see cref="OrderRejectedException"/> or <see cref="ApiException"/> still catches every refusal. It is thrown by
/// <c>PlaceOrder</c>, <c>PlaceMultiOrder</c> (through <c>Request</c>), <c>ModifyOrder</c> and <c>ExitSNOOrder</c> when the
/// server's <c>emsg</c> holds a price-band marker; the order is not accepted: re-price it before sending another.
/// </summary>
public class PriceBandException : OrderRejectedException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    /// <param name="endpoint">The endpoint name.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="emsg">The server's <c>emsg</c> as it is, or <see langword="null"/>.</param>
    /// <param name="requestTime">The server's <c>request_time</c>, when present.</param>
    /// <param name="raw">The response body (parsed JSON or text); it is redacted.</param>
    public PriceBandException(string message, string endpoint, int? httpStatus, string? emsg, string? requestTime, object? raw)
        : base(message, endpoint, httpStatus, emsg, requestTime, raw)
    {
    }
}

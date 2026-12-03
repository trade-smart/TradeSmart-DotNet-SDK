using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// A state-changing request may or may not have been executed by the server: the outcome is <b>ambiguous</b>. Check
/// <c>Orders()</c> (or <c>PendingGtts()</c> for a GTT or OCO write) before trying again; the SDK never retries it.
/// </summary>
/// <remarks>
/// The message is <c>"&lt;Endpoint&gt;: order status unknown: &lt;message&gt;"</c>. <see cref="HttpStatus"/> and
/// <see cref="Body"/> (redacted, at most 2000 characters) are set when a response was received;
/// <see cref="SlicedResult"/> when <c>PlaceSlicedOrder</c> threw it.
/// </remarks>
public class OrderStatusUnknownException : TradeSmartException
{
    /// <summary>Creates the exception for a call that got no response.</summary>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    /// <param name="message">What happened; it is redacted.</param>
    public OrderStatusUnknownException(string endpoint, string message)
        : this(endpoint, message, null, null)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    /// <param name="message">What happened; it is redacted.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="body">The response body, when one was received; it is redacted and cut to 2000 characters.</param>
    public OrderStatusUnknownException(string endpoint, string message, int? httpStatus, string? body)
        : this(endpoint, message, httpStatus, body, null)
    {
    }

    /// <summary>Creates the exception <c>PlaceSlicedOrder</c> throws for a slice whose outcome is unknown.</summary>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    /// <param name="message">What happened; it is redacted.</param>
    /// <param name="httpStatus">The HTTP status, when a response was received.</param>
    /// <param name="body">The response body, when one was received; it is redacted and cut to 2000 characters.</param>
    /// <param name="slicedResult">The slices placed before the unknown one, or <see langword="null"/>.</param>
    public OrderStatusUnknownException(
        string endpoint, string message, int? httpStatus, string? body, SlicedOrderResult? slicedResult)
        : base(endpoint + ": order status unknown: " + message)
    {
        Endpoint = endpoint;
        HttpStatus = httpStatus;
        Body = body is null ? null : Redactor.Redact(body, Redactor.BodyLimit);
        SlicedResult = slicedResult;
    }

    /// <summary>The endpoint name, such as <c>PlaceOrder</c>.</summary>
    public string Endpoint { get; }

    /// <summary>The HTTP status, or <see langword="null"/> when no response was received.</summary>
    public int? HttpStatus { get; }

    /// <summary>The response body (redacted, at most 2000 characters), or <see langword="null"/> without one.</summary>
    public string? Body { get; }

    /// <summary>
    /// The partial result when <c>PlaceSlicedOrder</c> threw this exception (contract §5.7): the slices placed before the
    /// one whose outcome is unknown (that slice is in neither <see cref="SlicedOrderResult.OrderIds"/> nor
    /// <see cref="SlicedOrderResult.PlacedQuantity"/>, and is counted in <see cref="SlicedOrderResult.UnsentQuantity"/>);
    /// otherwise <see langword="null"/>.
    /// </summary>
    public SlicedOrderResult? SlicedResult { get; }
}

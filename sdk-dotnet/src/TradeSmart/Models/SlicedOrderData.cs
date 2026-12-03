namespace TradeSmartOnline.Sdk.Models;

/// <summary>
/// The <see cref="Exception.Data"/> keys of an exception that stopped <c>PlaceSlicedOrder</c> part-way without an SDK
/// error (a cancelled <see cref="CancellationToken"/>, for one): the slices placed before it are listed there. Await the
/// task to see them; <c>.Wait()</c> and <c>.Result</c> throw a new exception without them.
/// </summary>
public static class SlicedOrderData
{
    /// <summary>The key of a <see cref="string"/> note: the order ids placed and the unsent quantity.</summary>
    public const string NoteKey = "TradeSmart.Note";

    /// <summary>The key of the partial <see cref="SlicedOrderResult"/>.</summary>
    public const string SlicedResultKey = "TradeSmart.SlicedResult";
}

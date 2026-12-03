using TradeSmartOnline.Sdk.Core.Testing;

namespace TradeSmartOnline.Sdk.Testing;

/// <summary>
/// An order the strategy sent to the offline broker, as the test reads it (contract §16 "Read access"). It is live:
/// every read shows the order as it is now, and its values and its <see cref="History"/> always belong to the same
/// moment. Thread-safe.
/// </summary>
public sealed class OfflineOrder
{
    private volatile Snapshot _snapshot;

    internal OfflineOrder(OrderState state, string placed)
    {
        _snapshot = new Snapshot(state, []);
        Placed = placed;
    }

    /// <summary>The order id (<c>norenordno</c>).</summary>
    public string Id => State.Id;

    /// <summary>The exchange code.</summary>
    public string Exchange => State.Exchange;

    /// <summary>The trading symbol.</summary>
    public string Symbol => State.Symbol;

    /// <summary>The side: <c>B</c> or <c>S</c>.</summary>
    public string Side => State.Side;

    /// <summary>The order quantity.</summary>
    public long Quantity => State.Quantity;

    /// <summary>The limit price, or <see langword="null"/> (a market order).</summary>
    public decimal? Price => State.Price;

    /// <summary>The trigger price, or <see langword="null"/>.</summary>
    public decimal? TriggerPrice => State.TriggerPrice;

    /// <summary>The order type code (<c>LMT</c>, <c>MKT</c>, <c>SL-LMT</c>, <c>SL-MKT</c>).</summary>
    public string OrderType => State.OrderType;

    /// <summary>The product code (<c>C</c>, <c>I</c>, <c>M</c>, <c>H</c>, <c>B</c>, ...).</summary>
    public string Product => State.Product;

    /// <summary>The status: <c>PENDING</c>, <c>OPEN</c>, <c>TRIGGER_PENDING</c>, <c>COMPLETE</c>, <c>CANCELED</c> or <c>REJECTED</c>.</summary>
    public string Status => State.Status;

    /// <summary>The quantity filled so far.</summary>
    public long FilledQuantity => State.FilledQuantity;

    /// <summary>The average fill price, or <see langword="null"/> before the first fill.</summary>
    public decimal? AveragePrice => State.AveragePrice;

    /// <summary>The reject reason, or <see langword="null"/>.</summary>
    public string? RejectReason => State.RejectReason;

    /// <summary>The <c>PlaceOrder</c> payload as received, secrets masked; read-only.</summary>
    public IReadOnlyDictionary<string, object?> Payload => State.Payload;

    /// <summary>The <c>SingleOrdHist</c> rows of the order, newest first; read-only.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> History => _snapshot.History;

    /// <summary>The order's values now.</summary>
    internal OrderState State => _snapshot.State;

    /// <summary>When the order was placed (<c>ordenttm</c>, epoch seconds).</summary>
    internal string Placed { get; }

    /// <summary>The id and status only.</summary>
    /// <returns>For example <c>OfflineOrder(id=26120100000001, status=OPEN)</c>.</returns>
    public override string ToString()
    {
        OrderState state = State;
        return "OfflineOrder(id=" + state.Id + ", status=" + state.Status + ")";
    }

    /// <summary>Applies a change and puts its history row first, as one step (under the broker's lock).</summary>
    internal void Apply(OrderState next, IReadOnlyDictionary<string, object?> row)
    {
        IReadOnlyList<IReadOnlyDictionary<string, object?>> history = _snapshot.History;
        var rows = new List<IReadOnlyDictionary<string, object?>>(history.Count + 1) { row };
        rows.AddRange(history);
        _snapshot = new Snapshot(next, rows.AsReadOnly());
    }

    /// <summary>The order's values and its history rows at one moment, published together.</summary>
    private sealed record Snapshot(OrderState State, IReadOnlyList<IReadOnlyDictionary<string, object?>> History);
}

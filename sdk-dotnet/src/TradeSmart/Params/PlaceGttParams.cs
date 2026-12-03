using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.PlaceGtt</c> (contract §2.8): an alert held on TradeSmart's server that sends the
/// order when the value chosen by <see cref="AlertType"/> crosses <see cref="TriggerValue"/>. A GTT whose condition is
/// already true fires at once and places a real order. Immutable and reusable; a required property left unset is a
/// <c>RequestValidationException</c> on its wire key (<c>missing</c>), and nothing is sent.
/// </summary>
/// <remarks>
/// The checks (nothing is sent when one fails): an <see cref="AlertType"/> that is not an OCO code (use
/// <c>PlaceOco</c>); <see cref="Exchange"/> NSE, NFO, BSE, BFO or MCX; <see cref="Product"/> CNC, NRML or CO;
/// <see cref="TriggerValue"/> a finite number of any sign; <see cref="Tag"/> non-blank; and the
/// <see cref="PlaceOrderParams"/> rules for the quantity, prices, trigger price and disclosed quantity.
/// </remarks>
public sealed record PlaceGttParams
{
    /// <summary>The exchange (wire <c>exch</c>): NSE, NFO, BSE, BFO or MCX. Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>). Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>What the trigger watches (wire <c>ai_t</c>); not an OCO code. Required.</summary>
    public GttAlertType? AlertType { get; init; }

    /// <summary>
    /// The value that fires the GTT (wire <c>d</c>): a finite number of any sign (a percent change can be negative),
    /// sent with its digits. Not <see cref="TriggerPrice"/>. Required.
    /// </summary>
    public PriceInput? TriggerValue { get; init; }

    /// <summary>The quantity (wire <c>qty</c>), at least 1, in trade units (MCX too). Required.</summary>
    public long? Quantity { get; init; }

    /// <summary>Buy or sell (wire <c>trantype</c>). Required.</summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The product (wire <c>prd</c>): CNC, NRML or CO. Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The order type (wire <c>prctyp</c>). Required.</summary>
    public OrderType? OrderType { get; init; }

    /// <summary>
    /// The tag (wire <c>remarks</c>), non-blank. Required: after an <c>OrderStatusUnknownException</c> it is how the GTT
    /// is found in <c>PendingGtts()</c>.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>The order's price (wire <c>prc</c>), as on <see cref="PlaceOrderParams.Price"/>.</summary>
    public PriceInput? Price { get; init; }

    /// <summary>The order's stop-loss trigger price (wire <c>trgprc</c>), for <c>SL-LMT</c> / <c>SL-MKT</c> only.</summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>The order's validity (wire <c>ret</c>), <see cref="Validity.DAY"/> by default.</summary>
    public Validity Validity { get; init; } = Validity.DAY;

    /// <summary>
    /// How long the GTT waits (wire <c>validity</c>), <see cref="GttValidity.GTT"/> by default (until it triggers or is
    /// cancelled, at most 365 days or the contract's expiry); <see cref="GttValidity.DAY"/> ends it with the day.
    /// </summary>
    public GttValidity AlertValidity { get; init; } = GttValidity.GTT;

    /// <summary>The disclosed quantity (wire <c>dscqty</c>, sent only when set), from 0 to <see cref="Quantity"/>.</summary>
    public long? DisclosedQuantity { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>PlaceGttParams { TriggerValue, Price }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(PlaceGttParams),
            (nameof(Exchange), Exchange is not null),
            (nameof(Tradingsymbol), Tradingsymbol is not null),
            (nameof(AlertType), AlertType is not null),
            (nameof(TriggerValue), TriggerValue is not null),
            (nameof(Quantity), Quantity is not null),
            (nameof(TransactionType), TransactionType is not null),
            (nameof(Product), Product is not null),
            (nameof(OrderType), OrderType is not null),
            (nameof(Tag), Tag is not null),
            (nameof(Price), Price is not null),
            (nameof(TriggerPrice), TriggerPrice is not null),
            (nameof(Validity), Validity != Validity.DAY),
            (nameof(AlertValidity), AlertValidity != GttValidity.GTT),
            (nameof(DisclosedQuantity), DisclosedQuantity is not null));
}

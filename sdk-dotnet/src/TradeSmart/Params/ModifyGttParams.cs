using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.ModifyGtt</c> (contract §2.8): the whole GTT again, the unchanged fields included.
/// Immutable and reusable. <see cref="Validity"/> and <see cref="AlertValidity"/> have <b>no defaults</b>: a default
/// could silently turn a <c>DAY</c> GTT (or an <c>EOS</c> / <c>IOC</c> order) back into <c>GTT</c> / <c>DAY</c>. A
/// required property left unset, these two included, is a <c>RequestValidationException</c> on its wire key
/// (<c>missing</c>), and nothing is sent. The checks are those of <see cref="PlaceGttParams"/>; a modify that makes the
/// condition true fires the GTT at once.
/// </summary>
public sealed record ModifyGttParams
{
    /// <summary>The exchange (wire <c>exch</c>): NSE, NFO, BSE, BFO or MCX. Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>). Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>What the trigger watches (wire <c>ai_t</c>; the docs say it cannot change: send the original). Required.</summary>
    public GttAlertType? AlertType { get; init; }

    /// <summary>The value that fires the GTT (wire <c>d</c>): a finite number of any sign. Required.</summary>
    public PriceInput? TriggerValue { get; init; }

    /// <summary>The quantity (wire <c>qty</c>), at least 1. Required.</summary>
    public long? Quantity { get; init; }

    /// <summary>Buy or sell (wire <c>trantype</c>). Required.</summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The product (wire <c>prd</c>): CNC, NRML or CO. Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The order type (wire <c>prctyp</c>). Required.</summary>
    public OrderType? OrderType { get; init; }

    /// <summary>The tag (wire <c>remarks</c>), non-blank. Required.</summary>
    public string? Tag { get; init; }

    /// <summary>The order's price (wire <c>prc</c>), as on <see cref="PlaceOrderParams.Price"/>.</summary>
    public PriceInput? Price { get; init; }

    /// <summary>The order's stop-loss trigger price (wire <c>trgprc</c>), for <c>SL-LMT</c> / <c>SL-MKT</c> only.</summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>The order's validity (wire <c>ret</c>). Required: no default.</summary>
    public Validity? Validity { get; init; }

    /// <summary>How long the GTT waits (wire <c>validity</c>): <c>GTT</c> or <c>DAY</c>. Required: no default.</summary>
    public GttValidity? AlertValidity { get; init; }

    /// <summary>
    /// The disclosed quantity (wire <c>dscqty</c>, sent only when set). Whether the server keeps an existing one when it
    /// is left out is undocumented: pass it again to keep it.
    /// </summary>
    public long? DisclosedQuantity { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>ModifyGttParams { TriggerValue, Price }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(ModifyGttParams),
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
            (nameof(Validity), Validity is not null),
            (nameof(AlertValidity), AlertValidity is not null),
            (nameof(DisclosedQuantity), DisclosedQuantity is not null));
}

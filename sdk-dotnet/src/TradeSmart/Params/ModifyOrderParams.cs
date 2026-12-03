using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.ModifyOrder</c> (contract §2.4): the order's fields as they should be. Immutable
/// and reusable. A required property left unset is a <c>RequestValidationException</c> on its wire key
/// (<c>missing</c>), and nothing is sent; the checks are those of <see cref="PlaceOrderParams"/> for the fields
/// present. Every order type is accepted (the server decides).
/// </summary>
public sealed record ModifyOrderParams
{
    /// <summary>The exchange (wire <c>exch</c>). Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>). Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>The quantity (wire <c>qty</c>), at least 1. Required.</summary>
    public long? Quantity { get; init; }

    /// <summary>
    /// The price (wire <c>prc</c>). Required for <c>LMT</c> / <c>SL-LMT</c> (greater than 0); <c>0</c> when left unset
    /// on <c>MKT</c> / <c>SL-MKT</c>.
    /// </summary>
    public PriceInput? Price { get; init; }

    /// <summary>The order type (wire <c>prctyp</c>). Required.</summary>
    public OrderType? OrderType { get; init; }

    /// <summary>The product (wire <c>prd</c>). Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The stop-loss trigger price (wire <c>trgprc</c>), for <c>SL-LMT</c> / <c>SL-MKT</c> only.</summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>The validity (wire <c>ret</c>); sent only when set.</summary>
    public Validity? Validity { get; init; }

    /// <summary>The tag (wire <c>remarks</c>); sent only when set.</summary>
    public string? Tag { get; init; }

    /// <summary>The stop-loss leg of a cover or bracket order (wire <c>blprc</c>).</summary>
    public PriceInput? BookLossPrice { get; init; }

    /// <summary>The profit leg of a bracket order (wire <c>bpprc</c>).</summary>
    public PriceInput? BookProfitPrice { get; init; }

    /// <summary>The trailing amount of a cover or bracket order (wire <c>trailprc</c>).</summary>
    public PriceInput? TrailPrice { get; init; }

    /// <summary>
    /// The algo id (wire <c>algo_id</c>, the last key), overriding <c>ClientConfig.AlgoId</c> for this call. Non-blank
    /// when set.
    /// </summary>
    public string? AlgoId { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>ModifyOrderParams { Quantity, Price }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(ModifyOrderParams),
            (nameof(Exchange), Exchange is not null),
            (nameof(Tradingsymbol), Tradingsymbol is not null),
            (nameof(Quantity), Quantity is not null),
            (nameof(Price), Price is not null),
            (nameof(OrderType), OrderType is not null),
            (nameof(Product), Product is not null),
            (nameof(TriggerPrice), TriggerPrice is not null),
            (nameof(Validity), Validity is not null),
            (nameof(Tag), Tag is not null),
            (nameof(BookLossPrice), BookLossPrice is not null),
            (nameof(BookProfitPrice), BookProfitPrice is not null),
            (nameof(TrailPrice), TrailPrice is not null),
            (nameof(AlgoId), AlgoId is not null));
}

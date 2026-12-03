using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.PlaceOrder</c> (contract §2.4). Immutable and reusable. Every parameter is a
/// property, the required ones included: one left unset is a <c>RequestValidationException</c> on its wire key
/// (<c>missing</c>) when the order is placed, and nothing is sent. An enum converts from text in any case, by member
/// name or wire code (<c>"buy"</c>, <c>"B"</c>); a value that is not a member is refused on its wire key.
/// </summary>
/// <remarks>
/// The checks (nothing is sent when one fails): <see cref="Quantity"/> at least 1; prices at least 0 and finite;
/// <see cref="Price"/> greater than 0 for <c>LMT</c> / <c>SL-LMT</c> (a <c>MKT</c> / <c>SL-MKT</c> order without one
/// sends <c>0</c>); <see cref="TriggerPrice"/> greater than 0 for <c>SL-LMT</c> / <c>SL-MKT</c> and refused for the
/// others; <see cref="BookLossPrice"/>, <see cref="BookProfitPrice"/> and <see cref="TrailPrice"/> only for CO / BO
/// (<see cref="BookProfitPrice"/> BO only); CO needs <see cref="BookLossPrice"/>, BO both book prices;
/// <see cref="DisclosedQuantity"/> from 0 to <see cref="Quantity"/>; MTF is refused on MCX; <see cref="AlgoId"/>
/// non-blank when given.
/// </remarks>
public sealed record PlaceOrderParams
{
    /// <summary>The exchange (wire <c>exch</c>). Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>), sent as given. Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>
    /// The quantity (wire <c>qty</c>), at least 1, in the exchange's trade units (NFO and MCX too: one NIFTY lot of 65
    /// is <c>65</c>). Required.
    /// </summary>
    public long? Quantity { get; init; }

    /// <summary>Buy or sell (wire <c>trantype</c>). Required.</summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The product (wire <c>prd</c>). Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The order type (wire <c>prctyp</c>). Required.</summary>
    public OrderType? OrderType { get; init; }

    /// <summary>
    /// The price (wire <c>prc</c>): a <see cref="decimal"/>, decimal text, an integer or a <see cref="double"/> (see
    /// <see cref="PriceInput"/>). Required for <c>LMT</c> / <c>SL-LMT</c>; <c>0</c> when left unset on <c>MKT</c> /
    /// <c>SL-MKT</c>.
    /// </summary>
    public PriceInput? Price { get; init; }

    /// <summary>The stop-loss trigger price (wire <c>trgprc</c>), for <c>SL-LMT</c> / <c>SL-MKT</c> only.</summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>The validity (wire <c>ret</c>), <see cref="Validity.DAY"/> by default.</summary>
    public Validity Validity { get; init; } = Validity.DAY;

    /// <summary>The disclosed quantity (wire <c>dscqty</c>, sent only when set), from 0 to <see cref="Quantity"/>.</summary>
    public long? DisclosedQuantity { get; init; }

    /// <summary>Whether this is an after-market order (wire <c>amo</c>, always sent: <c>Yes</c> or <c>No</c>).</summary>
    public bool Amo { get; init; }

    /// <summary>
    /// The order's tag (wire <c>remarks</c>, sent only when set). Give each order a unique tag: after an
    /// <c>OrderStatusUnknownException</c> it is how the order is found in <c>Orders()</c>.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>The stop-loss leg of a cover or bracket order (wire <c>blprc</c>).</summary>
    public PriceInput? BookLossPrice { get; init; }

    /// <summary>The profit leg of a bracket order (wire <c>bpprc</c>).</summary>
    public PriceInput? BookProfitPrice { get; init; }

    /// <summary>The trailing amount of a cover or bracket order (wire <c>trailprc</c>).</summary>
    public PriceInput? TrailPrice { get; init; }

    /// <summary>The market protection of a market order (wire <c>mkt_protection</c>).</summary>
    public PriceInput? MarketProtection { get; init; }

    /// <summary>
    /// The algo id (wire <c>algo_id</c>, the last key), overriding <c>ClientConfig.AlgoId</c> for this order; with
    /// neither set no <c>algo_id</c> is sent. Non-blank when set.
    /// </summary>
    public string? AlgoId { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>PlaceOrderParams { Exchange, Price }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(PlaceOrderParams),
            (nameof(Exchange), Exchange is not null),
            (nameof(Tradingsymbol), Tradingsymbol is not null),
            (nameof(Quantity), Quantity is not null),
            (nameof(TransactionType), TransactionType is not null),
            (nameof(Product), Product is not null),
            (nameof(OrderType), OrderType is not null),
            (nameof(Price), Price is not null),
            (nameof(TriggerPrice), TriggerPrice is not null),
            (nameof(Validity), Validity != Validity.DAY),
            (nameof(DisclosedQuantity), DisclosedQuantity is not null),
            (nameof(Amo), Amo),
            (nameof(Tag), Tag is not null),
            (nameof(BookLossPrice), BookLossPrice is not null),
            (nameof(BookProfitPrice), BookProfitPrice is not null),
            (nameof(TrailPrice), TrailPrice is not null),
            (nameof(MarketProtection), MarketProtection is not null),
            (nameof(AlgoId), AlgoId is not null));
}

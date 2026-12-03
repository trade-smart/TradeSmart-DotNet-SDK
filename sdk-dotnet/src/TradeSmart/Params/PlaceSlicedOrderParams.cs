using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.PlaceSlicedOrder</c> (contract §5.7): every property of <see cref="PlaceOrderParams"/>,
/// with the same meaning and checks, sent unchanged on every slice except <see cref="Quantity"/>, plus
/// <see cref="MaxSliceQuantity"/> and <see cref="MaxSlices"/>. Immutable and reusable.
/// </summary>
/// <remarks>
/// <see cref="Quantity"/> and <see cref="MaxSliceQuantity"/> are in the exchange's trade units on every exchange, MCX
/// included: a whole multiple of the lot size (two CRUDEOIL lots of 100 are <c>200</c>).
/// </remarks>
public sealed record PlaceSlicedOrderParams
{
    /// <summary>The default <see cref="MaxSlices"/>.</summary>
    public const int DefaultMaxSlices = 25;

    /// <summary>The exchange (wire <c>exch</c>), whose script master holds the contract. Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>
    /// The trading symbol (wire <c>tsym</c>), sent as given; the script-master row is found by it, trimmed, in any case.
    /// Required.
    /// </summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>
    /// The whole quantity (at least 1, in trade units, a whole number of lots), split into slices that each fit the
    /// freeze limit. Required.
    /// </summary>
    public long? Quantity { get; init; }

    /// <summary>Buy or sell (wire <c>trantype</c>). Required.</summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The product (wire <c>prd</c>). Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The order type (wire <c>prctyp</c>). Required.</summary>
    public OrderType? OrderType { get; init; }

    /// <summary>The price (wire <c>prc</c>), as <see cref="PlaceOrderParams.Price"/>.</summary>
    public PriceInput? Price { get; init; }

    /// <summary>The stop-loss trigger price (wire <c>trgprc</c>), as <see cref="PlaceOrderParams.TriggerPrice"/>.</summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>The validity (wire <c>ret</c>), <see cref="Validity.DAY"/> by default.</summary>
    public Validity Validity { get; init; } = Validity.DAY;

    /// <summary>The disclosed quantity of every slice (wire <c>dscqty</c>); at most the smallest slice.</summary>
    public long? DisclosedQuantity { get; init; }

    /// <summary>Whether every slice is an after-market order (wire <c>amo</c>).</summary>
    public bool Amo { get; init; }

    /// <summary>
    /// The tag of every slice (wire <c>remarks</c>). Give the order a unique tag: after an
    /// <c>OrderStatusUnknownException</c> it is how the slices are found in <c>Orders()</c>.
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

    /// <summary>The algo id (wire <c>algo_id</c>), as <see cref="PlaceOrderParams.AlgoId"/>.</summary>
    public string? AlgoId { get; init; }

    /// <summary>
    /// The largest slice the caller allows, at least 1 and a whole number of lots; it lowers the freeze limit's slice,
    /// never raises it. Required when the contract's freeze quantity is unknown. <see langword="null"/> for none.
    /// </summary>
    public long? MaxSliceQuantity { get; init; }

    /// <summary>
    /// The most slices allowed (at least 1, <see cref="DefaultMaxSlices"/> by default): an order that needs more is
    /// refused before anything is sent.
    /// </summary>
    public int MaxSlices { get; init; } = DefaultMaxSlices;

    /// <summary>The <c>PlaceOrder</c> parameters of one slice: every property here, with <paramref name="quantity"/>.</summary>
    /// <param name="quantity">The slice's quantity.</param>
    /// <returns>The slice's order.</returns>
    internal PlaceOrderParams Slice(long quantity) => new()
    {
        Exchange = Exchange,
        Tradingsymbol = Tradingsymbol,
        Quantity = quantity,
        TransactionType = TransactionType,
        Product = Product,
        OrderType = OrderType,
        Price = Price,
        TriggerPrice = TriggerPrice,
        Validity = Validity,
        DisclosedQuantity = DisclosedQuantity,
        Amo = Amo,
        Tag = Tag,
        BookLossPrice = BookLossPrice,
        BookProfitPrice = BookProfitPrice,
        TrailPrice = TrailPrice,
        MarketProtection = MarketProtection,
        AlgoId = AlgoId,
    };

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>PlaceSlicedOrderParams { Quantity, MaxSlices }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(PlaceSlicedOrderParams),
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
            (nameof(AlgoId), AlgoId is not null),
            (nameof(MaxSliceQuantity), MaxSliceQuantity is not null),
            (nameof(MaxSlices), MaxSlices != DefaultMaxSlices));
}

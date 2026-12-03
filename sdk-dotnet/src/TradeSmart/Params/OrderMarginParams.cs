using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.OrderMargin</c> (contract §2.3): the order whose margin to compute. Immutable and
/// reusable. A required property left unset is a <c>RequestValidationException</c> on its wire key (<c>missing</c>),
/// and nothing is sent. Every order type is accepted; the price is always required.
/// </summary>
public sealed record OrderMarginParams
{
    /// <summary>The exchange (wire <c>exch</c>). Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>). Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>The quantity (wire <c>qty</c>), at least 1. Required.</summary>
    public long? Quantity { get; init; }

    /// <summary>The price (wire <c>prc</c>), at least 0. Required (also <c>0</c> for a market order).</summary>
    public PriceInput? Price { get; init; }

    /// <summary>The product (wire <c>prd</c>). Required.</summary>
    public Product? Product { get; init; }

    /// <summary>Buy or sell (wire <c>trantype</c>). Required.</summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The order type (wire <c>prctyp</c>). Required.</summary>
    public OrderType? OrderType { get; init; }

    /// <summary>The trigger price (wire <c>trgprc</c>); sent only when set.</summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>The book loss price (wire <c>blprc</c>); sent only when set.</summary>
    public PriceInput? BookLossPrice { get; init; }

    /// <summary>An existing order's number (wire <c>norenordno</c>); sent only when set.</summary>
    public string? OrderId { get; init; }

    /// <summary>A cover or bracket order's leg number (wire <c>snonum</c>); sent only when set.</summary>
    public string? SnoNumber { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>OrderMarginParams { Exchange, Price }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(OrderMarginParams),
            (nameof(Exchange), Exchange is not null),
            (nameof(Tradingsymbol), Tradingsymbol is not null),
            (nameof(Quantity), Quantity is not null),
            (nameof(Price), Price is not null),
            (nameof(Product), Product is not null),
            (nameof(TransactionType), TransactionType is not null),
            (nameof(OrderType), OrderType is not null),
            (nameof(TriggerPrice), TriggerPrice is not null),
            (nameof(BookLossPrice), BookLossPrice is not null),
            (nameof(OrderId), OrderId is not null),
            (nameof(SnoNumber), SnoNumber is not null));
}

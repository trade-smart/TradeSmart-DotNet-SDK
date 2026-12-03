using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// One leg of an OCO (contract §2.9): the order sent when the last price reaches <see cref="TriggerValue"/>. The
/// instrument, side, product, quantity, validity and tag are the OCO's own (<see cref="PlaceOcoParams"/>), shared by
/// both legs. Immutable and reusable.
/// </summary>
public sealed record OcoLeg
{
    /// <summary>
    /// The OCO trigger of this leg (the <c>d</c> of its <c>oivariable</c> item): a finite number greater than 0, sent
    /// with its digits. Not <see cref="TriggerPrice"/>. Required.
    /// </summary>
    public PriceInput? TriggerValue { get; init; }

    /// <summary>
    /// The leg order's price (wire <c>prc</c>): required and greater than 0 for <c>LMT</c> / <c>SL-LMT</c>; <c>0</c>
    /// when left unset on <c>MKT</c> / <c>SL-MKT</c>.
    /// </summary>
    public PriceInput? Price { get; init; }

    /// <summary>The leg order's type (wire <c>prctyp</c>), <see cref="OrderType.LIMIT"/> by default.</summary>
    public OrderType OrderType { get; init; } = OrderType.LIMIT;

    /// <summary>
    /// The leg order's own stop-loss trigger price (wire <c>trgprc</c>): required for <c>SL-LMT</c> / <c>SL-MKT</c>,
    /// refused for the others. Not the OCO trigger value.
    /// </summary>
    public PriceInput? TriggerPrice { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price reaches a log line or a
    /// message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>OcoLeg { TriggerValue, Price }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(OcoLeg),
            (nameof(TriggerValue), TriggerValue is not null),
            (nameof(Price), Price is not null),
            (nameof(OrderType), OrderType != OrderType.LIMIT),
            (nameof(TriggerPrice), TriggerPrice is not null));
}

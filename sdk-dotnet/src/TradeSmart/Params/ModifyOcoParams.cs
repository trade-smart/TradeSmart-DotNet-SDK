using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.ModifyOco</c> (contract §2.9): the whole OCO again (both triggers and both legs).
/// Immutable and reusable. <see cref="Validity"/> and <see cref="AlertValidity"/> have <b>no defaults</b>: a default
/// could silently turn a <c>DAY</c> OCO into a <c>GTT</c> one. A required property left unset, these two included, is a
/// <c>RequestValidationException</c> on its wire path (<c>missing</c>), and nothing is sent. The checks are those of
/// <see cref="PlaceOcoParams"/>.
/// </summary>
public sealed record ModifyOcoParams
{
    /// <summary>The exchange (wire <c>exch</c>): NSE, NFO, BSE, BFO or MCX. Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>). Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>The side of both legs (each leg's <c>trantype</c>, and <c>ai_t</c>). Required.</summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The quantity of both legs (each leg's <c>qty</c>), at least 1. Required.</summary>
    public long? Quantity { get; init; }

    /// <summary>The product of both legs (each leg's <c>prd</c>): CNC, NRML or CO. Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The stop-loss leg (slot <c>x</c>, <c>place_order_params</c>). Required.</summary>
    public OcoLeg? StopLoss { get; init; }

    /// <summary>The target leg (slot <c>y</c>, <c>place_order_params_leg2</c>). Required.</summary>
    public OcoLeg? Target { get; init; }

    /// <summary>The tag of both legs (each leg's <c>remarks</c>, sent only when set), non-blank.</summary>
    public string? Tag { get; init; }

    /// <summary>The validity of both leg orders (each leg's <c>ret</c>). Required: no default.</summary>
    public Validity? Validity { get; init; }

    /// <summary>How long the OCO waits (top-level <c>validity</c>): <c>GTT</c> or <c>DAY</c>. Required: no default.</summary>
    public GttValidity? AlertValidity { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>ModifyOcoParams { StopLoss, Target }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(ModifyOcoParams),
            (nameof(Exchange), Exchange is not null),
            (nameof(Tradingsymbol), Tradingsymbol is not null),
            (nameof(TransactionType), TransactionType is not null),
            (nameof(Quantity), Quantity is not null),
            (nameof(Product), Product is not null),
            (nameof(StopLoss), StopLoss is not null),
            (nameof(Target), Target is not null),
            (nameof(Tag), Tag is not null),
            (nameof(Validity), Validity is not null),
            (nameof(AlertValidity), AlertValidity is not null));
}

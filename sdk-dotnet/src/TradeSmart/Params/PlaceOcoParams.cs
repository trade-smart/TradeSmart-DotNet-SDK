using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The parameters of <c>TradeSmart.PlaceOco</c> (contract §2.9): a multi-day exit with a stop-loss and a target, held on
/// TradeSmart's server; when the last price reaches one leg's trigger value that order is sent and the other is
/// cancelled. A trigger already crossed may fire at once. Immutable and reusable; a required property left unset is a
/// <c>RequestValidationException</c> on its wire path, and nothing is sent.
/// </summary>
/// <remarks>
/// The checks (nothing is sent when one fails): <see cref="Exchange"/> NSE, NFO, BSE, BFO or MCX; <see cref="Product"/>
/// CNC, NRML or CO; <see cref="Quantity"/> at least 1; each leg's trigger value a finite number greater than 0 and its
/// price and trigger price rules (<see cref="OcoLeg"/>); <see cref="Tag"/> non-blank when set; and the side check: a
/// BUY OCO (closing a short) needs the stop-loss trigger above the target trigger, a SELL OCO (closing a long) below
/// it, never equal. The stop-loss is always sent in slot <c>x</c>, the target in slot <c>y</c>.
/// </remarks>
public sealed record PlaceOcoParams
{
    /// <summary>The exchange (wire <c>exch</c>, top level and each leg): NSE, NFO, BSE, BFO or MCX. Required.</summary>
    public Exchange? Exchange { get; init; }

    /// <summary>The trading symbol (wire <c>tsym</c>, top level and each leg). Required.</summary>
    public string? Tradingsymbol { get; init; }

    /// <summary>
    /// The side of both legs (each leg's <c>trantype</c>; <c>ai_t</c> <c>LMT_BOS_O</c> for BUY, <c>LMT_SOB_O</c> for
    /// SELL). Required.
    /// </summary>
    public TransactionType? TransactionType { get; init; }

    /// <summary>The quantity of both legs (each leg's <c>qty</c>), at least 1, in trade units. Required.</summary>
    public long? Quantity { get; init; }

    /// <summary>The product of both legs (each leg's <c>prd</c>): CNC, NRML or CO. Required.</summary>
    public Product? Product { get; init; }

    /// <summary>The stop-loss leg (slot <c>x</c>, <c>place_order_params</c>). Required.</summary>
    public OcoLeg? StopLoss { get; init; }

    /// <summary>The target leg (slot <c>y</c>, <c>place_order_params_leg2</c>). Required.</summary>
    public OcoLeg? Target { get; init; }

    /// <summary>The tag of both legs (each leg's <c>remarks</c>, sent only when set), non-blank.</summary>
    public string? Tag { get; init; }

    /// <summary>The validity of both leg orders (each leg's <c>ret</c>), <see cref="Validity.DAY"/> by default.</summary>
    public Validity Validity { get; init; } = Validity.DAY;

    /// <summary>
    /// How long the OCO waits (top-level <c>validity</c>), <see cref="GttValidity.GTT"/> by default;
    /// <see cref="GttValidity.DAY"/> ends it with the day.
    /// </summary>
    public GttValidity AlertValidity { get; init; } = GttValidity.GTT;

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price, symbol or id reaches a log
    /// line or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>PlaceOcoParams { StopLoss, Target }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(PlaceOcoParams),
            (nameof(Exchange), Exchange is not null),
            (nameof(Tradingsymbol), Tradingsymbol is not null),
            (nameof(TransactionType), TransactionType is not null),
            (nameof(Quantity), Quantity is not null),
            (nameof(Product), Product is not null),
            (nameof(StopLoss), StopLoss is not null),
            (nameof(Target), Target is not null),
            (nameof(Tag), Tag is not null),
            (nameof(Validity), Validity != Validity.DAY),
            (nameof(AlertValidity), AlertValidity != GttValidity.GTT));
}

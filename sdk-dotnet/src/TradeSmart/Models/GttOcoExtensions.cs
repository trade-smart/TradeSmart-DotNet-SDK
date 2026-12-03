using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Models;

/// <content>
/// The OCO readers of a pending row (contract §2.9 "Reading back"), added by hand to the generated record.
/// </content>
public sealed partial record Gtt
{
    /// <summary>
    /// Whether the row is an OCO: <see cref="AlertType"/> is <see cref="GttAlertType.OCO_BUY"/> or
    /// <see cref="GttAlertType.OCO_SELL"/>.
    /// </summary>
    public bool IsOco => OcoSides.IsOco(AlertType);

    /// <summary>
    /// The stop-loss side, chosen by trigger value and side, never by slot: for <see cref="GttAlertType.OCO_BUY"/> the
    /// leg with the higher trigger, for <see cref="GttAlertType.OCO_SELL"/> the lower one (the leg's own transaction
    /// type is not used). <see langword="null"/> on a plain GTT row, when the two triggers are equal, or when a leg or
    /// trigger is missing (or failed to parse) or a slot repeats.
    /// </summary>
    public OcoSide? StopLoss => OcoSides.StopLoss(AlertType, OcoFirst, OcoSecond, OcoTriggers);

    /// <summary>The target side: the other leg of <see cref="StopLoss"/>; <see langword="null"/> when it is.</summary>
    public OcoSide? Target => OcoSides.Target(AlertType, OcoFirst, OcoSecond, OcoTriggers);
}

/// <content>
/// The OCO readers of a triggered or cancelled row (contract §2.9 "Reading back"), added by hand to the generated
/// record.
/// </content>
public sealed partial record TriggeredGtt
{
    /// <summary>
    /// Whether the row is an OCO: <see cref="AlertType"/> is <see cref="GttAlertType.OCO_BUY"/> or
    /// <see cref="GttAlertType.OCO_SELL"/>.
    /// </summary>
    public bool IsOco => OcoSides.IsOco(AlertType);

    /// <summary>The stop-loss side, by the rule of <see cref="Gtt.StopLoss"/>.</summary>
    public OcoSide? StopLoss => OcoSides.StopLoss(AlertType, OcoFirst, OcoSecond, OcoTriggers);

    /// <summary>The target side: the other leg of <see cref="StopLoss"/>; <see langword="null"/> when it is.</summary>
    public OcoSide? Target => OcoSides.Target(AlertType, OcoFirst, OcoSecond, OcoTriggers);
}

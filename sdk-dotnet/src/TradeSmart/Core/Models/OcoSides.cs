using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Models;

/// <summary>
/// The side rule of an OCO row (contract §2.9 "Reading back"), behind <see cref="Gtt.StopLoss"/> /
/// <see cref="Gtt.Target"/> and the same readers of <see cref="TriggeredGtt"/>: legs pair with triggers by
/// <c>var_name</c> (<c>x</c> the first leg, <c>y</c> the second), never by list position; <c>OCO_BUY</c> takes the
/// higher trigger as the stop-loss, <c>OCO_SELL</c> the lower; the leg's own transaction type is never consulted.
/// Triggers compare as numbers (<c>1400.00</c> equals <c>1400</c>). A non-OCO row, equal triggers, a missing or
/// repeated <c>var_name</c>, a missing trigger value or a missing leg gives no side.
/// </summary>
internal static class OcoSides
{
    /// <summary>Whether <paramref name="alertType"/> is one of the two OCO codes.</summary>
    public static bool IsOco(GttAlertType? alertType) =>
        alertType == GttAlertType.OCO_BUY || alertType == GttAlertType.OCO_SELL;

    /// <summary>The stop-loss side, or <see langword="null"/> (see the class comment).</summary>
    public static OcoSide? StopLoss(
        GttAlertType? alertType, OcoLegRow? first, OcoLegRow? second, IReadOnlyList<OcoTrigger> triggers) =>
        Sides(alertType, first, second, triggers)?.StopLoss;

    /// <summary>The target side, or <see langword="null"/> (see the class comment).</summary>
    public static OcoSide? Target(
        GttAlertType? alertType, OcoLegRow? first, OcoLegRow? second, IReadOnlyList<OcoTrigger> triggers) =>
        Sides(alertType, first, second, triggers)?.Target;

    private static (OcoSide StopLoss, OcoSide Target)? Sides(
        GttAlertType? alertType, OcoLegRow? first, OcoLegRow? second, IReadOnlyList<OcoTrigger> triggers)
    {
        if (!IsOco(alertType) || first is null || second is null)
        {
            return null;
        }

        decimal? x = null;
        decimal? y = null;
        int xs = 0;
        int ys = 0;
        foreach (OcoTrigger trigger in triggers)
        {
            if (trigger.VarName == "x")
            {
                xs++;
                x = trigger.TriggerValue;
            }
            else if (trigger.VarName == "y")
            {
                ys++;
                y = trigger.TriggerValue;
            }
        }

        if (xs != 1 || ys != 1 || x is not { } xValue || y is not { } yValue || xValue == yValue)
        {
            return null;
        }

        var firstSide = new OcoSide(first, xValue);
        var secondSide = new OcoSide(second, yValue);
        (OcoSide higher, OcoSide lower) = xValue > yValue ? (firstSide, secondSide) : (secondSide, firstSide);
        return alertType == GttAlertType.OCO_BUY ? (higher, lower) : (lower, higher);
    }
}

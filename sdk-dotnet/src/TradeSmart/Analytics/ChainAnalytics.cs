using TradeSmartOnline.Sdk.Analytics;

namespace TradeSmartOnline.Sdk.Models;

/// <summary>
/// The analytics helpers of a chain snapshot (contract §11.5, the <c>models.json</c> methods <c>pcr(by)</c> and
/// <c>max_pain()</c>): the hand-written part of the generated record, delegating to <see cref="Analytics.Analytics"/>.
/// </summary>
public sealed partial record OptionChainSnapshot
{
    /// <summary>The put-call ratio of <see cref="Rows"/>: <see cref="Analytics.Analytics.Pcr"/>.</summary>
    /// <param name="by"><c>"oi"</c> (the default) or <c>"volume"</c>, exactly.</param>
    /// <returns>Σ PE / Σ CE, or <see langword="null"/> when Σ CE is zero.</returns>
    /// <exception cref="ArgumentException"><paramref name="by"/> is neither <c>"oi"</c> nor <c>"volume"</c>.</exception>
    /// <exception cref="OverflowException">A sum, or the ratio, is beyond the range of <see cref="decimal"/>.</exception>
    public decimal? Pcr(string by = "oi") => Analytics.Analytics.Pcr(Rows, by);

    /// <summary>The max pain of <see cref="Rows"/>: <see cref="Analytics.Analytics.MaxPain"/>.</summary>
    /// <returns>
    /// The max-pain strike and every candidate's payout, or <see langword="null"/> when no row has an open interest.
    /// </returns>
    /// <exception cref="OverflowException">A payout is beyond the range of <see cref="decimal"/>.</exception>
    public MaxPain? MaxPain() => Analytics.Analytics.MaxPain(Rows);
}

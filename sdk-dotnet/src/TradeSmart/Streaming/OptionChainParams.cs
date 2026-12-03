using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>
/// The optional arguments of <see cref="TradeSmartStream.OptionChain"/> (contract §9.9). Immutable and reusable. A
/// chain needs <see cref="Strike"/>, <see cref="Underlying"/> or both.
/// </summary>
public sealed record OptionChainParams
{
    /// <summary>
    /// The series' expiry; <see langword="null"/> takes the nearest listed expiry whose expiry instant (the exchange close
    /// in IST: NFO and BFO 15:30, CDS and BCD 12:30, MCX 23:30) is after now.
    /// </summary>
    public DateOnly? Expiry { get; init; }

    /// <summary>
    /// The centre (a <see cref="decimal"/>, decimal text, an integer or a finite <see cref="double"/>); the window is
    /// built around the listed strike nearest to it (equally near: the lower one). <see langword="null"/> takes the
    /// underlying's price once known, and needs <see cref="Underlying"/>.
    /// </summary>
    public PriceInput? Strike { get; init; }

    /// <summary>The listed strikes on each side of the centre, from 1 to 50: the window holds at most <c>4 × Count</c> contracts.</summary>
    public int Count { get; init; } = 25;

    /// <summary>
    /// The underlying's instrument key, such as <c>"NSE|26000"</c>: held for the chain's whole life; its price gives the
    /// first centre when <see cref="Strike"/> is <see langword="null"/>, and drives <see cref="AutoRecenter"/>.
    /// </summary>
    public string? Underlying { get; init; }

    /// <summary>
    /// Follows the underlying (needs <see cref="Underlying"/>): when the listed strike nearest to its price is at least
    /// 2 listed strikes from the centre, the chain recentres on it; at most one automatic try per 5 seconds.
    /// </summary>
    public bool AutoRecenter { get; init; }

    /// <summary>
    /// A handler attached to <see cref="LiveOptionChain.Updated"/> before anything is subscribed, so no row is missed:
    /// called on the stream's <c>tradesmart-callbacks</c> thread with the chain as the sender and the updated row.
    /// </summary>
    public EventHandler<ChainRow>? Updated { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no strike or symbol reaches a log line
    /// or a message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>OptionChainParams { Strike, Underlying }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(OptionChainParams),
            (nameof(Expiry), Expiry is not null),
            (nameof(Strike), Strike is not null),
            (nameof(Count), Count != 25),
            (nameof(Underlying), Underlying is not null),
            (nameof(AutoRecenter), AutoRecenter),
            (nameof(Updated), Updated is not null));
}

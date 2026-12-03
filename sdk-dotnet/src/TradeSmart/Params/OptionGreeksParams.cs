using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The optional inputs of <c>TradeSmart.OptionGreeks</c> (contract §10.7, §10.8): the rates, the prices the SDK would
/// otherwise fetch with <c>Quote</c>, and the expiry time. Immutable and reusable; a value left
/// <see langword="null"/> takes its default (a rate) or is fetched (a price).
/// </summary>
/// <remarks>
/// Nothing is checked when the record is built. The call refuses, with an <see cref="ArgumentException"/> naming the
/// parameter (<c>rate</c>, <c>dividendYield</c>, <c>optionPrice</c>, <c>underlyingPrice</c>, <c>spotPrice</c>,
/// <c>expiryTime</c>) and before anything is read or sent: a non-finite rate or dividend yield; price text outside the
/// decimal grammar, or <c>default(PriceInput)</c>; an expiry time that is not <c>HH:MM</c> or <c>HH:MM:SS</c>; and
/// <see cref="SpotPrice"/> together with <see cref="UnderlyingPrice"/>. A NaN or infinite <see cref="double"/> price
/// counts as no price (the result's status is then <c>no_price</c>), and it is not fetched either.
/// </remarks>
public sealed record OptionGreeksParams
{
    /// <summary>
    /// The risk-free rate, annual and continuously compounded (<c>0.065</c> is 6.5 %); <see langword="null"/> for
    /// <see cref="Greeks.OptionPricing.DefaultRate"/>. Must be finite.
    /// </summary>
    public double? Rate { get; init; }

    /// <summary>
    /// The dividend yield, annual and continuous: the index's yield for an index option, or the foreign interest rate for
    /// a currency option; <see langword="null"/> for <see cref="Greeks.OptionPricing.DefaultDividendYield"/> (0). Used by
    /// Black-Scholes-Merton, and by Black-76 only to carry a future of another expiry to the option's. Must be finite.
    /// </summary>
    public double? DividendYield { get; init; }

    /// <summary>The option's price; <see langword="null"/> to quote it (not quoted once the option has expired).</summary>
    public PriceInput? OptionPrice { get; init; }

    /// <summary>
    /// The underlying future's price, used as the Black-76 forward as it is; <see langword="null"/> to select the future
    /// from the script master and quote it.
    /// </summary>
    public PriceInput? UnderlyingPrice { get; init; }

    /// <summary>The spot price: when set, the model is Black-Scholes-Merton and no future is selected.</summary>
    public PriceInput? SpotPrice { get; init; }

    /// <summary>
    /// The expiry time of day in IST, <c>HH:MM</c> or <c>HH:MM:SS</c> (ASCII digits, 24-hour), that overrides the
    /// exchange close (NFO and BFO 15:30, CDS and BCD 12:30, MCX 23:30); <see langword="null"/> for the close. An
    /// exchange without a known close needs it.
    /// </summary>
    public string? ExpiryTime { get; init; }

    /// <summary>
    /// The type name and the names of the properties that are set, never a value: no price reaches a log line or a
    /// message through this text (contract §13).
    /// </summary>
    /// <returns>Such as <c>OptionGreeksParams { Rate, OptionPrice }</c>.</returns>
    public override string ToString() =>
        ParamsText.Of(
            nameof(OptionGreeksParams),
            (nameof(Rate), Rate is not null),
            (nameof(DividendYield), DividendYield is not null),
            (nameof(OptionPrice), OptionPrice is not null),
            (nameof(UnderlyingPrice), UnderlyingPrice is not null),
            (nameof(SpotPrice), SpotPrice is not null),
            (nameof(ExpiryTime), ExpiryTime is not null));
}

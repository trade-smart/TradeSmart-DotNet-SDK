namespace TradeSmartOnline.Sdk.Testing;

/// <summary>
/// An instrument for <see cref="OfflineBroker.AddInstrument"/>: served by search, the option chain, quotes, security
/// info and the script master. Nothing is checked until it is added. Immutable.
/// </summary>
/// <param name="Exchange">The exchange code, such as <c>NFO</c>.</param>
/// <param name="Token">The instrument token.</param>
/// <param name="Symbol">The trading symbol.</param>
public sealed record Instrument(string Exchange, string Token, string Symbol)
{
    /// <summary>The lot size (1 by default).</summary>
    public long LotSize { get; init; } = 1;

    /// <summary>The tick size (<c>0.05</c> by default).</summary>
    public PriceInput TickSize { get; init; } = "0.05";

    /// <summary>The instrument type (<c>EQ</c> by default; <c>OPTIDX</c>, <c>FUTIDX</c>, ...).</summary>
    public string InstrumentType { get; init; } = "EQ";

    /// <summary>The expiry day, or <see langword="null"/>.</summary>
    public DateOnly? Expiry { get; init; }

    /// <summary>The strike, or <see langword="null"/>.</summary>
    public PriceInput? Strike { get; init; }

    /// <summary>The option type (<c>CE</c> or <c>PE</c>), or <see langword="null"/>.</summary>
    public string? OptionType { get; init; }

    /// <summary>The underlying symbol; <see langword="null"/> for the trading symbol up to its first <c>-</c>.</summary>
    public string? Underlying { get; init; }

    /// <summary>
    /// More wire keys of the instrument, for example <c>frzqty</c> (the freeze quantity that <c>SecurityInfo</c> replies
    /// carry and <c>PlaceSlicedOrder</c> slices by); a number becomes its text.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Extra { get; init; }
}

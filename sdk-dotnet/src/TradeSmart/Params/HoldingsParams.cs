using TradeSmartOnline.Sdk.Enums;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>The options of <c>TradeSmart.Holdings</c> (contract §2.3). Immutable and reusable.</summary>
public sealed record HoldingsParams
{
    /// <summary>
    /// The product whose holdings to list (wire <c>prd</c>), <see cref="Product.CNC"/> by default. Text converts through
    /// <see cref="Product.Of(string)"/>: <c>"CNC"</c>, <c>"cnc"</c> and <c>"C"</c> all send <c>C</c>. A product that is
    /// not one of <see cref="Product"/>'s members (or <see langword="default"/>) is a
    /// <c>RequestValidationException</c> on field <c>prd</c>, and nothing is sent.
    /// </summary>
    public Product Product { get; init; } = Product.CNC;
}

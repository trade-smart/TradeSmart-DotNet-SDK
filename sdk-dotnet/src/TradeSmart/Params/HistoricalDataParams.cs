namespace TradeSmartOnline.Sdk.Params;

/// <summary>
/// The optional window and interval of <c>TradeSmart.HistoricalData</c> (contract §2.3). Immutable and reusable; a
/// value left <see langword="null"/> is not sent.
/// </summary>
public sealed record HistoricalDataParams
{
    /// <summary>
    /// The first time (wire <c>st</c>): a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> of kind
    /// <see cref="DateTimeKind.Utc"/>, a <see cref="DateOnly"/> (00:00 IST that day) or epoch seconds. A
    /// <see cref="DateTime"/> of kind <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Unspecified"/>
    /// (such as <see cref="DateTime.Now"/>) is a <c>RequestValidationException</c> on field <c>time</c>, and nothing is
    /// sent.
    /// </summary>
    public TimeInput? From { get; init; }

    /// <summary>The last time (wire <c>et</c>), with the same forms and rules as <see cref="From"/>.</summary>
    public TimeInput? To { get; init; }

    /// <summary>
    /// The candle interval in minutes as text (wire <c>intrv</c>): one of <c>1</c>, <c>3</c>, <c>5</c>, <c>10</c>,
    /// <c>15</c>, <c>30</c>, <c>60</c>, <c>120</c>, <c>240</c>; any other is a <c>RequestValidationException</c> on
    /// field <c>intrv</c>.
    /// </summary>
    public string? Interval { get; init; }
}

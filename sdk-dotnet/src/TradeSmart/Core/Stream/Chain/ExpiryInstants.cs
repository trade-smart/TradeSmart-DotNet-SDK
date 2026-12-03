using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Streaming.Chain;

/// <summary>
/// The expiry instant of contract §10.2 (vectors <c>expiry_instants.json</c>): the expiry date at the exchange close in
/// IST, or at an <c>expiry_time</c> (IST) that overrides it. The live option chain's default expiry is the nearest one
/// whose instant is after now (§9.9); the Greeks, when added, use the same rule.
/// </summary>
internal static class ExpiryInstants
{
    /// <summary>The exchange closes (IST) of the exchanges with options: NFO and BFO 15:30, CDS and BCD 12:30, MCX 23:30.</summary>
    public static readonly IReadOnlyDictionary<string, TimeOnly> Closes = new Dictionary<string, TimeOnly>(StringComparer.Ordinal)
    {
        ["NFO"] = new(15, 30),
        ["BFO"] = new(15, 30),
        ["CDS"] = new(12, 30),
        ["BCD"] = new(12, 30),
        ["MCX"] = new(23, 30),
    };

    /// <summary>The expiry instant, at <c>+05:30</c>.</summary>
    /// <param name="exchange">The exchange code (trimmed, any case).</param>
    /// <param name="expiry">The expiry date.</param>
    /// <param name="expiryTime">The time of day (IST) that overrides the exchange close, or <see langword="null"/>.</param>
    /// <returns>The instant.</returns>
    /// <exception cref="ArgumentException">An exchange without a known close and no <paramref name="expiryTime"/> (the contract's <c>ValueError</c>).</exception>
    public static DateTimeOffset Instant(string exchange, DateOnly expiry, TimeOnly? expiryTime = null)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        TimeOnly time;
        if (expiryTime is { } given)
        {
            time = given;
        }
        else if (!Closes.TryGetValue(Whitespace.Strip(exchange).ToUpperInvariant(), out time))
        {
            throw new ArgumentException("unknown exchange for an expiry close: pass ExpiryTime explicitly", nameof(exchange));
        }

        return new DateTimeOffset(expiry.ToDateTime(time), FieldTypes.Ist);
    }

    /// <summary>Whether the option has expired at <paramref name="now"/>: its expiry instant is at or before it.</summary>
    /// <param name="exchange">The exchange code.</param>
    /// <param name="expiry">The expiry date.</param>
    /// <param name="expiryTime">The override of the exchange close, or <see langword="null"/>.</param>
    /// <param name="now">The instant compared (any offset).</param>
    /// <returns><see langword="true"/> once expired.</returns>
    /// <exception cref="ArgumentException">As <see cref="Instant"/>.</exception>
    public static bool HasExpired(string exchange, DateOnly expiry, TimeOnly? expiryTime, DateTimeOffset now) =>
        Instant(exchange, expiry, expiryTime) <= now;
}

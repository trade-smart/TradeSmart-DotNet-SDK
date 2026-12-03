namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The access-token expiry rule (contract §6.3): the first 06:00 IST strictly after the issue instant. IST is a fixed
/// UTC+05:30 with no daylight saving; the server's <c>expires_in</c> is not used.
/// </summary>
internal static class Expiry
{
    /// <summary>India Standard Time.</summary>
    public static readonly TimeSpan Ist = new(5, 30, 0);

    private static readonly TimeSpan SixAm = TimeSpan.FromHours(6);

    /// <summary>The first 06:00 IST strictly after <paramref name="issuedAt"/>, at <c>+05:30</c>.</summary>
    /// <param name="issuedAt">The issue instant (any offset).</param>
    /// <returns>The expiry.</returns>
    public static DateTimeOffset Next(DateTimeOffset issuedAt)
    {
        DateTimeOffset local = issuedAt.ToOffset(Ist);
        var candidate = new DateTimeOffset(local.Date + SixAm, Ist);
        return candidate > local ? candidate : candidate.AddDays(1);
    }

    /// <summary>
    /// As <see cref="Next(DateTimeOffset)"/> for a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Utc"/>. A
    /// <see cref="DateTimeKind.Unspecified"/> value has no offset (Python's naive datetime, a <c>ValueError</c> there)
    /// and a <see cref="DateTimeKind.Local"/> one depends on the machine's time zone, so both are refused, as for
    /// <c>TimeInput</c>.
    /// </summary>
    /// <param name="issuedAt">The issue instant, in UTC.</param>
    /// <returns>The expiry.</returns>
    /// <exception cref="ArgumentException"><paramref name="issuedAt"/> is not of kind <see cref="DateTimeKind.Utc"/>.</exception>
    public static DateTimeOffset Next(DateTime issuedAt) => Next(Utc(issuedAt, nameof(issuedAt)));

    /// <summary>
    /// <paramref name="value"/> as an instant when it is of kind <see cref="DateTimeKind.Utc"/>; any other kind is
    /// refused (see <see cref="Next(DateTime)"/>).
    /// </summary>
    /// <param name="value">The time.</param>
    /// <param name="parameter">The caller's parameter name, for the exception.</param>
    /// <returns>The instant at <c>+00:00</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not of kind <see cref="DateTimeKind.Utc"/>.</exception>
    public static DateTimeOffset Utc(DateTime value, string parameter) =>
        value.Kind == DateTimeKind.Utc
            ? new DateTimeOffset(value)
            : throw new ArgumentException(
                "the time must be timezone-aware: pass a DateTimeOffset or a DateTime of kind Utc (" + value.Kind
                + " was given)",
                parameter);
}

using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>Request times to epoch seconds (contract §2.3, <c>time_conversion.json</c> <c>to_epoch</c>).</summary>
internal static class TimeConversion
{
    private const long SecondsPerDay = 86_400L;

    /// <summary>The day number of 1970-01-01 (<see cref="DateOnly.DayNumber"/>).</summary>
    private static readonly int UnixEpochDay = DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber;

    private static readonly long IstOffsetSeconds = (long)FieldTypes.Ist.TotalSeconds;

    /// <summary>
    /// Converts a request time to epoch seconds: a <see cref="DateTimeOffset"/> or a <see cref="DateTime"/> of kind
    /// <see cref="DateTimeKind.Utc"/> as an instant (a fraction of a second truncated toward zero, as Python's
    /// <c>int(dt.timestamp())</c>), a <see cref="DateOnly"/> as 00:00 IST that day, epoch seconds as they are.
    /// </summary>
    /// <exception cref="RequestValidationException">
    /// Field <c>time</c> (whichever argument it was, §2.3; type <c>value_error</c>) for a <see cref="DateTime"/> of
    /// kind <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Unspecified"/> (the machine's time zone would
    /// decide the instant), and for <c>default(TimeInput)</c> (no value).
    /// </exception>
    public static long ToEpochSeconds(TimeInput input)
    {
        switch (input.Kind)
        {
            case TimeInput.Form.Instant:
                return TruncatedSeconds(input.Instant.UtcTicks);
            case TimeInput.Form.Date:
                return ((input.Date.DayNumber - UnixEpochDay) * SecondsPerDay) - IstOffsetSeconds;
            case TimeInput.Form.Epoch:
                return input.Epoch;
            case TimeInput.Form.DateTime when input.DateTime.Kind == DateTimeKind.Utc:
                return TruncatedSeconds(input.DateTime.Ticks);
            case TimeInput.Form.DateTime:
                throw RequestValidationException.Of(
                    "time", "value_error", "a DateTime must be of kind Utc; pass a DateTimeOffset for any other time");
            default:
                throw RequestValidationException.Of(
                    "time", "value_error", "must be a DateTimeOffset, a UTC DateTime, a DateOnly or an integer epoch in seconds");
        }
    }

    /// <summary>Whole seconds since the epoch, truncated toward zero.</summary>
    private static long TruncatedSeconds(long utcTicks) =>
        (utcTicks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerSecond;
}

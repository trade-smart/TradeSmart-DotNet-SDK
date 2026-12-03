using System.ComponentModel;

namespace TradeSmartOnline.Sdk;

/// <summary>
/// A request time, such as the start and end of a historical-data window. Pass a <see cref="DateTimeOffset"/> (an
/// instant), a <see cref="DateOnly"/> (00:00 IST that day), epoch seconds as a <see cref="long"/> or
/// <see cref="int"/>, or a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Utc"/>; each converts implicitly.
/// </summary>
/// <remarks>
/// A <see cref="DateTime"/> of kind <see cref="DateTimeKind.Local"/> (such as <see cref="DateTime.Now"/>) or
/// <see cref="DateTimeKind.Unspecified"/> (such as <c>new DateTime(2026, 11, 30)</c>) is refused with a validation
/// error on field <c>time</c> and nothing is sent: the machine's time zone would silently decide the instant. Use a
/// <see cref="DateTimeOffset"/> instead. A fraction of a second is dropped (truncated toward zero). There is no
/// conversion from <see cref="double"/>, <see cref="float"/> or <see cref="decimal"/>: a time is never guessed or
/// rounded from a fractional number. <c>default(TimeInput)</c> holds no time and is refused too.
/// </remarks>
public readonly struct TimeInput
{
    private TimeInput(Form kind, DateTimeOffset instant, DateOnly date, long epoch, DateTime dateTime)
    {
        Kind = kind;
        Instant = instant;
        Date = date;
        Epoch = epoch;
        DateTime = dateTime;
    }

    /// <summary>Which value the time holds.</summary>
    internal enum Form
    {
        None,
        Instant,
        Date,
        Epoch,
        DateTime,
    }

    internal Form Kind { get; }

    internal DateTimeOffset Instant { get; }

    internal DateOnly Date { get; }

    internal long Epoch { get; }

    internal DateTime DateTime { get; }

    /// <summary>An instant, with its own offset.</summary>
    /// <param name="value">The instant.</param>
    public static implicit operator TimeInput(DateTimeOffset value) => new(Form.Instant, value, default, 0, default);

    /// <summary>A date: 00:00 IST (UTC+05:30) that day.</summary>
    /// <param name="value">The date.</param>
    public static implicit operator TimeInput(DateOnly value) => new(Form.Date, default, value, 0, default);

    /// <summary>Epoch seconds, sent as they are.</summary>
    /// <param name="value">Seconds since 1970-01-01T00:00:00Z.</param>
    public static implicit operator TimeInput(long value) => new(Form.Epoch, default, default, value, default);

    /// <summary>Epoch seconds, sent as they are.</summary>
    /// <param name="value">Seconds since 1970-01-01T00:00:00Z.</param>
    public static implicit operator TimeInput(int value) => new(Form.Epoch, default, default, value, default);

    /// <summary>
    /// A <see cref="DateTime"/>: accepted only with <see cref="DateTimeKind.Utc"/>; any other kind is refused on field
    /// <c>time</c> when the request is made.
    /// </summary>
    /// <param name="value">The date and time.</param>
    public static implicit operator TimeInput(DateTime value) => new(Form.DateTime, default, default, 0, value);

    /// <summary>Not supported: a time is never taken from a fractional number. Use epoch seconds as a <see cref="long"/>.</summary>
    /// <param name="value">Not used.</param>
    [Obsolete("A time is never taken from a fractional number: pass epoch seconds as a long, or a DateTimeOffset.", error: true)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static explicit operator TimeInput(double value) => throw new NotSupportedException();

    /// <summary>Not supported: a time is never taken from a fractional number. Use epoch seconds as a <see cref="long"/>.</summary>
    /// <param name="value">Not used.</param>
    [Obsolete("A time is never taken from a fractional number: pass epoch seconds as a long, or a DateTimeOffset.", error: true)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static explicit operator TimeInput(float value) => throw new NotSupportedException();

    /// <summary>Not supported: a time is never taken from a fractional number. Use epoch seconds as a <see cref="long"/>.</summary>
    /// <param name="value">Not used.</param>
    [Obsolete("A time is never taken from a fractional number: pass epoch seconds as a long, or a DateTimeOffset.", error: true)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static explicit operator TimeInput(decimal value) => throw new NotSupportedException();
}

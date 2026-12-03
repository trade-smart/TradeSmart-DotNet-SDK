namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The reconnect back-off and budget (contract §9.5): before attempt <c>n</c> (0-based) the delay is
/// <c>min(cap, base · 2^n) · (0.5 + U/2)</c>, and at most <c>reconnect_max_attempts</c> consecutive attempts are made
/// (<see langword="null"/>: unlimited). Not thread-safe: the engine uses it under its lock.
/// </summary>
/// <param name="maxAttempts"><c>reconnect_max_attempts</c>, or <see langword="null"/> for unlimited.</param>
/// <param name="baseSeconds"><c>reconnect_backoff_base</c>.</param>
/// <param name="capSeconds"><c>reconnect_backoff_cap</c>.</param>
/// <param name="random">The jitter <c>U</c> in <c>[0, 1)</c>.</param>
internal sealed class ReconnectPolicy(int? maxAttempts, double baseSeconds, double capSeconds, Func<double> random)
{
    /// <summary>The attempts made since the last reset.</summary>
    public int Attempts { get; private set; }

    /// <summary>Whether another attempt is allowed.</summary>
    public bool HasAttemptsLeft => maxAttempts is not { } limit || Attempts < limit;

    /// <summary>The delay before attempt <paramref name="attempt"/>, in seconds (the exponent is bounded, never overflowing).</summary>
    public static double DelaySeconds(int attempt, double baseSeconds, double capSeconds, double u)
    {
        double ceiling = Math.Min(capSeconds, baseSeconds * Math.Pow(2, Math.Min(attempt, 1100)));
        return ceiling * (0.5 + (u / 2));
    }

    /// <summary>The delay before the next attempt, cut to what a timer holds.</summary>
    public TimeSpan NextDelay() => Durations.Of(DelaySeconds(Attempts, baseSeconds, capSeconds, random()));

    /// <summary>Counts one attempt.</summary>
    /// <returns>The attempts made, this one included.</returns>
    public int RecordAttempt()
    {
        if (Attempts < int.MaxValue)
        {
            Attempts++;
        }

        return Attempts;
    }

    /// <summary>A connection held (2 × heartbeat): the budget is full again.</summary>
    public void Reset() => Attempts = 0;
}

/// <summary>Seconds as a <see cref="TimeSpan"/> a timer accepts.</summary>
internal static class Durations
{
    /// <summary>The longest due time a timer accepts (<c>uint.MaxValue - 1</c> milliseconds, about 49.7 days).</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1.0);

    /// <summary>
    /// <paramref name="seconds"/>, at least one tick and at most <see cref="Longest"/> (configuration values are finite
    /// and positive; a huge one saturates instead of overflowing).
    /// </summary>
    public static TimeSpan Of(double seconds)
    {
        if (!(seconds < Longest.TotalSeconds))
        {
            return Longest;
        }

        return seconds * TimeSpan.TicksPerSecond < 1 ? TimeSpan.FromTicks(1) : TimeSpan.FromSeconds(seconds);
    }
}

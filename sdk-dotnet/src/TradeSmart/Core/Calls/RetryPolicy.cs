using System.Globalization;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>
/// Read retries (contract §5.1): which failures are retried, how often, and the delay before each retry. Shared by the
/// blocking and async paths, which differ only in how they wait (<see cref="ISleeper"/>); thread-safe.
/// </summary>
/// <remarks>
/// A read is retried after a transport failure that maps to <c>NetworkException</c> or <c>RequestTimeoutException</c>
/// (every kind from <see cref="FailureKind.ConnectError"/> to <see cref="FailureKind.DecodingError"/>, and
/// <see cref="FailureKind.Network"/> / <see cref="FailureKind.RequestTimeout"/>), a server 429
/// (<see cref="FailureKind.RateLimit"/>) or a <see cref="FailureKind.Server"/> error, while
/// <c>attempt &lt; max_retries</c>. A state-changing call is never retried (§5.2), nor is an error raised by the
/// caller's own hook or handler, a cancellation, or the client-side rate limiter's refusal (§3.4). The delay before
/// retry <c>attempt</c> (0-based) is a finite <c>Retry-After</c> clamped to <c>[0, backoff_cap]</c> without jitter,
/// else <c>min(cap, base · 2^attempt) · (0.5 + U/2)</c> with <c>U</c> uniform in [0, 1).
/// </remarks>
internal sealed partial class RetryPolicy
{
    private readonly int _maxRetries;
    private readonly TimeSpan _base;
    private readonly TimeSpan _cap;
    private readonly Func<double> _uniform;

    /// <summary>A policy with the configuration's retry settings and a thread-safe random source.</summary>
    /// <param name="config">A validated configuration: <c>MaxRetries</c>, <c>BackoffBase</c>, <c>BackoffCap</c>.</param>
    public RetryPolicy(ClientConfig config)
        : this(config, Random.Shared.NextDouble)
    {
    }

    /// <summary>A policy with an injected random source (tests pin the jitter).</summary>
    /// <param name="config">A validated configuration: <c>MaxRetries</c>, <c>BackoffBase</c>, <c>BackoffCap</c>.</param>
    /// <param name="uniform">Gives <c>U</c>, uniform in [0, 1); called from any thread.</param>
    public RetryPolicy(ClientConfig config, Func<double> uniform)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(uniform);
        _maxRetries = config.MaxRetries;
        _base = Seconds(config.BackoffBase) ?? throw new ArgumentException("backoff_base must be finite", nameof(config));
        _cap = Seconds(config.BackoffCap) ?? throw new ArgumentException("backoff_cap must be finite", nameof(config));
        _uniform = uniform;
    }

    /// <summary>Whether a read that failed with <paramref name="kind"/> may be retried (attempts permitting).</summary>
    /// <param name="kind">What the attempt failed with.</param>
    /// <returns><see langword="true"/> for the network, timeout, server 429 and server-error kinds.</returns>
    public static bool IsRetried(FailureKind kind) => kind is FailureKind.ConnectError
        or FailureKind.ConnectTimeout
        or FailureKind.PoolTimeout
        or FailureKind.ReadTimeout
        or FailureKind.WriteTimeout
        or FailureKind.ConnectionReset
        or FailureKind.RemoteProtocolError
        or FailureKind.DecodingError
        or FailureKind.Network
        or FailureKind.RequestTimeout
        or FailureKind.RateLimit
        or FailureKind.Server;

    /// <summary>Whether to retry after a failed attempt, and after how long.</summary>
    /// <param name="attempt">The failed attempt, 0-based (the first call is attempt 0).</param>
    /// <param name="retryAfter">The failure's <c>Retry-After</c> (a server 429), or <see langword="null"/>.</param>
    /// <param name="kind">What the attempt failed with.</param>
    /// <param name="stateChanging">Whether the call is state-changing; such a call is never retried (§5.2).</param>
    /// <returns>The delay before the next attempt, or <see langword="null"/> when the failure is final.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="attempt"/> is negative.</exception>
    public TimeSpan? Next(int attempt, TimeSpan? retryAfter, FailureKind kind, bool stateChanging)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attempt);
        if (stateChanging || attempt >= _maxRetries || !IsRetried(kind))
        {
            return null;
        }

        return Delay(attempt, retryAfter);
    }

    /// <summary>The delay before retry <paramref name="attempt"/>.</summary>
    /// <param name="attempt">0-based.</param>
    /// <param name="retryAfter">A <c>Retry-After</c>, or <see langword="null"/> for the back-off schedule.</param>
    /// <returns>
    /// <paramref name="retryAfter"/> clamped to <c>[0, cap]</c> (a negative value means "now"), else the jittered
    /// back-off: at least half of <c>min(cap, base · 2^attempt)</c> and strictly below it.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="attempt"/> is negative.</exception>
    public TimeSpan Delay(int attempt, TimeSpan? retryAfter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attempt);
        if (retryAfter is { } after)
        {
            return after <= TimeSpan.Zero ? TimeSpan.Zero : after > _cap ? _cap : after;
        }

        // In ticks, as doubles: base * 2^attempt may be infinite, and min() then gives the cap.
        double ceiling = Math.Min(_cap.Ticks, _base.Ticks * Math.ScaleB(1.0, attempt));
        long ceilingTicks = Ticks(ceiling);
        long delay = Ticks(Math.Floor(ceiling * (0.5 + (_uniform() / 2))));
        // A U just below 1 can round the factor up to exactly 1; the bound is exclusive.
        if (ceilingTicks > 0 && delay >= ceilingTicks)
        {
            delay = ceilingTicks - 1;
        }

        return TimeSpan.FromTicks(delay);
    }

    /// <summary>
    /// The <c>Retry-After</c> of a response: read only on an HTTP 429, only as a finite decimal number of seconds in
    /// ASCII digits (surrounding whitespace ignored, sign kept). An HTTP date, <c>nan</c>, <c>inf</c>, a value too
    /// large for a <see cref="double"/>, or any other text gives <see langword="null"/>.
    /// </summary>
    /// <param name="httpStatus">The response status.</param>
    /// <param name="header">The header value, or <see langword="null"/> when absent.</param>
    /// <returns>The wait (possibly negative), or <see langword="null"/>.</returns>
    public static TimeSpan? RetryAfterHeader(int httpStatus, string? header)
    {
        if (httpStatus != 429 || header is null)
        {
            return null;
        }

        string text = Whitespace.Strip(header);
        if (!DecimalSeconds().IsMatch(text))
        {
            return null;
        }

        double seconds = double.Parse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture);
        return Seconds(seconds);
    }

    /// <summary>
    /// <paramref name="seconds"/> as a <see cref="TimeSpan"/>, to the nearest tick, saturating at
    /// <see cref="TimeSpan.MaxValue"/> / <see cref="TimeSpan.MinValue"/>; <see langword="null"/> for NaN or an
    /// infinity (which never stands for a wait, §5.1).
    /// </summary>
    /// <param name="seconds">A number of seconds.</param>
    /// <returns>The duration, or <see langword="null"/>.</returns>
    public static TimeSpan? Seconds(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return null;
        }

        return TimeSpan.FromTicks(Ticks(Math.Round(seconds * TimeSpan.TicksPerSecond, MidpointRounding.ToEven)));
    }

    /// <summary>A whole number of ticks held in a double, saturated to the <see cref="long"/> range.</summary>
    private static long Ticks(double ticks) => ticks >= long.MaxValue ? long.MaxValue
        : ticks <= long.MinValue ? long.MinValue
        : (long)ticks;

    /// <summary>A decimal number: optional sign, ASCII digits with an optional point, optional exponent.</summary>
    [GeneratedRegex(@"\A[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalSeconds();
}

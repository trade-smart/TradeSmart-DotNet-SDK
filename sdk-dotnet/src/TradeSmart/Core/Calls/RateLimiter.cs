using System.Collections.Frozen;
using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>
/// The client-side rate limits of one client (contract §3.4): a sliding window per group, one state shared by every
/// thread and by the blocking and async forms.
/// </summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Group</term><description>Limits</description></listheader>
/// <item><term><c>orders</c> (<c>PlaceOrder</c>, <c>PlaceMultiOrder</c>, <c>ModifyOrder</c>, <c>CancelOrder</c>, <c>ExitSNOOrder</c>)</term>
/// <description><c>OrderRateLimitPerSecond</c> / 1 s and <c>OrderRateLimitPerMinute</c> / 60 s</description></item>
/// <item><term><c>quotes</c> (<c>GetQuotes</c>, <c>GetQuotesMultiple</c>)</term>
/// <description>100 / 1 s and 1000 / 60 s</description></item>
/// <item><term><c>tpseries</c> (<c>TPSeries</c>)</term><description>100 / 1 s and 1000 / 60 s</description></item>
/// <item><term><c>option_chain</c> (<c>GetOptionChain</c>)</term>
/// <description>5 / 1 s and 60 / 60 s (fixed, not a setting)</description></item>
/// </list>
/// <para>
/// A call is recorded only when it is allowed. In <c>wait</c> mode the caller waits until the windows allow it; for
/// the orders group the total wait of one call is capped at <c>OrderRateLimitMaxWait</c>, beyond which
/// <see cref="RateLimitException"/> is thrown (with <see cref="RateLimitException.RetryAfter"/> the wait, no HTTP
/// status) and nothing is recorded. In <c>raise</c> mode the exception is thrown at once. The lock is held only while
/// a window is checked, never while waiting. A cancellation before or during the wait throws
/// <see cref="OperationCanceledException"/> and records nothing. Time is the <see cref="TimeProvider"/>'s monotonic
/// timestamp; the waits go through an <see cref="ISleeper"/> (by default the provider's own timers).
/// </para>
/// </remarks>
internal sealed class RateLimiter
{
    private readonly FrozenDictionary<string, Group> _groups;
    private readonly bool _raise;
    private readonly long _ordersMaxWait;
    private readonly TimeProvider _time;
    private readonly ISleeper _sleeper;
    private readonly SdkLog _log;

    /// <summary>A limiter for one client, waiting on <paramref name="time"/>'s timers.</summary>
    /// <param name="config">A validated configuration: the order limits, the mode and the orders' maximum wait.</param>
    /// <param name="time">The clock (<see cref="TimeProvider.System"/> outside tests).</param>
    public RateLimiter(ClientConfig config, TimeProvider time)
        : this(config, time, new TimeProviderSleeper(time))
    {
    }

    /// <summary>A limiter for one client with its own way of waiting.</summary>
    /// <param name="config">A validated configuration: the order limits, the mode and the orders' maximum wait.</param>
    /// <param name="time">The clock.</param>
    /// <param name="sleeper">How to wait.</param>
    /// <param name="log">Where each wait is logged (Debug, <c>tradesmart.transport</c>); <see langword="null"/> logs nothing.</param>
    public RateLimiter(ClientConfig config, TimeProvider time, ISleeper sleeper, SdkLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(sleeper);
        _time = time;
        _sleeper = sleeper;
        _log = log ?? SdkLog.None;
        _raise = config.RateLimitMode == "raise";

        long second = time.TimestampFrequency;
        long minute = checked(60 * second);
        _ordersMaxWait = Timestamp(config.OrderRateLimitMaxWait, second);
        _groups = new Dictionary<string, Group>(StringComparer.Ordinal)
        {
            [RequestNames.OrdersGroup] = new(
                RequestNames.OrdersGroup,
                capped: true,
                new Window(config.OrderRateLimitPerSecond, second, "second"),
                new Window(config.OrderRateLimitPerMinute, minute, "minute")),
            [RequestNames.QuotesGroup] = new(
                RequestNames.QuotesGroup, capped: false, new Window(100, second, "second"), new Window(1000, minute, "minute")),
            [RequestNames.TpSeriesGroup] = new(
                RequestNames.TpSeriesGroup, capped: false, new Window(100, second, "second"), new Window(1000, minute, "minute")),
            [RequestNames.OptionChainGroup] = new(
                RequestNames.OptionChainGroup, capped: false, new Window(5, second, "second"), new Window(60, minute, "minute")),
        }.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// Takes a slot in <paramref name="rateGroup"/>, blocking the calling thread while it waits (never on a
    /// <see cref="Task"/>). Called before every attempt, retries included.
    /// </summary>
    /// <param name="rateGroup">
    /// A group of <see cref="RequestNames"/>, or <see langword="null"/> for an endpoint without a limit (no wait).
    /// </param>
    /// <param name="endpoint">The endpoint name (<c>PlaceOrder</c>), for the exception.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="RateLimitException">
    /// <c>raise</c> mode, or an order that would wait longer than <c>OrderRateLimitMaxWait</c> in total; nothing is
    /// recorded.
    /// </exception>
    /// <exception cref="OperationCanceledException">Cancelled before or during the wait; nothing is recorded.</exception>
    /// <exception cref="ArgumentException">An unknown group.</exception>
    public void Acquire(string? rateGroup, string endpoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TurnOf(rateGroup, endpoint) is not { } turn)
        {
            return;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (turn.TryTake() is not { } wait)
            {
                return;
            }

            _sleeper.Sleep(wait, cancellationToken);
        }
    }

    /// <summary>The async form of <see cref="Acquire"/>: the same rules and the same state, waiting without a thread.</summary>
    /// <param name="rateGroup">
    /// A group of <see cref="RequestNames"/>, or <see langword="null"/> for an endpoint without a limit (no wait).
    /// </param>
    /// <param name="endpoint">The endpoint name (<c>PlaceOrder</c>), for the exception.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Completes once the slot is taken.</returns>
    /// <exception cref="RateLimitException">As <see cref="Acquire"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before or during the wait; nothing is recorded.</exception>
    /// <exception cref="ArgumentException">An unknown group.</exception>
    public async ValueTask AcquireAsync(string? rateGroup, string endpoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TurnOf(rateGroup, endpoint) is not { } turn)
        {
            return;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (turn.TryTake() is not { } wait)
            {
                return;
            }

            await _sleeper.SleepAsync(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// How long until <paramref name="n"/> more calls fit the <paramref name="window"/>-long limit of
    /// <paramref name="rateGroup"/> (contract §5.7: <c>PlaceSlicedOrder</c> checks the per-minute window before its
    /// first slice; Python <c>RateLimiter.wait_for</c>). Read only: nothing is recorded and nothing waits.
    /// </summary>
    /// <param name="rateGroup">
    /// A group of <see cref="RequestNames"/>, or <see langword="null"/> for an endpoint without a limit (then zero).
    /// </param>
    /// <param name="n">How many calls, at least 1.</param>
    /// <param name="window">The length of one of the group's windows, such as 60 seconds.</param>
    /// <returns>
    /// <see cref="TimeSpan.Zero"/> when they fit now, the wait otherwise, or <see langword="null"/> when
    /// <paramref name="n"/> is more than the window allows (they never fit).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="n"/> is below 1.</exception>
    /// <exception cref="ArgumentException">An unknown group, or a window the group does not have.</exception>
    public TimeSpan? WaitFor(string? rateGroup, int n, TimeSpan window)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 1);
        if (rateGroup is null)
        {
            return TimeSpan.Zero;
        }

        if (!_groups.TryGetValue(rateGroup, out Group? group))
        {
            throw new ArgumentException("unknown rate limit group: " + rateGroup, nameof(rateGroup));
        }

        long frequency = _time.TimestampFrequency;
        Int128 units = (Int128)window.Ticks * frequency / TimeSpan.TicksPerSecond;
        Window limit = group.WindowOf(units)
            ?? throw new ArgumentException("no rate limit with a window of " + window, nameof(window));
        return n > limit.Count ? null : Duration(group.WaitFor(_time, n, limit));
    }

    /// <summary>Seconds (finite, at least 0) as a number of timestamp units, saturating.</summary>
    private static long Timestamp(double seconds, long frequency)
    {
        double units = Math.Round(seconds * frequency, MidpointRounding.ToEven);
        return units >= long.MaxValue ? long.MaxValue : (long)units;
    }

    private Turn? TurnOf(string? rateGroup, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (rateGroup is null)
        {
            return null;
        }

        if (!_groups.TryGetValue(rateGroup, out Group? group))
        {
            throw new ArgumentException("unknown rate limit group: " + rateGroup, nameof(rateGroup));
        }

        return new Turn(this, group, endpoint);
    }

    /// <summary>
    /// DEBUG <c>&lt;Endpoint&gt;: client-side rate limit &lt;group&gt; (&lt;N&gt; per &lt;unit&gt;); waiting &lt;ms&gt; ms</c>
    /// (<c>tradesmart.transport</c>), once for each wait, just before it: the window that refused and the wait.
    /// </summary>
    private void LogWait(string endpoint, Group group, Window window, TimeSpan wait)
    {
        if (!_log.IsEnabled(LogCategory.Transport, LogLevel.Debug))
        {
            return;
        }

        _log.Write(
            LogCategory.Transport,
            LogLevel.Debug,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{endpoint}: client-side rate limit {group.Name}{window.Describe()}; waiting {SdkLog.WaitMilliseconds(wait)} ms"));
    }

    /// <summary>A timestamp-unit duration as a <see cref="TimeSpan"/>, rounded up to a whole tick, saturating.</summary>
    private TimeSpan Duration(long units)
    {
        long frequency = _time.TimestampFrequency;
        Int128 ticks = (((Int128)units * TimeSpan.TicksPerSecond) + frequency - 1) / frequency;
        return ticks >= long.MaxValue ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>At most <paramref name="Count"/> calls in any <paramref name="Length"/>-long window (timestamp units).</summary>
    private sealed record Window(int Count, long Length, string Unit)
    {
        /// <summary>The message suffix that names the window, such as <c>" (10 per second)"</c>.</summary>
        public string Describe() => $" ({Count} per {Unit})";
    }

    /// <summary>Why a call must wait: how long (timestamp units), which window refused, and when the check ran.</summary>
    private readonly record struct Refusal(long Now, long Wait, Window Window);

    /// <summary>One group: its windows and the instants of its most recent calls.</summary>
    private sealed class Group
    {
        private readonly Lock _lock = new();
        private readonly Window[] _windows;

        // A ring of the most recent call timestamps, as long as the largest window count.
        private readonly long[] _stamps;
        private int _next;
        private int _size;

        public Group(string name, bool capped, params Window[] windows)
        {
            Name = name;
            Capped = capped;
            _windows = windows;
            _stamps = new long[windows.Max(w => w.Count)];
        }

        public string Name { get; }

        /// <summary>Whether a call's total wait is capped at <c>OrderRateLimitMaxWait</c> (the orders group).</summary>
        public bool Capped { get; }

        /// <summary>
        /// Records a call now and returns <see langword="null"/>, or returns how long to wait (recording nothing). The
        /// clock is read under the lock, so the recorded instants are in order.
        /// </summary>
        public Refusal? TryAcquire(TimeProvider time)
        {
            lock (_lock)
            {
                long now = time.GetTimestamp();
                long wait = 0;
                Window? refusing = null;
                foreach (Window window in _windows)
                {
                    if (_size < window.Count)
                    {
                        continue;
                    }

                    long oldest = _stamps[(_next - window.Count + _stamps.Length) % _stamps.Length];
                    if (now - oldest < window.Length)
                    {
                        long needed = oldest + window.Length - now;
                        if (needed > wait)
                        {
                            wait = needed;
                            refusing = window;
                        }
                    }
                }

                if (refusing is not null)
                {
                    return new Refusal(now, wait, refusing);
                }

                _stamps[_next] = now;
                _next = (_next + 1) % _stamps.Length;
                if (_size < _stamps.Length)
                {
                    _size++;
                }

                return null;
            }
        }

        /// <summary>The window <paramref name="length"/> timestamp units long, or <see langword="null"/>.</summary>
        public Window? WindowOf(Int128 length) => Array.Find(_windows, w => w.Length == length);

        /// <summary>
        /// Timestamp units until <paramref name="n"/> (at most <paramref name="window"/>'s count) more calls fit
        /// <paramref name="window"/>; records nothing. Of the calls still inside the window, oldest first, the first
        /// <c>active - (count - n)</c> must leave it.
        /// </summary>
        public long WaitFor(TimeProvider time, int n, Window window)
        {
            lock (_lock)
            {
                long now = time.GetTimestamp();
                var active = new List<long>(_size);
                for (int i = 0; i < _size; i++)
                {
                    long stamp = _stamps[(_next - _size + i + _stamps.Length) % _stamps.Length];
                    if (now - stamp < window.Length)
                    {
                        active.Add(stamp);
                    }
                }

                int mustExpire = active.Count - (window.Count - n);
                return mustExpire <= 0 ? 0 : Math.Max(0, active[mustExpire - 1] + window.Length - now);
            }
        }
    }

    /// <summary>One call's tries at a group's limits; used by one caller at a time (its tries follow each other).</summary>
    private sealed class Turn(RateLimiter limiter, Group group, string endpoint)
    {
        private bool _refused;
        private long _deadline;

        /// <summary>Takes a slot now (<see langword="null"/>), or says how long to wait before the next try.</summary>
        /// <exception cref="RateLimitException">
        /// <c>raise</c> mode, or an order that would wait beyond <c>OrderRateLimitMaxWait</c> since its first refusal.
        /// </exception>
        public TimeSpan? TryTake()
        {
            if (group.TryAcquire(limiter._time) is not { } refusal)
            {
                return null;
            }

            if (!_refused)
            {
                _deadline = SaturatingAdd(refusal.Now, limiter._ordersMaxWait);
                _refused = true;
            }

            if (limiter._raise || (group.Capped && refusal.Wait > _deadline - refusal.Now))
            {
                throw new RateLimitException(
                    "client-side rate limit for " + group.Name + refusal.Window.Describe(),
                    endpoint,
                    httpStatus: null,
                    emsg: null,
                    requestTime: null,
                    raw: null,
                    retryAfter: limiter.Duration(refusal.Wait));
            }

            TimeSpan wait = limiter.Duration(refusal.Wait);
            limiter.LogWait(endpoint, group, refusal.Window, wait);
            return wait;
        }

        private static long SaturatingAdd(long a, long b)
        {
            long sum = unchecked(a + b);
            // Overflow only when both have the same sign and the sum's sign differs.
            return ((a ^ sum) & (b ^ sum)) < 0 ? (a < 0 ? long.MinValue : long.MaxValue) : sum;
        }
    }
}

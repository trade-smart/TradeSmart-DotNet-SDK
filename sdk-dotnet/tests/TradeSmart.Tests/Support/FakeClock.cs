namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// A <see cref="TimeProvider"/> that moves only when a test calls <see cref="Advance"/>. The local time zone is UTC, so
/// nothing depends on the machine's zone. Its timers (<see cref="CreateTimer"/>, and so
/// <c>Task.Delay(delay, clock)</c>) are fake too: a timer fires only inside <see cref="Advance"/>, on the test's
/// thread, once the clock reaches its due time; a due time of zero fires at the next <see cref="Advance"/> (also
/// <c>Advance(TimeSpan.Zero)</c>).
/// </summary>
internal sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private readonly List<FakeTimer> _timers = [];
    private DateTimeOffset _now = start;
    private long _ticks;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>How many timers are waiting to fire (created, not disposed, not stopped, not spent).</summary>
    public int PendingTimers
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// Waits (in real time, at most <paramref name="timeout"/>, 10 s by default) until at least
    /// <paramref name="count"/> timers are pending: another thread has started waiting on the clock.
    /// </summary>
    /// <exception cref="TimeoutException">They did not appear in time.</exception>
    public void WaitForTimers(int count, TimeSpan? timeout = null)
    {
        if (!SpinWait.SpinUntil(() => PendingTimers >= count, timeout ?? DefaultWait))
        {
            throw new TimeoutException($"expected {count} pending timer(s), found {PendingTimers}");
        }
    }

    /// <summary>Moves the clock on by <paramref name="step"/>, then fires every timer now due, earliest first.</summary>
    public void Advance(TimeSpan step)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(step, TimeSpan.Zero);
        lock (_gate)
        {
            _now += step;
            _ticks += step.Ticks;
        }

        while (NextDue() is { } due)
        {
            due.Callback(due.State);
        }
    }

    /// <summary>Takes the earliest due timer off the list (or moves a periodic one to its next due time).</summary>
    private FakeTimer? NextDue()
    {
        lock (_gate)
        {
            FakeTimer? earliest = null;
            foreach (FakeTimer timer in _timers)
            {
                if (timer.DueTicks <= _ticks && (earliest is null || timer.DueTicks < earliest.DueTicks))
                {
                    earliest = timer;
                }
            }

            if (earliest is not null)
            {
                if (earliest.PeriodTicks > 0)
                {
                    earliest.DueTicks += earliest.PeriodTicks;
                }
                else
                {
                    _timers.Remove(earliest);
                }
            }

            return earliest;
        }
    }

    private sealed class FakeTimer(FakeClock clock, TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;

        public TimerCallback Callback { get; } = callback;

        public object? State { get; } = state;

        public long DueTicks { get; set; }

        public long PeriodTicks { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                if (_disposed)
                {
                    return false;
                }

                clock._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    return true;
                }

                ArgumentOutOfRangeException.ThrowIfLessThan(dueTime, TimeSpan.Zero);
                DueTicks = clock._ticks + dueTime.Ticks;
                PeriodTicks = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                clock._timers.Add(this);
                return true;
            }
        }

        public void Dispose()
        {
            lock (clock._gate)
            {
                _disposed = true;
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

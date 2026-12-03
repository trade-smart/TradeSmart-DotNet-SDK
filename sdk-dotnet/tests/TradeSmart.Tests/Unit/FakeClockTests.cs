using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class FakeClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 3, 45, 0, TimeSpan.Zero);

    [Fact]
    public void NowStaysWhereItWasSetUntilAdvanced()
    {
        var clock = new FakeClock(Start);

        Assert.Equal(Start, clock.GetUtcNow());
        clock.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(Start.AddSeconds(90), clock.GetUtcNow());
    }

    [Fact]
    public void TimestampsFollowTheClock()
    {
        var clock = new FakeClock(Start);
        long before = clock.GetTimestamp();

        clock.Advance(TimeSpan.FromMilliseconds(250));

        Assert.Equal(TimeSpan.FromMilliseconds(250), clock.GetElapsedTime(before));
    }

    [Fact]
    public void AdvanceRefusesANegativeStep()
    {
        var clock = new FakeClock(Start);

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromTicks(-1)));
    }

    [Fact]
    public void ATimerFiresOnlyWhenTheClockReachesItsDueTime()
    {
        var clock = new FakeClock(Start);
        int fired = 0;
        using ITimer timer = clock.CreateTimer(
            _ => Interlocked.Increment(ref fired), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);

        Assert.Equal(1, clock.PendingTimers);
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Equal(0, fired);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, fired);
        Assert.Equal(0, clock.PendingTimers);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void APeriodicTimerFiresOncePerPeriodPassed()
    {
        var clock = new FakeClock(Start);
        int fired = 0;
        using ITimer timer = clock.CreateTimer(
            _ => Interlocked.Increment(ref fired), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        clock.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(3, fired);
        Assert.Equal(1, clock.PendingTimers);
    }

    [Fact]
    public void ADisposedOrStoppedTimerNeverFires()
    {
        var clock = new FakeClock(Start);
        int fired = 0;
        ITimer disposed = clock.CreateTimer(
            _ => Interlocked.Increment(ref fired), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        using ITimer stopped = clock.CreateTimer(
            _ => Interlocked.Increment(ref fired), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        disposed.Dispose();
        Assert.True(stopped.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(0, fired);
        Assert.Equal(0, clock.PendingTimers);
        Assert.False(disposed.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public async Task TaskDelayOnTheClockCompletesWhenTheClockIsAdvanced()
    {
        var clock = new FakeClock(Start);

        var delay = Task.Delay(TimeSpan.FromSeconds(30), clock, TestContext.Current.CancellationToken);
        Assert.False(delay.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(30));

        await delay.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void WaitForTimersReturnsOnceEnoughTimersArePending()
    {
        var clock = new FakeClock(Start);
        using ITimer timer = clock.CreateTimer(_ => { }, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        clock.WaitForTimers(1);
        Assert.Throws<TimeoutException>(() => clock.WaitForTimers(2, TimeSpan.FromMilliseconds(50)));
    }
}

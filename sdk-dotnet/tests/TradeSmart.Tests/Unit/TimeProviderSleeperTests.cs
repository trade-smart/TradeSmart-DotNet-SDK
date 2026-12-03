using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The SDK's real waits (<see cref="TimeProviderSleeper"/>): both forms wait on the <see cref="TimeProvider"/>'s
/// timer, so a <see cref="FakeClock"/> drives them without any real sleeping, and a cancellation ends them at once.
/// </summary>
public sealed class TimeProviderSleeperTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 4, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    [Fact]
    public void TheBlockingWaitEndsWhenTheClockReachesItsEnd()
    {
        var clock = new FakeClock(Start);
        var sleeper = new TimeProviderSleeper(clock);

        Thread waiter = Run(() => sleeper.Sleep(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), out Func<Exception?> error);
        clock.WaitForTimers(1);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(waiter.IsAlive);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(waiter.Join(Generous));
        Assert.Null(error());
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task TheAsyncWaitEndsWhenTheClockReachesItsEnd()
    {
        var clock = new FakeClock(Start);
        var sleeper = new TimeProviderSleeper(clock);

        Task wait = sleeper.SleepAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).AsTask();
        clock.WaitForTimers(1);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.False(wait.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));

        await wait.WaitAsync(Generous, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void CancellingTheBlockingWaitThrowsAndStopsTheTimer()
    {
        var clock = new FakeClock(Start);
        var sleeper = new TimeProviderSleeper(clock);
        using var cts = new CancellationTokenSource();

        Thread waiter = Run(() => sleeper.Sleep(TimeSpan.FromSeconds(60), cts.Token), out Func<Exception?> error);
        clock.WaitForTimers(1);
        cts.Cancel();

        Assert.True(waiter.Join(Generous));
        Assert.IsAssignableFrom<OperationCanceledException>(error());
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task CancellingTheAsyncWaitThrowsAndStopsTheTimer()
    {
        var clock = new FakeClock(Start);
        var sleeper = new TimeProviderSleeper(clock);
        using var cts = new CancellationTokenSource();

        Task wait = sleeper.SleepAsync(TimeSpan.FromSeconds(60), cts.Token).AsTask();
        clock.WaitForTimers(1);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(Generous, TestContext.Current.CancellationToken));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task AnAlreadyCancelledTokenThrowsAtOnceInBothForms()
    {
        var sleeper = new TimeProviderSleeper(new FakeClock(Start));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Assert.ThrowsAny<OperationCanceledException>(() => sleeper.Sleep(TimeSpan.FromSeconds(1), cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => sleeper.Sleep(TimeSpan.Zero, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sleeper.SleepAsync(TimeSpan.FromSeconds(1), cts.Token).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sleeper.SleepAsync(TimeSpan.Zero, cts.Token).AsTask());
    }

    [Fact]
    public async Task AZeroOrNegativeWaitReturnsAtOnceWithoutATimer()
    {
        var clock = new FakeClock(Start);
        var sleeper = new TimeProviderSleeper(clock);

        sleeper.Sleep(TimeSpan.Zero, TestContext.Current.CancellationToken);
        sleeper.Sleep(TimeSpan.FromSeconds(-1), TestContext.Current.CancellationToken);
        await sleeper.SleepAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        await sleeper.SleepAsync(TimeSpan.FromSeconds(-1), TestContext.Current.CancellationToken);

        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public void AWaitLongerThanATimerCanHoldIsAccepted()
    {
        var clock = new FakeClock(Start);
        var sleeper = new TimeProviderSleeper(clock);
        using var cts = new CancellationTokenSource();

        // TimeSpan.MaxValue is beyond what a timer accepts; the wait is capped instead of throwing.
        Thread waiter = Run(() => sleeper.Sleep(TimeSpan.MaxValue, cts.Token), out Func<Exception?> error);
        clock.WaitForTimers(1);
        cts.Cancel();

        Assert.True(waiter.Join(Generous));
        Assert.IsAssignableFrom<OperationCanceledException>(error());
    }

    private static Thread Run(Action action, out Func<Exception?> error)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                caught = e;
            }
        })
        { IsBackground = true };
        thread.Start();
        error = () => Volatile.Read(ref caught);
        return thread;
    }
}

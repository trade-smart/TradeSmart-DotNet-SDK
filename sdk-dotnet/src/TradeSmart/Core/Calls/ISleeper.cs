namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>
/// How the SDK waits: the client-side rate-limit wait and the read-retry back-off. Both forms wait on the same clock;
/// tests replace the sleeper (or the <see cref="TimeProvider"/>) so nothing sleeps in real time.
/// </summary>
internal interface ISleeper
{
    /// <summary>
    /// Blocks the calling thread for <paramref name="delay"/>. Never waits on a <see cref="Task"/>, so a caller on a UI
    /// thread (a single-threaded <see cref="SynchronizationContext"/>) cannot deadlock.
    /// </summary>
    /// <param name="delay">How long; zero or less returns at once.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled before or during the wait.</exception>
    void Sleep(TimeSpan delay, CancellationToken cancellationToken);

    /// <summary>Waits for <paramref name="delay"/> without blocking a thread.</summary>
    /// <param name="delay">How long; zero or less completes at once.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <returns>The wait.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled before or during the wait.</exception>
    ValueTask SleepAsync(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>
/// The real waits, driven by a <see cref="TimeProvider"/>'s timer: the blocking form waits on a
/// <see cref="ManualResetEventSlim"/> the timer sets (with the caller's token), the async form is
/// <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)"/>. A <see cref="TimeProvider"/> with fake timers
/// therefore drives both without real sleeping. A wait longer than a timer can hold (about 49.7 days) is cut to that.
/// </summary>
internal sealed class TimeProviderSleeper(TimeProvider time) : ISleeper
{
    /// <summary>The longest due time a timer accepts (<c>uint.MaxValue - 1</c> milliseconds).</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1.0);

    /// <inheritdoc/>
    public void Sleep(TimeSpan delay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        // The timer is disposed before the event (reverse declaration order); a callback already running then may
        // find the event disposed, which Wake ignores.
        using var done = new ManualResetEventSlim(false);
        using ITimer timer = time.CreateTimer(Wake, done, Cap(delay), Timeout.InfiniteTimeSpan);
        done.Wait(cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask SleepAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        return delay <= TimeSpan.Zero
            ? ValueTask.CompletedTask
            : new ValueTask(Task.Delay(Cap(delay), time, cancellationToken));
    }

    private static TimeSpan Cap(TimeSpan delay) => delay > Longest ? Longest : delay;

    private static void Wake(object? state)
    {
        try
        {
            ((ManualResetEventSlim)state!).Set();
        }
        catch (ObjectDisposedException)
        {
            // The wait already ended (cancelled) and released the event.
        }
    }
}

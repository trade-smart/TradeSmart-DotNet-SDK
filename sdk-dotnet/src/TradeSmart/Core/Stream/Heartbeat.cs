namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The heartbeat and the liveness watchdog (contract §9.5) of one CONNECTED period, on the engine's
/// <see cref="TimeProvider"/>: a tick every <c>heartbeat_interval</c> (the engine sends <c>{"t":"h"}</c>), and a check
/// that some frame arrived on the watched connection within 2 × <c>heartbeat_interval</c>. Every timer callback hands
/// its work to the thread pool, so a timer thread (or a test's fake clock) never runs engine code.
/// </summary>
/// <param name="time">The timers, and the time the silence is measured on.</param>
/// <param name="interval"><c>heartbeat_interval</c>.</param>
/// <param name="tick">Run every interval while started.</param>
internal sealed class Heartbeat(TimeProvider time, TimeSpan interval, Action tick)
{
    private readonly Lock _gate = new();
    private ITimer? _ticks;
    private ITimer? _watch;
    private int _generation;

    /// <summary>The silence that marks a connection dead: 2 × <c>heartbeat_interval</c> (saturated).</summary>
    public TimeSpan Silence { get; } = interval > Durations.Longest / 2 ? Durations.Longest : interval * 2;

    /// <summary>
    /// Starts the ticks (the first one interval from now) and watches <paramref name="connection"/>: when no frame
    /// arrived for <see cref="Silence"/>, <paramref name="onSilent"/> is called once. Replaces an earlier start.
    /// </summary>
    public void Start(Connection connection, Action<Connection> onSilent)
    {
        lock (_gate)
        {
            StopLocked();
            int generation = ++_generation;
            _ticks = time.CreateTimer(_ => Run(generation, tick), null, interval, interval);
            _watch = time.CreateTimer(
                _ => Run(generation, () => Check(generation, connection, onSilent)), null, Silence, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stops the ticks and the watch (a callback already handed over finds itself stale and does nothing).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        _generation++;
        _ticks?.Dispose();
        _watch?.Dispose();
        _ticks = null;
        _watch = null;
    }

    private void Run(int generation, Action action) =>
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                if (Current(generation))
                {
                    action();
                }
            },
            null);

    private bool Current(int generation)
    {
        lock (_gate)
        {
            return generation == _generation;
        }
    }

    private void Check(int generation, Connection connection, Action<Connection> onSilent)
    {
        if (connection.IsLost)
        {
            return;
        }

        TimeSpan idle = time.GetElapsedTime(connection.LastFrameTimestamp);
        if (idle >= Silence)
        {
            onSilent(connection);
            return;
        }

        lock (_gate)
        {
            if (generation == _generation)
            {
                _watch?.Dispose();
                _watch = time.CreateTimer(
                    _ => Run(generation, () => Check(generation, connection, onSilent)),
                    null,
                    Silence - idle,
                    Timeout.InfiniteTimeSpan);
            }
        }
    }
}

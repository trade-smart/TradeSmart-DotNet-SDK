using TradeSmartOnline.Sdk.Core.Calls;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// An <see cref="ISleeper"/> that never sleeps: it records each wait and moves the <see cref="FakeClock"/> on by it,
/// so a rate-limit or back-off wait is instant and exact. Both forms behave the same (the async one completes at once).
/// Set <see cref="Forbidden"/> to make any wait fail the test.
/// </summary>
internal sealed class AdvancingSleeper(FakeClock clock) : ISleeper
{
    private readonly Lock _gate = new();
    private readonly List<TimeSpan> _waits = [];

    /// <summary>When set, a wait throws <see cref="InvalidOperationException"/> instead of advancing the clock.</summary>
    public bool Forbidden { get; set; }

    /// <summary>Every wait asked for, in order.</summary>
    public IReadOnlyList<TimeSpan> Waits
    {
        get
        {
            lock (_gate)
            {
                return [.. _waits];
            }
        }
    }

    public void Sleep(TimeSpan delay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Forbidden)
        {
            throw new InvalidOperationException("unexpected wait of " + delay);
        }

        lock (_gate)
        {
            _waits.Add(delay);
        }

        clock.Advance(delay);
    }

    public ValueTask SleepAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Sleep(delay, cancellationToken);
        return ValueTask.CompletedTask;
    }
}

using System.Diagnostics.CodeAnalysis;

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// The SDK's connection cap: <c>max_connections</c> permits in front of the handler, which queues a request when every
/// connection is busy and has no queue timeout. Waiting for a permit is the pool wait of contract §3.3;
/// running out of time fails with the <see cref="FailureKind.PoolTimeout"/> kind, which proves nothing was sent. A
/// permit is held from before the request is handed over until its whole response was read.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A SemaphoreSlim whose AvailableWaitHandle is never used holds nothing to release; disposing it "
        + "would make a permit given back after the transport closed throw from a finally block.")]
internal sealed class ConnectionPermits
{
    private readonly SemaphoreSlim _free;

    /// <param name="max">How many requests may be in flight at once (<c>max_connections</c>, at least 1).</param>
    public ConnectionPermits(int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        _free = new SemaphoreSlim(max, max);
    }

    /// <summary>How many permits are free now.</summary>
    public int Available => _free.CurrentCount;

    /// <summary>Waits (blocking) up to <paramref name="wait"/> for a permit.</summary>
    /// <param name="wait">The pool-wait timeout.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The permit; dispose it to give it back.</returns>
    /// <exception cref="TransportFailure">Of kind <see cref="FailureKind.PoolTimeout"/>: no permit came in time.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled while waiting; no permit is taken.</exception>
    public Permit Acquire(TimeSpan wait, CancellationToken cancellationToken)
    {
        if (!_free.Wait(wait, cancellationToken))
        {
            throw PoolTimeout();
        }

        return new Permit(_free);
    }

    /// <summary>Waits without blocking up to <paramref name="wait"/> for a permit; fails as <see cref="Acquire"/> throws.</summary>
    /// <param name="wait">The pool-wait timeout.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The permit; dispose it to give it back.</returns>
    public async Task<Permit> AcquireAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        if (!await _free.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            throw PoolTimeout();
        }

        return new Permit(_free);
    }

    private static TransportFailure PoolTimeout() =>
        TransportFailure.Of(new TimeoutException(), FailureKinds.Phase.Pool);

    /// <summary>One permit; disposing it gives it back once (later calls do nothing).</summary>
    internal sealed class Permit : IDisposable
    {
        private readonly SemaphoreSlim _free;
        private int _released;

        internal Permit(SemaphoreSlim free) => _free = free;

        /// <summary>Gives the permit back. Idempotent.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _free.Release();
            }
        }
    }
}

using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>
/// One option series watched live on a <see cref="TradeSmartStream"/> (contract §9.9), from
/// <see cref="TradeSmartStream.OptionChain"/>: its contracts come from the script master, its prices and open interest
/// from touchline messages. Building, reading, recentring, reconnecting and closing a chain send no REST request; the
/// script-master download is its only HTTP traffic.
/// </summary>
/// <remarks>
/// <para>
/// The window is the <c>Count</c> listed strikes at or below the centre (the listed strike nearest to the requested
/// strike or the underlying's price; equally near, the lower one) and the <c>Count</c> listed strikes above it, each with
/// its CE and PE. The chain holds its window's instruments (and the underlying) next to the stream's own subscriptions:
/// it subscribes only what no one held and unsubscribes only what it held last, and a touchline message of an instrument
/// only chains hold does not reach the stream's own handlers.
/// </para>
/// <para>
/// <see cref="Updated"/> runs on the stream's <c>tradesmart-callbacks</c> thread, after the stream's own handlers when
/// the same message also reaches them; an exception from it goes to <see cref="TradeSmartStream.Error"/>. A row's values
/// are the latest merged values of its instrument; while the handlers are behind, updates of one contract are coalesced
/// to its latest row.
/// </para>
/// <para>
/// <see cref="Dispose"/> (or <see cref="DisposeAsync"/>) stops the updates and releases the chain's instruments; stopping
/// the stream closes its chains without unsubscribing. A closed chain still reads its last values. Thread-safe.
/// </para>
/// </remarks>
public sealed class LiveOptionChain : IDisposable, IAsyncDisposable, IChainOwner
{
    private readonly ChainCore _core;

    internal LiveOptionChain(IChainHost host, ChainCore.Arguments arguments, ChainSeries series, EventHandler<ChainRow>? updated)
    {
        Updated = updated;
        _core = new ChainCore(host, arguments, series, this);
    }

    /// <summary>
    /// A contract's values changed (the sender is this chain), on the stream's <c>tradesmart-callbacks</c> thread. Not
    /// raised once the chain or the stream is closed.
    /// </summary>
    public event EventHandler<ChainRow>? Updated;

    /// <summary>The exchange.</summary>
    public Exchange Exchange => _core.Exchange;

    /// <summary>The symbol as passed (trimmed), the script master's <c>Symbol</c> column.</summary>
    public string Symbol => _core.Symbol;

    /// <summary>The series' expiry.</summary>
    public DateOnly Expiry => _core.Expiry;

    /// <summary>The window's centre (a listed strike), or <see langword="null"/> while the underlying's price is awaited.</summary>
    public decimal? Centre => _core.Centre;

    /// <summary>The window's strikes, ascending; empty while the underlying's price is awaited.</summary>
    public IReadOnlyList<decimal> Strikes => _core.Strikes;

    /// <summary>Whether the chain is closed (disposed, or its stream stopped).</summary>
    public bool IsClosed => _core.IsClosed;

    /// <inheritdoc/>
    bool IChainOwner.HasUpdated => Updated is not null;

    /// <summary>Internals: the shared chain logic.</summary>
    internal ChainCore Core => _core;

    /// <summary>
    /// The window's rows, sorted by strike, then CE before PE: values from the stream's merged touchline values of each
    /// contract (<see langword="null"/> before its first message), <c>UpdatedAt</c> the receive instant (IST) of its last
    /// touchline message.
    /// </summary>
    /// <returns>The rows (read-only).</returns>
    public IReadOnlyList<ChainRow> Rows() => _core.Rows();

    /// <summary>
    /// The current values as an <see cref="OptionChainSnapshot"/>: the contracts with values in <c>Rows</c>, the others
    /// named in <c>Missing</c>; its <c>Tradingsymbol</c> is <see cref="Symbol"/> and <c>FetchedAt</c> the instant of the
    /// read (IST).
    /// </summary>
    /// <returns>The snapshot.</returns>
    public OptionChainSnapshot Snapshot() => _core.Snapshot();

    /// <summary>
    /// Moves the window to <paramref name="strike"/>: reads the script master again (so strikes listed since are used),
    /// subscribes the new contracts first and releases the dropped ones after; contracts in both windows keep their
    /// values. Never sends a REST request.
    /// </summary>
    /// <param name="strike">The new centre.</param>
    /// <exception cref="RequestValidationException"><paramref name="strike"/> is not a finite decimal.</exception>
    /// <exception cref="ArgumentException">The chain's expiry is no longer listed; the chain is unchanged.</exception>
    /// <exception cref="SubscriptionLimitException">More than 1000 subscriptions; nothing is sent and the chain is unchanged.</exception>
    /// <exception cref="TradeSmartException">The chain is closed (also when closed meanwhile), or the script-master download's error.</exception>
    public void Recenter(PriceInput strike) => _core.Recenter(ChainCore.Decimal(strike, "strike"), CancellationToken.None);

    /// <summary><see cref="Recenter"/> with the script master read asynchronously; its errors surface when awaited.</summary>
    /// <param name="strike">The new centre.</param>
    /// <param name="cancellationToken">Cancels the script-master download (the chain is then unchanged).</param>
    /// <returns>Completes once the window has moved.</returns>
    public async Task RecenterAsync(PriceInput strike, CancellationToken cancellationToken = default)
    {
        decimal centre = ChainCore.Decimal(strike, "strike");
        await _core.RecenterAsync(centre, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes the chain: no further <see cref="Updated"/>, then (after a window change in progress) every instrument it
    /// holds is released, unsubscribed when no one else holds it. Idempotent; may be called from an
    /// <see cref="Updated"/> handler.
    /// </summary>
    public void Dispose() => _core.Close();

    /// <summary>As <see cref="Dispose"/>.</summary>
    /// <returns>A completed task.</returns>
    public ValueTask DisposeAsync()
    {
        _core.Close();
        return ValueTask.CompletedTask;
    }

    /// <summary>The exchange, symbol, expiry, centre and whether it is closed.</summary>
    /// <returns><c>LiveOptionChain(exchange=..., symbol=..., expiry=..., centre=..., closed=...)</c>.</returns>
    public override string ToString() => "LiveOptionChain(" + _core.Describe() + ")";

    /// <inheritdoc/>
    void IChainOwner.RaiseUpdated(ChainRow row, Action<Exception> failed)
    {
        if (Updated is not { } handlers)
        {
            return;
        }

        foreach (EventHandler<ChainRow> handler in Delegate.EnumerateInvocationList(handlers))
        {
            if (_core.IsClosed)
            {
                return;
            }

            try
            {
                handler(this, row);
            }
            catch (Exception e) // user code: reported, and the chain goes on
            {
                failed(e);
            }
        }
    }
}

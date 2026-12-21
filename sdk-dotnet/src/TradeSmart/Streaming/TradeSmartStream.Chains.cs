using System.Collections.Concurrent;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>
/// The live option chain (contract §9.9): the factories, the stream's own script master (no REST client), and what the
/// chains reach of the stream.
/// </summary>
public sealed partial class TradeSmartStream
{
    /// <summary>The live option chains of this stream.</summary>
    private readonly ConcurrentDictionary<ChainCore, byte> _chains = new();

    /// <summary>Guards <see cref="_scriptMaster"/> (never held while calling the engine).</summary>
    private readonly Lock _chainSetup = new();

    private ScriptMaster? _scriptMaster;
    private ChainHost? _chainHost;

    private ChainHost Host => _chainHost ??= new ChainHost(this);

    /// <summary>
    /// Watches one option series live (contract §9.9): its contracts from the script master of
    /// <paramref name="exchange"/> (downloaded or reused like the client's, into the same instruments folder), its values
    /// from touchline messages; no REST request is ever sent. Returns once the contracts are read and the first window is
    /// subscribed (with no strike: once the underlying is subscribed, or, when someone already holds it with a known
    /// price, once that first window is). Before <see cref="Start"/> only the subscription list changes, as for
    /// <see cref="SubscribeTouchline"/>.
    /// </summary>
    /// <param name="exchange"><c>NFO</c>, <c>BFO</c>, <c>MCX</c>, <c>CDS</c> or <c>BCD</c>.</param>
    /// <param name="symbol">The script master's <c>Symbol</c> (<c>NIFTY</c>; on BFO the common name, <c>SENSEX</c>, or the code in the file, <c>BSXOPT</c>), compared trimmed and ignoring case.</param>
    /// <param name="parameters">The expiry, strike, count, underlying, automatic recentre and <c>Updated</c> handler; at least a strike or an underlying.</param>
    /// <returns>
    /// The chain; already closed (its keys released, no further <c>Updated</c>) when its own first <c>Updated</c> handler
    /// disposed it before this method returned.
    /// </returns>
    /// <exception cref="RequestValidationException">An argument the contract refuses, before anything is downloaded or subscribed.</exception>
    /// <exception cref="ArgumentException">No contract matches (the message names similar symbols); nothing is subscribed.</exception>
    /// <exception cref="SubscriptionLimitException">More than 1000 subscriptions; nothing is sent.</exception>
    /// <exception cref="TradeSmartException">The stream is stopped (also when it stops, and so closes the chain, while this method waits for the first window), or the script-master download's error (nothing is subscribed and the stream stays usable).</exception>
    public LiveOptionChain OptionChain(Exchange exchange, string symbol, OptionChainParams? parameters = null)
    {
        ChainCore.Arguments arguments = ChainCore.Check(exchange, symbol, parameters ?? new OptionChainParams());
        EnsureChainsAllowed();
        ChainSeries series = ChainCore.Load(Host, arguments, CancellationToken.None);
        var chain = new LiveOptionChain(Host, arguments, series, parameters?.Updated);
        if (chain.Core.Start(arguments.Strike) is { } move)
        {
            BeforeChainMoveWait?.Invoke();
            move.Wait(Timeout.InfiniteTimeSpan); // the first window, on the thread pool: an SDK primitive, set from there
            chain.Core.EnsureStarted();
        }

        return chain;
    }

    /// <summary>
    /// <see cref="OptionChain"/> with the script master read asynchronously; its errors surface when awaited.
    /// </summary>
    /// <param name="exchange">As <see cref="OptionChain"/>.</param>
    /// <param name="symbol">As <see cref="OptionChain"/>.</param>
    /// <param name="parameters">As <see cref="OptionChain"/>.</param>
    /// <param name="cancellationToken">Cancels the script-master download, or the wait for the first window (the chain is then closed).</param>
    /// <returns>The chain (closed when its own first <c>Updated</c> handler disposed it, as for <see cref="OptionChain"/>).</returns>
    public async Task<LiveOptionChain> OptionChainAsync(
        Exchange exchange, string symbol, OptionChainParams? parameters = null, CancellationToken cancellationToken = default)
    {
        ChainCore.Arguments arguments = ChainCore.Check(exchange, symbol, parameters ?? new OptionChainParams());
        EnsureChainsAllowed();
        ChainSeries series = await ChainCore.LoadAsync(Host, arguments, cancellationToken).ConfigureAwait(false);
        var chain = new LiveOptionChain(Host, arguments, series, parameters?.Updated);
        if (chain.Core.Start(arguments.Strike) is { } move)
        {
            BeforeChainMoveWait?.Invoke();
            try
            {
                await move.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                chain.Dispose();
                throw;
            }

            chain.Core.EnsureStarted();
        }

        return chain;
    }

    private void EnsureChainsAllowed()
    {
        if (_stopRequested || _engine.State == StreamState.CLOSED)
        {
            throw ClosedError();
        }
    }

    /// <summary>
    /// Test seam: runs after a chain's script-master read passed the stream's own check and before the download starts
    /// (a test stops the stream there). <see langword="null"/> in production.
    /// </summary>
    internal Action? BeforeChainDownload { get; set; }

    /// <summary>
    /// Test seam: runs in a chain factory once the first window (or the underlying) is held, before the factory checks
    /// the chain is still open (a test holds it there until the first <c>Updated</c> disposed the chain).
    /// <see langword="null"/> in production.
    /// </summary>
    internal Action? AfterChainHeld { get; set; }

    /// <summary>
    /// Test seam: runs in a chain factory when it is about to wait for the first window's move that the feed queued
    /// (a test runs that move from here). <see langword="null"/> in production.
    /// </summary>
    internal Action? BeforeChainMoveWait { get; set; }

    /// <summary>
    /// Test seam: when set, a chain's automatic move is handed to it instead of the thread pool (a test counts the moves
    /// or runs one when it chooses). The feed calls it on the reader thread under the engine's lock: it must only record
    /// or queue the move, never run it there. <see langword="null"/> in production.
    /// </summary>
    internal Action<Action>? QueueChainMove { get; set; }

    /// <summary>The token <c>Stop</c> cancels (a test registers on it).</summary>
    internal CancellationToken StoppingToken => _stopping.Token;

    /// <summary>The error of a chain factory or recentre on a stopped stream.</summary>
    private static TradeSmartException ClosedError() => new("stream is closed; create a new stream");

    /// <summary>The stream's own script master, built on first use: the client's download, cache and folder rules.</summary>
    internal ScriptMaster ChainScriptMaster()
    {
        lock (_chainSetup)
        {
            return _scriptMaster ??= new ScriptMaster(
                _config,
                ScriptMaster.Transports(null, _config),
                _engine.Time,
                _log,
                new ProcessEnvironment(),
                () => _stopRequested); // Stop: a download not yet started is refused (one under way: the stop token)
        }
    }

    /// <summary>The stream is closing (stopped, or ended): every chain is closed and its holdings dropped without <c>u</c>.</summary>
    private void DropChains()
    {
        foreach (ChainCore chain in _chains.Keys)
        {
            chain.Abandon();
        }
    }

    /// <summary>A touchline message of <paramref name="wire"/>'s key reached the client's handlers: the chains holding it follow.</summary>
    private void NotifyChains(IReadOnlyDictionary<string, object?>? wire)
    {
        if (wire is null || _chains.IsEmpty || SnapshotStore.KeyOf(wire) is not { } key)
        {
            return;
        }

        foreach (ChainCore chain in _chains.Keys)
        {
            if (_stopRequested || _dispatcher.IsHalted)
            {
                return;
            }

            if (chain.NotifyDelivered(key) is { } row)
            {
                RaiseUpdated(chain, row);
            }
        }
    }

    /// <summary>A chain's waiting updates (a signal in the backlog): the latest row of each contract.</summary>
    private void RunChain(ChainCore chain)
    {
        foreach (ChainRow row in chain.TakePending())
        {
            if (_stopRequested || _dispatcher.IsHalted)
            {
                return;
            }

            RaiseUpdated(chain, row);
        }
    }

    private void RaiseUpdated(ChainCore chain, ChainRow row) =>
        chain.Owner.RaiseUpdated(row, error => Failed("Updated", error, report: true));

    /// <summary>What the chains reach of this stream.</summary>
    private sealed class ChainHost(TradeSmartStream stream) : IChainHost
    {
        public SdkLog Log => stream._log;

        public TimeProvider Time => stream._engine.Time;

        public void Acquire(object chain, IEnumerable<string> keys) => stream._engine.ChainAcquire(chain, keys);

        public void Release(object chain, IEnumerable<string> keys) => stream._engine.ChainRelease(chain, keys);

        public bool IsHeld(string key) => stream._engine.IsHeld(key);

        public IReadOnlySet<string> HeldBy(object chain) => stream._engine.HeldBy(chain);

        public IReadOnlyDictionary<string, string>? Snapshot(string key) => stream._engine.SnapshotOf(key);

        /// <summary>
        /// The script master's index; <c>Stop</c> ends a download under way (its token is linked to the caller's) and
        /// the call then throws the stream's closed error, as it does once the stream is stopped.
        /// </summary>
        public RowCache.Index Index(Exchange exchange, CancellationToken cancellationToken)
        {
            stream.EnsureChainsAllowed();
            stream.BeforeChainDownload?.Invoke();
            using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream._stopping.Token);
            try
            {
                return stream.ChainScriptMaster().Index(exchange, download.Token);
            }
            catch (Exception error) when (StoppedDuring(error, cancellationToken))
            {
                throw ClosedError();
            }
        }

        public async Task<RowCache.Index> IndexAsync(Exchange exchange, CancellationToken cancellationToken)
        {
            stream.EnsureChainsAllowed();
            stream.BeforeChainDownload?.Invoke();
            using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream._stopping.Token);
            try
            {
                return await stream.ChainScriptMaster().IndexAsync(exchange, download.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (StoppedDuring(error, cancellationToken))
            {
                throw ClosedError();
            }
        }

        /// <summary>
        /// Whether <paramref name="error"/> is what a <c>Stop</c> during the download left: the cancellation of the
        /// stop token (not the caller's), or the script master's own refusal once stopped.
        /// </summary>
        private bool StoppedDuring(Exception error, CancellationToken cancellationToken) =>
            stream._stopRequested
            && !cancellationToken.IsCancellationRequested
            && (error is OperationCanceledException
                || (error is ConfigurationException && error.Message == Core.Calls.CallEngine.ClosedMessage));

        public void Register(ChainCore chain)
        {
            stream._chains.TryAdd(chain, 0);
            stream._engine.ChainRegister(chain, chain);

            // Stop sets the flag before it drops the chains: either it sees this one or this sees the flag.
            if (stream._stopRequested || stream._engine.State == StreamState.CLOSED)
            {
                chain.Abandon();
                throw ClosedError();
            }
        }

        public void Unregister(ChainCore chain)
        {
            stream._engine.ChainUnregister(chain);
            stream._chains.TryRemove(chain, out _);
        }

        public void Drop(ChainCore chain)
        {
            stream._engine.ChainDrop(chain);
            stream._chains.TryRemove(chain, out _);
        }

        public void Pending(ChainCore chain)
        {
            if (!stream._stopRequested)
            {
                stream._backlog.PutSignal(Control.ForChain(chain)); // not a merge barrier: at most one per chain waits
            }
        }

        public void ReceivePathError(TradeSmartException error)
        {
            if (!stream._stopRequested)
            {
                stream._backlog.PutBarrier(Control.Refused(error));
            }
        }

        public void QueueMove(Action move)
        {
            if (stream.QueueChainMove is { } queue)
            {
                queue(move);
                return;
            }

            ThreadPool.UnsafeQueueUserWorkItem(static action => action(), move, preferLocal: false);
        }

        public void Held() => stream.AfterChainHeld?.Invoke();
    }
}

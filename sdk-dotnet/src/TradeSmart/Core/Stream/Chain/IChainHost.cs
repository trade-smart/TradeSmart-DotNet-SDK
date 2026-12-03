using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Streaming.Chain;

/// <summary>
/// What a <see cref="ChainCore"/> needs from its stream (contract §9.9): the engine's holder methods, the merged
/// snapshots, the stream's own script master (no REST client), the clock, and where the chain's waiting updates,
/// receive-path refusals and automatic moves go. Implemented by the stream.
/// </summary>
internal interface IChainHost
{
    /// <summary>The stream's loggers (the chain writes to <c>tradesmart.stream</c>).</summary>
    SdkLog Log { get; }

    /// <summary>The engine's clock: receive instants, <c>fetched_at</c>, the expiry choice and the 5-second waits.</summary>
    TimeProvider Time { get; }

    /// <summary><paramref name="chain"/> holds <paramref name="keys"/>: a <c>t</c> for the keys no one held.</summary>
    /// <exception cref="SubscriptionLimitException">Over the 1000 limit; nothing is sent or registered.</exception>
    /// <exception cref="TradeSmartException">The stream is closed.</exception>
    void Acquire(object chain, IEnumerable<string> keys);

    /// <summary><paramref name="chain"/> lets go of <paramref name="keys"/>: a <c>u</c> for the keys left without a holder.</summary>
    void Release(object chain, IEnumerable<string> keys);

    /// <summary>Whether some holder (the client or a chain) holds the touchline key.</summary>
    bool IsHeld(string key);

    /// <summary>The touchline keys <paramref name="chain"/> holds (a copy).</summary>
    IReadOnlySet<string> HeldBy(object chain);

    /// <summary>The merged fields of <paramref name="key"/> (<c>EXCH|TOKEN</c>), or <see langword="null"/>; never takes the engine's lock.</summary>
    IReadOnlyDictionary<string, string>? Snapshot(string key);

    /// <summary>The script master's index of <paramref name="exchange"/> (downloaded or reused per §8.2).</summary>
    /// <exception cref="TradeSmartException">The stream is closed, or the download's error.</exception>
    RowCache.Index Index(Exchange exchange, CancellationToken cancellationToken);

    /// <summary>The async form of <see cref="Index"/>.</summary>
    Task<RowCache.Index> IndexAsync(Exchange exchange, CancellationToken cancellationToken);

    /// <summary>Starts feeding <paramref name="chain"/>'s touchline messages to it.</summary>
    /// <exception cref="TradeSmartException">The stream is closing (the chain is then abandoned).</exception>
    void Register(ChainCore chain);

    /// <summary><paramref name="chain"/> gets nothing more and the stream forgets it (its keys stay held).</summary>
    void Unregister(ChainCore chain);

    /// <summary>The stream is closing: <paramref name="chain"/>'s keys and feed are forgotten, nothing is sent.</summary>
    void Drop(ChainCore chain);

    /// <summary>
    /// <paramref name="chain"/> has updates waiting (<see cref="ChainCore.TakePending"/>); called by its feed under the
    /// engine's lock: it only enqueues.
    /// </summary>
    void Pending(ChainCore chain);

    /// <summary>A refusal in the receive path (an automatic move over the limit), for the stream's <c>Error</c> event.</summary>
    void ReceivePathError(TradeSmartException error);

    /// <summary>Runs <paramref name="move"/> (an automatic window move) on the thread pool.</summary>
    void QueueMove(Action move);

    /// <summary>Test seam: the factory holds the first window (or the underlying) and is about to check the chain is open.</summary>
    void Held();
}

/// <summary>The public chain behind a <see cref="ChainCore"/>: whether it has <c>Updated</c> handlers, and raising them.</summary>
internal interface IChainOwner
{
    /// <summary>Whether an <c>Updated</c> handler is attached.</summary>
    bool HasUpdated { get; }

    /// <summary>Raises <c>Updated</c> for <paramref name="row"/>, one handler at a time; each failure goes to <paramref name="failed"/>.</summary>
    void RaiseUpdated(ChainRow row, Action<Exception> failed);
}

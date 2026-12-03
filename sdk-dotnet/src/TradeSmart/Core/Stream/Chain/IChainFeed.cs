namespace TradeSmartOnline.Sdk.Core.Streaming.Chain;

/// <summary>
/// A live option chain's tick feed (contract §9.4, §9.9): the engine calls it for each message of a key the chain holds,
/// after the key's merged snapshot was updated, with that snapshot, so the chain keeps each key's values and receive
/// instant together.
/// </summary>
/// <remarks>
/// Called on the reader thread <b>while the engine's lock is held</b>: it must only record and enqueue, never block,
/// wait for another thread or run user code. A feed that throws is logged at ERROR and the reader goes on.
/// </remarks>
internal interface IChainFeed
{
    /// <summary>One touchline message (<c>tk</c> / <c>tf</c>) of a held key.</summary>
    /// <param name="key">The instrument, <c>EXCH|TOKEN</c> as the server reported it.</param>
    /// <param name="values">The key's merged snapshot with this message applied (read-only, never changes).</param>
    /// <param name="receivedAt">When the message was received (the engine's clock).</param>
    /// <param name="deliveredToClient">Whether the same message also goes to the client's handlers.</param>
    void Touchline(string key, IReadOnlyDictionary<string, string> values, DateTimeOffset receivedAt, bool deliveredToClient);

    /// <summary>
    /// The merged snapshot of a held key changed without a touchline message (a depth message), or the stream already
    /// had one when the chain took the key: the values, not a receive instant. Also called on the acquiring thread with
    /// the engine's lock held.
    /// </summary>
    /// <param name="key">The instrument.</param>
    /// <param name="values">The key's merged snapshot.</param>
    void Merged(string key, IReadOnlyDictionary<string, string> values);
}

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>The options of a <see cref="TradeSmartStream"/> (contract §2.6).</summary>
public sealed record TradeSmartStreamOptions
{
    /// <summary>
    /// The configuration (<c>WsUrl</c>, timeouts, heartbeat, reconnect, <c>StreamBacklogLimit</c>, logging);
    /// <see langword="null"/> for <see cref="ClientConfig.Default"/>, or the client's own with
    /// <see cref="TradeSmartStream.FromClient"/>.
    /// </summary>
    public ClientConfig? Config { get; init; }
}

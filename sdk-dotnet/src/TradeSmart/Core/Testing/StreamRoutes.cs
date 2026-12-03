namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>
/// The offline broker's stream protocol (contract §9.2, §16 "Stream acks"): what the server answers to each client message,
/// and which state events a connection receives. <c>a</c> → <c>ak</c>, <c>t</c> / <c>d</c> → one <c>tk</c> / <c>dk</c>
/// per key with the current quote, <c>u</c> → <c>uk</c> (same <c>k</c>), <c>ud</c> → <c>udk</c>, <c>o</c> → nothing (an
/// order subscription has no acknowledgement), <c>uo</c> → <c>uok</c>, <c>p</c> → <c>pk</c>, <c>up</c> → <c>upk</c>,
/// <c>h</c> → <c>hk</c> unless silenced. Anything else is ignored. The stream drills (a refused login, silence) live here.
/// Not API.
/// </summary>
internal sealed class StreamRoutes
{
    private readonly BrokerState _state;
    private int _refuseLogin;
    private volatile bool _silenced;

    /// <summary>The routes over the broker's state.</summary>
    public StreamRoutes(BrokerState state)
    {
        _state = state;
    }

    /// <summary>Whether heartbeats go unanswered.</summary>
    public bool Silenced
    {
        get => _silenced;
        set => _silenced = value;
    }

    /// <summary>Answers the next connect frame with <c>s="Not_Ok"</c> (once).</summary>
    public void RefuseNextLogin() => Volatile.Write(ref _refuseLogin, 1);

    /// <summary>Applies a client message to <paramref name="session"/> and returns the replies, in order.</summary>
    /// <returns>The replies (none for an order subscription, a silenced heartbeat or an unknown type).</returns>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Answer(StreamSession session, IReadOnlyDictionary<string, object?> message)
    {
        string k = Replies.Text(message.GetValueOrDefault("k"));
        switch (Replies.Text(message.GetValueOrDefault("t")))
        {
            case "a":
                bool refused = Interlocked.Exchange(ref _refuseLogin, 0) == 1;
                return [Replies.ConnectAck(Replies.Text(message.GetValueOrDefault("uid")), !refused)];
            case "h":
                return _silenced ? [] : [Replies.HeartbeatAck(BrokerState.Now())];
            case "t":
                return Subscribe(session.Touchline, "tk", k);
            case "d":
                return Subscribe(session.Depth, "dk", k);
            case "u":
                session.Touchline.ExceptWith(Keys(k));
                return [Ack("uk", "k", k)];
            case "ud":
                session.Depth.ExceptWith(Keys(k));
                return [Ack("udk")];
            case "o":
                session.Orders = true; // documented: no acknowledgement
                return [];
            case "uo":
                session.Orders = false;
                return [Ack("uok")];
            case "p":
                session.Positions = true;
                return [Ack("pk", "uid", Replies.Text(message.GetValueOrDefault("uid")))];
            case "up":
                session.Positions = false;
                return [Ack("upk")];
            default:
                return [];
        }
    }

    private List<IReadOnlyDictionary<string, object?>> Subscribe(HashSet<string> subscribed, string ackKind, string k)
    {
        List<string> keys = Keys(k);
        subscribed.UnionWith(keys);
        var replies = new List<IReadOnlyDictionary<string, object?>>(keys.Count);
        foreach (string key in keys)
        {
            int bar = key.IndexOf('|', StringComparison.Ordinal);
            string exchange = bar < 0 ? key : key[..bar];
            string token = bar < 0 ? "" : key[(bar + 1)..];
            replies.Add(_state.SubscriptionAck(ackKind, exchange, token));
        }

        return replies;
    }

    private static OrderedDictionary<string, object?> Ack(string kind, string? key = null, string value = "")
    {
        OrderedDictionary<string, object?> message = Replies.Wire();
        message["t"] = kind;
        if (key is not null)
        {
            message[key] = value;
        }

        return message;
    }

    /// <summary>The non-empty <c>exch|token</c> keys of a <c>k</c> value (<c>#</c>-separated).</summary>
    private static List<string> Keys(string k) => [.. k.Split('#', StringSplitOptions.RemoveEmptyEntries)];
}

/// <summary>What one stream connection subscribed to; guarded by its connection's lock. Not API.</summary>
internal sealed class StreamSession
{
    /// <summary>The touchline keys.</summary>
    public HashSet<string> Touchline { get; } = new(StringComparer.Ordinal);

    /// <summary>The depth keys.</summary>
    public HashSet<string> Depth { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether order updates are subscribed.</summary>
    public bool Orders { get; set; }

    /// <summary>Whether position updates are subscribed.</summary>
    public bool Positions { get; set; }

    /// <summary>Whether a state event (<c>om</c>, <c>pm</c>, <c>tf</c>, <c>df</c>) is for this connection.</summary>
    public bool Wants(IReadOnlyDictionary<string, object?> stateEvent)
    {
        string key = Replies.Text(stateEvent.GetValueOrDefault("e")) + "|" + Replies.Text(stateEvent.GetValueOrDefault("tk"));
        return Replies.Text(stateEvent.GetValueOrDefault("t")) switch
        {
            "om" => Orders,
            "pm" => Positions,
            "tf" => Touchline.Contains(key),
            "df" => Depth.Contains(key),
            _ => false,
        };
    }
}

using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// What the stream engine reports to its sink, in one total order: messages in arrival order, each state change once,
/// and <see cref="Ended"/> last.
/// </summary>
internal abstract record StreamEvent
{
    private StreamEvent()
    {
    }

    /// <summary>A message the server sent (never an <c>ak</c> or <c>hk</c>, which are consumed).</summary>
    /// <param name="Message">The typed message.</param>
    /// <param name="Wire">Its JSON object, or <see langword="null"/> when the frame was not one.</param>
    internal sealed record Received(StreamMessage Message, IReadOnlyDictionary<string, object?>? Wire) : StreamEvent;

    /// <summary>The state changed (§9.6), reported once per transition.</summary>
    /// <param name="State">The new state.</param>
    internal sealed record StateChanged(StreamState State) : StreamEvent;

    /// <summary>
    /// The stream ended (after <c>CLOSED</c> was reported): <paramref name="Error"/> is the terminal error, or
    /// <see langword="null"/> after a close (and after a failed initial connect, whose error the connect call throws).
    /// </summary>
    /// <param name="Error">The terminal error, or <see langword="null"/>.</param>
    internal sealed record Ended(TradeSmartException? Error) : StreamEvent;
}

/// <summary>What a subscription is for (contract §9.2).</summary>
internal enum SubscriptionKind
{
    /// <summary>Touchline (<c>t</c> / <c>u</c>); takes instrument keys.</summary>
    Touchline,

    /// <summary>Depth (<c>d</c> / <c>ud</c>); takes instrument keys.</summary>
    Depth,

    /// <summary>Order updates (<c>o</c> / <c>uo</c>); takes no keys.</summary>
    Orders,

    /// <summary>Position updates (<c>p</c> / <c>up</c>); takes no keys.</summary>
    Positions,
}

/// <summary>Who connects.</summary>
/// <param name="ClientId">The client id (the <c>uid</c> and <c>actid</c> of the connect frame).</param>
/// <param name="Token">The access token sent in the connect frame.</param>
/// <param name="AccessToken">
/// The <see cref="Sdk.AccessToken"/> whose expiry is checked before connecting and before each reconnect (§9.1,
/// §9.5), or <see langword="null"/> for a plain token (never checked).
/// </param>
internal sealed record StreamCredentials(string ClientId, Secret Token, AccessToken? AccessToken)
{
    /// <summary>A plain token: its expiry is never checked.</summary>
    public static StreamCredentials Of(string clientId, string token) => new(clientId, new Secret(token), null);

    /// <summary>An <see cref="Sdk.AccessToken"/>: its expiry is checked (under <c>CheckTokenExpiry</c>).</summary>
    public static StreamCredentials Of(string clientId, AccessToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return new StreamCredentials(clientId, token.Value, token);
    }

    /// <summary>Never shows the token.</summary>
    public override string ToString() => "StreamCredentials(client_id=" + ClientId + ")";
}

/// <summary>What tests replace.</summary>
/// <param name="Log">The SDK's loggers (the engine writes to <c>tradesmart.stream</c>).</param>
/// <param name="Time">The clock and timers: token expiry, auth and open timeouts, heartbeat, liveness, back-off, close.</param>
/// <param name="Random">The back-off jitter <c>U</c> in <c>[0, 1)</c>.</param>
internal sealed record StreamSeams(SdkLog Log, TimeProvider Time, Func<double> Random)
{
    /// <summary>The real seams: <paramref name="config"/>'s loggers, the system clock and <see cref="System.Random.Shared"/>.</summary>
    public static StreamSeams For(ClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new StreamSeams(new SdkLog(config.LoggerFactory), TimeProvider.System, System.Random.Shared.NextDouble);
    }
}

using System.Net;

namespace TradeSmartOnline.Sdk.Core.Transport;

// How state-changing calls are sent: decided by loopback tests (HiddenResendTests), not by preference.
//
// The rule: a state-changing call (an order, GTT, OCO or iceberg write, a session request) reaches the
// server at most once. SocketsHttpHandler re-sends a request on its own when a pooled connection fails
// before any response byte arrives, but only when the request has no body or its body was held back
// by "Expect: 100-continue". The SDK's writes always carry a body and never send that header.
//
// Measured on 2026-11-30, through the shared handler over loopback, POST 1 answered on a kept-alive
// connection, then POST 2; counts are how often the server saw POST 2, for a re-sendable
// ByteArrayContent (baseline) and for WriteOnceContent, through both Send and SendAsync, on the
// .NET 10.0.15 and .NET 11.0.0 runtimes (the same result on every runtime and form):
//   reset after POST 2's body on the reused connection:  baseline 1, write-once 1, client gets an error
//   close right after POST 2's request line (idle race):  baseline 1, write-once 1, client gets an error
//   idle connection closed after 1 s, POST 2 after 3 s:   baseline 1, write-once 1, success on a new connection
// Control: in the same idle-close race a POST without a body is re-sent on a new connection (the
// server sees it twice), so the tests do reach the handler's re-send path.
// No re-send of a POST with a body was observed. Decision: Pooled. Writes keep the warm pooled connections and
// still send their body through WriteOnceContent, so a re-send by any future runtime fails before a byte of the
// body goes out (and the call ends as an unknown outcome) instead of reaching the server twice.
// FreshConnection (a new connection for every write) remains the fallback if a runtime ever re-sends.

/// <summary>How state-changing calls are sent.</summary>
internal enum WriteMode
{
    /// <summary>Over the shared, pooled handler, with a <see cref="WriteOnceContent"/> body.</summary>
    Pooled,

    /// <summary>Over a handler that opens a new connection for every request and never reuses it.</summary>
    FreshConnection,
}

/// <summary>Builds the HTTP handlers the SDK sends through.</summary>
/// <remarks>
/// HTTP/1.1 exactly is a request setting (<see cref="HttpRequestMessage.VersionPolicy"/>), set by
/// <see cref="HandlerTransport"/> on every request, not here. <c>max_keepalive_connections</c> has no handler
/// equivalent (validated and stored only). The handler uses the system default proxy.
/// </remarks>
internal static class HandlerFactory
{
    /// <summary>How state-changing calls are sent; decided by the loopback re-send tests.</summary>
    public const WriteMode WriteMode = Transport.WriteMode.Pooled;

    /// <summary>
    /// How long the shared handler keeps one pooled connection: 10 minutes. A client is meant to live all day, and a
    /// process that calls often keeps its connections busy, so the idle timeout (<c>keepalive_expiry</c>) never closes
    /// them; without a lifetime such a process would keep talking to the address the API host had in the morning
    /// after a DNS change (a failover). The handler retires a connection only once it is back in the pool, never in
    /// the middle of a request, so an order is never cut or resent by it; the cost is one new connection (TCP and TLS
    /// handshake) per connection every 10 minutes. Not a setting (the contract has none; docs/configuration.md).
    /// </summary>
    public static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The longest duration the timers and handler settings take (<see cref="int.MaxValue"/> ms, about 24.8 days).
    /// </summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>
    /// The shared handler: pooled connections (<c>max_connections</c>, idle for at most <c>keepalive_expiry</c>), the
    /// <c>connect_timeout</c>, no redirects, no cookies, no decompression; each connection retired after
    /// <see cref="ConnectionLifetime"/>. A response is disposed unread only on a failure (the read deadline, the caller's
    /// cancellation, a body over <c>max_response_bytes</c>), so its connection is closed at once
    /// (<c>MaxResponseDrainSize = 0</c>): never drained in the background while it still holds a connection slot, and
    /// never returned to the pool under a blocking read that is still pending on it. A body read to its end keeps its
    /// connection.
    /// </summary>
    public static SocketsHttpHandler CreateShared(ClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = config.MaxConnections,
            PooledConnectionIdleTimeout = Duration(config.KeepaliveExpiry),
            PooledConnectionLifetime = ConnectionLifetime,
            ConnectTimeout = Duration(config.ConnectTimeout),
            MaxResponseDrainSize = 0,
        };
    }

    /// <summary>The same settings, but every request opens a new connection that is never reused.</summary>
    public static SocketsHttpHandler CreateFresh(ClientConfig config)
    {
        SocketsHttpHandler handler = CreateShared(config);
        handler.PooledConnectionLifetime = TimeSpan.Zero;
        return handler;
    }

    /// <summary>
    /// A configured number of seconds (finite and &gt; 0, contract §12) as a duration every timer and handler setting
    /// accepts: at least one tick (a positive setting never becomes zero) and at most <see cref="int.MaxValue"/> ms.
    /// </summary>
    public static TimeSpan Duration(double seconds)
    {
        if (!(seconds * 1000 < int.MaxValue))
        {
            return Longest;
        }

        long ticks = (long)Math.Round(seconds * TimeSpan.TicksPerSecond, MidpointRounding.ToEven);
        return TimeSpan.FromTicks(Math.Max(1, ticks));
    }
}

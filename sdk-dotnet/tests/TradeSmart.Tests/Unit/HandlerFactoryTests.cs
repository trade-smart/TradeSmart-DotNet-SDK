using System.Net;
using TradeSmartOnline.Sdk.Core.Transport;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class HandlerFactoryTests
{
    private static readonly ClientConfig Config = new ClientConfig
    {
        ConnectTimeout = 7,
        MaxConnections = 12,
        KeepaliveExpiry = 50,
    }.Validate();

    [Fact]
    public void TheSharedHandlerTakesTheTransportSettings()
    {
        using SocketsHttpHandler handler = HandlerFactory.CreateShared(Config);

        AssertCommonSettings(handler);
    }

    /// <summary>
    /// A busy pooled connection is retired after 10 minutes, so a process kept up all day follows a DNS
    /// change of the API host; the handler retires a connection only when it is back in the pool, never mid-request.
    /// </summary>
    [Fact]
    public void TheSharedHandlerRecyclesAConnectionAfterTenMinutes()
    {
        using SocketsHttpHandler handler = HandlerFactory.CreateShared(ClientConfig.Default);

        Assert.Equal(TimeSpan.FromMinutes(10), handler.PooledConnectionLifetime);
        Assert.Equal(TimeSpan.FromMinutes(10), HandlerFactory.ConnectionLifetime);
    }

    [Fact]
    public void TheFreshHandlerNeverReusesAConnection()
    {
        using SocketsHttpHandler handler = HandlerFactory.CreateFresh(Config);

        AssertCommonSettings(handler);
        Assert.Equal(TimeSpan.Zero, handler.PooledConnectionLifetime);
    }

    [Fact]
    public void TheDefaultsAreTheContractDefaults()
    {
        using SocketsHttpHandler handler = HandlerFactory.CreateShared(ClientConfig.Default);

        Assert.Equal(10, handler.MaxConnectionsPerServer);
        Assert.Equal(TimeSpan.FromSeconds(50), handler.PooledConnectionIdleTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), handler.ConnectTimeout);
    }

    [Theory]
    [InlineData(5.0, 50_000_000L)]
    [InlineData(0.25, 2_500_000L)]
    [InlineData(1e-9, 1L)]
    [InlineData(1e12, int.MaxValue * 10_000L)]
    public void SecondsBecomeAUsableDuration(double seconds, long ticks) =>
        Assert.Equal(TimeSpan.FromTicks(ticks), HandlerFactory.Duration(seconds));

    private static void AssertCommonSettings(SocketsHttpHandler handler)
    {
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(12, handler.MaxConnectionsPerServer);
        Assert.Equal(TimeSpan.FromSeconds(50), handler.PooledConnectionIdleTimeout);
        Assert.Equal(TimeSpan.FromSeconds(7), handler.ConnectTimeout);
        Assert.Equal(0, handler.MaxResponseDrainSize); // an unread body closes its connection, never drained
    }
}

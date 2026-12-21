using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The stream's constructors and factories (contract §2.6): <c>FromEnv</c> (a stream ignores
/// <c>TRADESMART_APP_KEY</c>), <c>FromClient</c> (the client's id, held token and configuration; no token or an expired
/// one is <see cref="AuthenticationException"/> and nothing is connected), and the arguments.
/// </summary>
public sealed class StreamFactoriesTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task FromClientUsesTheClientsIdTokenAndConfiguration()
    {
        await using var server = new TestWebSocketServer();
        using var client = new TradeSmart(
            "CLIENT9", new TradeSmartOptions { AccessToken = "synthetic-client-token", Config = new ClientConfig { WsUrl = server.Url } });
        await using var stream = TradeSmartStream.FromClient(client);

        await stream.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            """{"t":"a","uid":"CLIENT9","actid":"CLIENT9","source":"API","accesstoken":"synthetic-client-token"}""",
            server.WaitForPeer(0).NextFrame(Wait));
        await stream.StopAsync();
    }

    [Fact]
    public async Task FromClientTakesAConfigurationPassedInsteadOfTheClients()
    {
        await using var server = new TestWebSocketServer();
        using var client = new TradeSmart("CLIENT9", new TradeSmartOptions { AccessToken = "synthetic-client-token" });
        await using var stream = TradeSmartStream.FromClient(
            client, new TradeSmartStreamOptions { Config = new ClientConfig { WsUrl = server.Url } });

        await stream.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StreamState.CONNECTED, stream.State);
        await stream.StopAsync();
    }

    [Fact]
    public void FromClientWithoutATokenIsAuthenticationException()
    {
        using var client = new TradeSmart("CLIENT9");

        Assert.Throws<AuthenticationException>(() => TradeSmartStream.FromClient(client));
    }

    [Fact]
    public void FromClientWithAnExpiredAccessTokenIsAuthenticationException()
    {
        var issued = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(5.5));
        using var client = new TradeSmart(
            "CLIENT9", new TradeSmartOptions { Token = AccessToken.Of("synthetic-old-token", issued) });

        Assert.Throws<AuthenticationException>(() => TradeSmartStream.FromClient(client));
    }

    [Fact]
    public async Task FromEnvReadsTheClientIdAndTokenAndIgnoresTheAppKey()
    {
        await using var server = new TestWebSocketServer();
        using var env = TestEnvironment.Create(new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = "ENV42",
            ["TRADESMART_ACCESS_TOKEN"] = "synthetic-env-token",
            ["TRADESMART_APP_KEY"] = "synthetic-app-key",
        });
        await using var stream = TradeSmartStream.FromEnv(
            new TradeSmartStreamOptions { Config = new ClientConfig { WsUrl = server.Url } }, env, TimeProvider.System);

        await stream.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            """{"t":"a","uid":"ENV42","actid":"ENV42","source":"API","accesstoken":"synthetic-env-token"}""",
            server.WaitForPeer(0).NextFrame(Wait));
        await stream.StopAsync();
    }

    [Fact]
    public void FromEnvWithOnlyAnAppKeyIsConfigurationException()
    {
        using var env = TestEnvironment.Create(new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = "ENV42",
            ["TRADESMART_APP_KEY"] = "synthetic-app-key",
        });

        Assert.Throws<ConfigurationException>(() => TradeSmartStream.FromEnv(null, env, TimeProvider.System));
    }

    [Fact]
    public void TheConstructorRefusesAnEmptyClientIdOrToken()
    {
        Assert.Throws<ConfigurationException>(() => new TradeSmartStream("", "synthetic-token"));
        Assert.Throws<ConfigurationException>(() => new TradeSmartStream("CLIENT9", "  "));
        Assert.Throws<ArgumentNullException>(() => new TradeSmartStream("CLIENT9", (AccessToken)null!));
    }

    [Fact]
    public void ToStringShowsTheClientIdAndStateOnly()
    {
        using var stream = new TradeSmartStream("CLIENT9", "synthetic-secret-token");

        Assert.Equal("TradeSmartStream(client_id=CLIENT9, environment=production, state=DISCONNECTED)", stream.ToString());
    }

    [Fact]
    public void StopAndDisposeBeforeStartDoNothingHarmful()
    {
        var stream = new TradeSmartStream("CLIENT9", "synthetic-token");
        stream.Stop();
        Assert.Equal(StreamState.DISCONNECTED, stream.State);

        stream.Dispose();
        stream.Dispose();

        Assert.Equal(StreamState.CLOSED, stream.State);
        Assert.Throws<TradeSmartException>(() => stream.Start());
    }
}

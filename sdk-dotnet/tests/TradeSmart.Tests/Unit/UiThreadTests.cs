using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// A blocking call made on a WinForms/WPF UI thread (a single-threaded
/// <see cref="SynchronizationContext"/>) returns and never deadlocks, against the in-memory transport and the real
/// handler on a loopback server; an awaited async call resumes on the context's thread (the SDK itself never needs it).
/// </summary>
public sealed class UiThreadTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static readonly RequestParams Read = new() { StateChanging = false };
    private static readonly RequestParams Write = new() { StateChanging = true };

    private const string Session = "{\"stat\":\"Ok\",\"access_token\":\"synthetic-session-token\"}";
    private const string Ack = "{\"stat\":\"Ok\",\"norenordno\":\"26111000000001\"}";

    [Fact]
    public void TheContextCatchesTheClassicUiDeadlock()
    {
        static async Task WaitsOnTheContext() => await Task.Delay(20);

        Assert.Throws<TimeoutException>(
            () => SingleThreadSyncContext.RunBlocking(() => WaitsOnTheContext().GetAwaiter().GetResult(), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void RequestReturnsOnAUiThreadInMemory()
    {
        using var env = TestEnvironment.Create();
        var transport = new InMemoryTransport().Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = InMemory(transport, env);
        object? result = null;

        SingleThreadSyncContext.RunBlocking(() => result = client.Request("Limits", Empty(), Read), Limit);

        Assert.NotNull(result);
    }

    [Fact]
    public void GenerateSessionReturnsOnAUiThreadInMemory()
    {
        using var env = TestEnvironment.Create();
        var transport = new InMemoryTransport().Reply(ScriptedReply.Ok(Session));
        using TradeSmart client = InMemory(transport, env);
        AccessToken? token = null;

        SingleThreadSyncContext.RunBlocking(() => token = client.GenerateSession("synthetic-code"), Limit);

        Assert.Equal("synthetic-session-token", token!.Value.Reveal());
    }

    [Fact]
    public void AnOrderWaitingForTheRateLimiterReturnsOnAUiThread()
    {
        using var env = TestEnvironment.Create();
        var transport = new InMemoryTransport().Reply(ScriptedReply.Ok(Ack), 11);
        using TradeSmart client = InMemory(transport, env);
        for (int i = 0; i < 10; i++)
        {
            client.Request("PlaceOrder", Payload(), Write, TestContext.Current.CancellationToken);
        }

        SingleThreadSyncContext.RunBlocking(() => client.Request("PlaceOrder", Payload(), Write), Limit);

        Assert.Equal(11, transport.Count);
    }

    [Fact]
    public void AReadRetriedAfterABackOffReturnsOnAUiThread()
    {
        using var env = TestEnvironment.Create();
        var transport = new InMemoryTransport()
            .Reply(ScriptedReply.Failing("connection_reset"), 2)
            .Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = InMemory(transport, env, ClientConfig.Default with { BackoffBase = 0.01 });

        SingleThreadSyncContext.RunBlocking(() => client.Request("Limits", Empty(), Read), Limit);

        Assert.Equal(3, transport.Count);
    }

    [Fact]
    public async Task RequestAndGenerateSessionReturnOnAUiThreadOverTheRealHandler()
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => Reply(request.Path == "/GenAcsTok" ? Session : "{\"stat\":\"Ok\"}"));
        using var client = new TradeSmart("SYNTH01", Loopback(server));
        object? result = null;
        AccessToken? token = null;

        SingleThreadSyncContext.RunBlocking(
            () =>
            {
                result = client.Request("Limits", Empty(), Read);
                token = client.GenerateSession("synthetic-code");
                result = client.Request("Limits", Empty(), Read);
            },
            Limit);

        client.Dispose();
        await server.StopAsync();
        Assert.NotNull(result);
        Assert.Equal("synthetic-session-token", token!.Value.Reveal());
        Assert.Equal(3, server.Requests.Count);
    }

    [Fact]
    public void AnAwaitedRequestResumesOnTheContextThreadInMemory()
    {
        using var env = TestEnvironment.Create();
        var transport = new InMemoryTransport()
            .Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"))
            .Reply(ScriptedReply.Ok(Session));
        using TradeSmart client = InMemory(transport, env);
        Thread? after = null;
        Thread? context = null;

        SingleThreadSyncContext.Run(
            async ui =>
            {
                context = ui.Thread;
                await client.RequestAsync("Limits", Empty(), Read);
                await client.GenerateSessionAsync("synthetic-code");
                after = Thread.CurrentThread;
            },
            Limit);

        Assert.NotNull(context);
        Assert.Same(context, after);
    }

    [Fact]
    public async Task AnAwaitedRequestResumesOnTheContextThreadOverTheRealHandler()
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Respond, responder: _ => Reply("{\"stat\":\"Ok\"}"));
        using var client = new TradeSmart("SYNTH01", Loopback(server));
        Thread? after = null;
        Thread? context = null;

        SingleThreadSyncContext.Run(
            async ui =>
            {
                context = ui.Thread;
                await client.RequestAsync("Limits", Empty(), Read);
                after = Thread.CurrentThread;
            },
            Limit);

        client.Dispose();
        await server.StopAsync();
        Assert.Same(context, after);
    }

    private static TradeSmart InMemory(InMemoryTransport transport, IEnvironment env, ClientConfig? config = null) => new(
        "SYNTH01",
        new TradeSmartOptions
        {
            AccessToken = "synthetic-token",
            AppKey = "synthetic-app-key",
            SecretKey = "synthetic-secret-key",
            Config = config,
        },
        transport,
        env,
        TimeProvider.System,
        null);

    private static TradeSmartOptions Loopback(LoopbackHttpServer server) => new()
    {
        AccessToken = "synthetic-token",
        AppKey = "synthetic-app-key",
        SecretKey = "synthetic-secret-key",
        Config = new ClientConfig { BaseUrl = server.BaseUri.AbsoluteUri },
    };

    private static Dictionary<string, object?> Empty() => new(StringComparer.Ordinal);

    private static Dictionary<string, object?> Payload() => new(StringComparer.Ordinal) { ["exch"] = "NSE" };

    private static string Reply(string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        return "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "
            + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + body;
    }
}

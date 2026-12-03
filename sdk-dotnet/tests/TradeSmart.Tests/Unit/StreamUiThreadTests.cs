using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// A UI thread and the stream: <c>Start</c>, <c>SubscribeTouchline</c>, <c>Stop</c> and
/// <c>RunForever</c> called on a WinForms/WPF UI thread (a single-threaded <see cref="SynchronizationContext"/>) return
/// within their timeouts, and the async forms awaited there resume and complete.
/// </summary>
public sealed class StreamUiThreadTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task StartSubscribeAndStopReturnOnAUiThread()
    {
        await using var h = new StreamHarness();

        SingleThreadSyncContext.RunBlocking(
            () =>
            {
                h.Stream.Start();
                h.Stream.SubscribeTouchline("NSE|22");
                h.Stream.Stop();
            },
            Limit);

        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.StartsWith("""{"t":"a",""", peer.NextFrame(), StringComparison.Ordinal);
        Assert.Equal("""{"t":"t","k":"NSE|22"}""", peer.NextFrame());
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
    }

    [Fact]
    public async Task RunForeverReturnsOnAUiThreadOnceStopped()
    {
        await using var h = new StreamHarness();
        h.Stream.Connected += (_, _) => h.Stream.Stop();

        SingleThreadSyncContext.RunBlocking(() => h.Stream.RunForever(), Limit);

        Assert.Equal(StreamState.CLOSED, h.Stream.State);
    }

    [Fact]
    public async Task TheAsyncFormsCompleteOnAUiThread()
    {
        await using var h = new StreamHarness();
        Thread? resumedOn = null;

        SingleThreadSyncContext.Run(
            async context =>
            {
                await h.Stream.StartAsync(TestContext.Current.CancellationToken);
                await h.Stream.SubscribeDepthAsync("NSE|22", TestContext.Current.CancellationToken);
                await h.Stream.StopAsync();
                resumedOn = Thread.CurrentThread;
                Assert.Same(context.Thread, resumedOn);
            },
            Limit);

        Assert.NotNull(resumedOn);
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
    }

    [Fact]
    public async Task AFailedStartReturnsOnAUiThread()
    {
        await using var h = new StreamHarness();
        h.Server.AckStatus = "Not_Ok";

        SingleThreadSyncContext.RunBlocking(
            () => Assert.Throws<Errors.AuthenticationException>(() => h.Stream.Start()), Limit);

        Assert.Equal(StreamState.CLOSED, h.Stream.State);
    }
}

using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// <c>await foreach</c> over <see cref="TradeSmartStream.ReadAllAsync"/> (contract §9.7): messages in
/// arrival order with the backlog limit and merge rule applied to the undelivered ones, a terminal error after the
/// messages before it, the end after <c>StopAsync</c>, and one reader at a time.
/// </summary>
public sealed class StreamIterationTests
{
    [Fact]
    public async Task AwaitForeachReceivesTheMessagesInOrderWithTheBacklogMerge()
    {
        await using var h = new StreamHarness(c => c with { StreamBacklogLimit = 2 });
        var handled = new List<string>();
        h.Stream.OrderUpdate += (_, m) =>
        {
            lock (handled)
            {
                handled.Add(m.OrderId ?? "");
            }
        };
        await h.Stream.StartAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        await using IAsyncEnumerator<StreamMessage> reader =
            h.Stream.ReadAllAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        ValueTask<bool> first = reader.MoveNextAsync(); // the reader is attached from here on

        peer.SendText("""{"t":"tk","e":"NSE","tk":"22","lp":"1.00"}""");
        Assert.True(await first);
        Assert.IsType<TouchlineAck>(reader.Current);
        foreach (string lp in new[] { "1.01", "1.02", "1.03", "1.04" })
        {
            peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":""" + "\"" + lp + "\"}");
        }

        peer.SendText("""{"t":"om","norenordno":"A"}""");
        peer.SendText("""{"t":"om","norenordno":"B"}""");
        StreamHarness.WaitUntil(() => Count(handled) == 2, "both order updates in their handler"); // A was passed on

        var read = new List<string>();
        while (read.Count < 4 && await reader.MoveNextAsync())
        {
            read.Add(reader.Current switch
            {
                TouchlineFeed feed => "tf " + feed.Raw["lp"],
                OrderUpdate update => "om " + update.OrderId,
                StreamMessage other => other.T,
            });
        }

        Assert.Equal(["tf 1.01", "tf 1.04", "om A", "om B"], read);
    }

    [Fact]
    public async Task ATerminalErrorSurfacesAfterTheMessagesBeforeIt()
    {
        await using var h = new StreamHarness(c => c with { ReconnectMaxAttempts = 0 });
        await h.Stream.StartAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        var read = new List<string>();
        Exception? ended = null;
        var loop = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (StreamMessage message in h.Stream.ReadAllAsync(TestContext.Current.CancellationToken))
                    {
                        lock (read)
                        {
                            read.Add((string)message.Raw["lp"]!);
                        }
                    }
                }
                catch (TradeSmartException e)
                {
                    ended = e;
                }
            },
            TestContext.Current.CancellationToken);
        StreamHarness.WaitUntil(() => h.Stream.IsReading, "the reader");

        h.SendAndWaitRead(
            peer,
            """{"t":"tf","e":"NSE","tk":"22","lp":"1"}""",
            """{"t":"tf","e":"NSE","tk":"22","lp":"2"}""");
        peer.Drop();

        await loop.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        Assert.Equal(["1", "2"], read);
        NetworkException error = Assert.IsType<NetworkException>(ended);
        Assert.Equal("reconnect attempts exhausted", error.Message);
    }

    [Fact]
    public async Task TheLoopEndsAfterStopAsync()
    {
        await using var h = new StreamHarness();
        await h.Stream.StartAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        var read = new List<string>();
        var loop = Task.Run(
            async () =>
            {
                await foreach (StreamMessage message in h.Stream.ReadAllAsync(TestContext.Current.CancellationToken))
                {
                    lock (read)
                    {
                        read.Add(message.T);
                    }
                }
            },
            TestContext.Current.CancellationToken);
        StreamHarness.WaitUntil(() => h.Stream.IsReading, "the reader");

        h.SendAndWaitRead(peer, """{"t":"om","norenordno":"1"}""", """{"t":"pm","tsym":"SYNTH-EQ"}""");
        await h.Stream.StopAsync();

        await loop.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        Assert.Equal(["om", "pm"], read);
    }

    [Fact]
    public async Task ASecondReaderIsInvalidOperationUntilTheFirstStops()
    {
        await using var h = new StreamHarness();
        await h.Stream.StartAsync(TestContext.Current.CancellationToken);
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        IAsyncEnumerator<StreamMessage> one =
            h.Stream.ReadAllAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        ValueTask<bool> waiting = one.MoveNextAsync();

        await using (IAsyncEnumerator<StreamMessage> two =
            h.Stream.ReadAllAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await two.MoveNextAsync());
        }

        peer.SendText("""{"t":"om","norenordno":"1"}""");
        Assert.True(await waiting);
        await one.DisposeAsync();

        await using IAsyncEnumerator<StreamMessage> three =
            h.Stream.ReadAllAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        ValueTask<bool> next = three.MoveNextAsync();
        peer.SendText("""{"t":"om","norenordno":"2"}""");
        Assert.True(await next);
        Assert.Equal("2", ((OrderUpdate)three.Current).OrderId);
    }

    [Fact]
    public async Task ReadingACancelledLoopThrowsOperationCanceled()
    {
        await using var h = new StreamHarness();
        await h.Stream.StartAsync(TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource();
        await using IAsyncEnumerator<StreamMessage> reader = h.Stream.ReadAllAsync(cancel.Token).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        ValueTask<bool> waiting = reader.MoveNextAsync();

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await waiting);
    }

    private static int Count<T>(List<T> list)
    {
        lock (list)
        {
            return list.Count;
        }
    }
}

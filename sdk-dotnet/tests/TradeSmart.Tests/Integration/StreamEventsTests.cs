using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The public stream's events (contract §2.6, §9.7, §9.8): the order of §9.8 on the
/// <c>tradesmart-callbacks</c> thread, nothing dispatched after <c>Stop</c>, <c>Disconnected</c> paired with
/// <c>Connected</c>, a throwing or blocking handler, <c>Stop</c> and subscribe from inside a handler, async handlers and
/// the instruments argument.
/// </summary>
public sealed class StreamEventsTests
{
    private const string CallbacksThread = "tradesmart-callbacks";

    // --- order and thread (§9.8)

    [Fact]
    public async Task HandlersRunInContractOrderOnTheCallbacksThread()
    {
        await using var h = new StreamHarness();
        var log = new Recorder();
        log.Attach(h.Stream);
        h.Stream.MessageAsync = m =>
        {
            log.Add("MessageAsync:" + m.T);
            return Task.CompletedTask;
        };

        h.Stream.Start();
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        foreach (string frame in new[]
        {
            """{"t":"tk","e":"NSE","tk":"22","lp":"1.00"}""",
            """{"t":"tf","e":"NSE","tk":"22","lp":"1.05"}""",
            """{"t":"dk","e":"NSE","tk":"22","bp1":"1.00"}""",
            """{"t":"df","e":"NSE","tk":"22","bp1":"1.01"}""",
            """{"t":"om","norenordno":"26113000000001"}""",
            """{"t":"pk","uid":"TEST123"}""",
            """{"t":"pm","tsym":"SYNTH-EQ"}""",
            """{"t":"uk"}""",
        })
        {
            peer.SendText(frame);
        }

        StreamHarness.WaitUntil(() => log.Entries.Contains("MessageAsync:uk"), "the last message");
        Assert.Equal(
            [
                "StateChanged:CONNECTING", "StateChanged:AUTHENTICATING", "StateChanged:CONNECTED", "Connected",
                "Message:tk", "MessageAsync:tk", "Touchline:tk",
                "Message:tf", "MessageAsync:tf", "Touchline:tf",
                "Message:dk", "MessageAsync:dk", "Depth:dk",
                "Message:df", "MessageAsync:df", "Depth:df",
                "Message:om", "MessageAsync:om", "OrderUpdate:om",
                "Message:pk", "MessageAsync:pk", "Position:pk",
                "Message:pm", "MessageAsync:pm", "Position:pm",
                "Message:uk", "MessageAsync:uk",
            ],
            log.Entries);
        Assert.All(log.Threads, t => Assert.Equal((CallbacksThread, true), t));
        Assert.Equal(StreamState.CONNECTED, h.Stream.State);
    }

    [Fact]
    public async Task AfterStopNothingMoreIsDispatchedAndTheSkippedCountIsLoggedAtDebug()
    {
        await using var h = new StreamHarness();
        using var release = new ManualResetEventSlim();
        var seen = new List<string>();
        int disconnects = 0;
        h.Stream.Message += (_, m) =>
        {
            lock (seen)
            {
                seen.Add(m.T);
            }

            release.Wait(StreamHarness.Wait);
        };
        h.Stream.Disconnected += (_, _) => Interlocked.Increment(ref disconnects);
        h.Stream.Start();
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");
        StreamHarness.WaitUntil(() => Count(seen) == 1, "the first message in its handler");
        h.SendAndWaitRead(
            peer,
            """{"t":"tf","e":"NSE","tk":"22","lp":"2"}""",
            """{"t":"om","norenordno":"1"}""",
            """{"t":"pm","tsym":"SYNTH-EQ"}""");

        var stop = Task.Run(() => h.Stream.Stop(), TestContext.Current.CancellationToken);
        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CLOSED, "CLOSED");
        release.Set();
        await stop.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);

        Assert.Equal(["tf"], seen);
        Assert.Equal(1, Volatile.Read(ref disconnects));
        Assert.Contains(
            h.LinesAt(LogLevel.Debug),
            l => l.Message == "stream stopped: 3 received messages were not delivered to the callbacks (2 order/position updates)");
        Assert.DoesNotContain(h.LinesAt(LogLevel.Warning), l => l.Message.StartsWith("stream stopped:", StringComparison.Ordinal));
    }

    /// <summary>
    /// With a <see cref="TradeSmartStream.MessageAsync"/> consumer the skipped messages are counted in one Warning
    /// (contract §9.7, the async stream), so order updates still queued at the stop are seen at the default level.
    /// </summary>
    [Fact]
    public async Task WithAnAsyncMessageConsumerTheSkippedCountIsLoggedAtWarning()
    {
        await using var h = new StreamHarness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<string>();
        h.Stream.MessageAsync = m =>
        {
            lock (seen)
            {
                seen.Add(m.T);
            }

            return release.Task;
        };
        h.Stream.Start();
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");
        StreamHarness.WaitUntil(() => Count(seen) == 1, "the first message in its handler");
        h.SendAndWaitRead(
            peer,
            """{"t":"tf","e":"NSE","tk":"22","lp":"2"}""",
            """{"t":"om","norenordno":"1"}""",
            """{"t":"pm","tsym":"SYNTH-EQ"}""");

        var stop = Task.Run(() => h.Stream.Stop(), TestContext.Current.CancellationToken);
        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CLOSED, "CLOSED");
        release.SetResult();
        await stop.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);

        Assert.Equal(["tf"], seen);
        Assert.Contains(
            h.LinesAt(LogLevel.Warning),
            l => l.Message == "stream stopped: 3 received messages were not delivered to the callbacks (2 order/position updates)");
    }

    // --- connection events (§9.8)

    [Fact]
    public async Task DisconnectedIsPairedWithConnectedAcrossAReconnect()
    {
        await using var h = new StreamHarness();
        var log = new Recorder();
        log.Attach(h.Stream, states: false);
        h.Stream.Start();

        h.Server.WaitForPeer(0).Drop();
        h.AdvanceUntil(() => h.Stream.ReconnectCount == 1 && log.Entries.Contains("Reconnected"), "the reconnect");
        h.Stream.Stop();

        Assert.Equal(["Connected", "Disconnected", "Connected", "Reconnected", "Disconnected"], log.Entries);
    }

    [Fact]
    public async Task AFailedFirstConnectRaisesNeitherDisconnectedNorError()
    {
        await using var h = new StreamHarness();
        h.Server.AckStatus = "Not_Ok";
        var log = new Recorder();
        log.Attach(h.Stream);

        Assert.Throws<AuthenticationException>(() => h.Stream.Start());

        StreamHarness.WaitUntil(() => log.Entries.Contains("StateChanged:CLOSED"), "CLOSED reported");
        h.Stream.Stop();
        Assert.Equal(["StateChanged:CONNECTING", "StateChanged:AUTHENTICATING", "StateChanged:CLOSED"], log.Entries);
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
        Assert.Throws<TradeSmartException>(() => h.Stream.Start());
    }

    [Fact]
    public async Task ATerminalErrorReachesErrorAfterTheMessagesBeforeIt()
    {
        await using var h = new StreamHarness(c => c with { ReconnectMaxAttempts = 0 });
        var log = new Recorder();
        log.Attach(h.Stream, states: false);

        // RunForever() starts the stream itself, so its Start() runs before the stream can end: called only after the
        // drop, it would race the terminal close and throw "stream already stopped" once the stream is CLOSED.
        var runForever = Task.Run(h.Stream.RunForever, TestContext.Current.CancellationToken);
        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CONNECTED || runForever.IsCompleted, "CONNECTED");
        if (runForever.IsCompleted)
        {
            await runForever; // a failed start: its own error
        }

        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        h.SendAndWaitRead(peer, """{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");

        peer.Drop();
        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CLOSED, "CLOSED"); // the engine ends first
        await runForever.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken); // CLOSED, every queued handler ran

        Assert.Equal(["Connected", "Message:tf", "Touchline:tf", "Disconnected", "Error:NetworkException"], log.Entries);
        Assert.Equal("reconnect attempts exhausted", log.Errors.Single().Message);
    }

    // --- a handler that throws, blocks, or calls Stop or a subscribe

    [Fact]
    public async Task AThrowingHandlerIsPassedToErrorAndTheStreamGoesOn()
    {
        await using var h = new StreamHarness();
        var boom = new InvalidOperationException("synthetic handler failure");
        var errors = new List<Exception>();
        var feeds = new List<decimal?>();
        h.Stream.Touchline += (_, m) =>
        {
            lock (feeds)
            {
                feeds.Add(((TouchlineFeed)m).LastPrice);
            }

            if (Count(feeds) == 1)
            {
                throw boom;
            }
        };
        h.Stream.Error += (_, e) =>
        {
            lock (errors)
            {
                errors.Add(e);
            }

            throw new FormatException("the Error handler fails too");
        };
        h.Stream.Start();
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");
        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"2"}""");

        StreamHarness.WaitUntil(() => Count(feeds) == 2, "both feeds");
        Assert.Same(boom, Assert.Single(errors));
        Assert.Equal(StreamState.CONNECTED, h.Stream.State);
        List<LogLine> logged = h.LinesAt(LogLevel.Error);
        Assert.Contains(logged, l => l.Message == "Touchline handler raised: InvalidOperationException");
        Assert.Contains(logged, l => l.Message == "Error handler raised: FormatException");
    }

    [Fact]
    public async Task AHandlerThatBlocksForeverDelaysNeitherReadingNorHeartbeatsNorStop()
    {
        await using var h = new StreamHarness();
        using var never = new ManualResetEventSlim();
        Thread? handlerThread = null;
        h.Stream.Message += (_, _) =>
        {
            handlerThread = Thread.CurrentThread;
            never.Wait();
        };
        try
        {
            h.Stream.Start();
            TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
            peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");
            StreamHarness.WaitUntil(() => handlerThread is not null, "the handler");
            peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"3"}""");

            h.Clock.Advance(TimeSpan.FromSeconds(30)); // the heartbeat is sent and answered
            StreamHarness.WaitUntil(() => h.Stream.HeartbeatAcks == 1, "the heartbeat ack");
            Assert.Equal("3", h.Stream.Snapshot("NSE|22")!["lp"]);
            Assert.Equal(StreamState.CONNECTED, h.Stream.State);

            var watch = Stopwatch.StartNew();
            h.Stream.Stop(TimeSpan.FromSeconds(1));
            watch.Stop();

            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(5));
            Assert.Equal(StreamState.CLOSED, h.Stream.State);
            Assert.True(handlerThread!.IsBackground);
            Assert.Equal(CallbacksThread, handlerThread.Name);
            Assert.Contains(
                h.LinesAt(LogLevel.Warning),
                l => l.Message == "a stream handler is still running after 1.0s; remaining handlers may run after Stop() returns");
        }
        finally
        {
            never.Set();
        }
    }

    [Fact]
    public async Task StopAndSubscribeFromInsideAHandlerWork()
    {
        await using var h = new StreamHarness();
        var returned = new List<string>();
        TimeSpan took = TimeSpan.MaxValue;
        bool warnedBeforeReturn = true;
        h.Stream.Touchline += (_, _) =>
        {
            var watch = Stopwatch.StartNew();
            h.Stream.SubscribeTouchline("NSE|23");
            lock (returned)
            {
                returned.Add("subscribe");
            }

            h.Stream.Stop();
            took = watch.Elapsed;
            warnedBeforeReturn = h.LinesAt(LogLevel.Warning).Any(l => l.Message.Contains("still running", StringComparison.Ordinal)
                || l.Message.Contains("did not stop", StringComparison.Ordinal));
            lock (returned)
            {
                returned.Add("stop");
            }
        };
        h.Stream.Start();
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.StartsWith("""{"t":"a",""", peer.NextFrame(), StringComparison.Ordinal);

        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");

        Assert.Equal("""{"t":"t","k":"NSE|23"}""", peer.NextFrame(StreamHarness.Wait));
        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CLOSED, "CLOSED");
        StreamHarness.WaitUntil(() => Count(returned) == 2, "the handler to return");
        Assert.Equal(["subscribe", "stop"], returned);
        // Waiting for itself, Stop() would return only after its 5 s timeout, having logged that it did not finish.
        Assert.False(warnedBeforeReturn, "Stop() inside a handler waited for the handlers");
        Assert.True(took < TimeSpan.FromSeconds(4), "Stop() inside a handler returns at once, took " + took);
    }

    [Fact]
    public async Task RunForeverInsideAHandlerIsInvalidOperation()
    {
        await using var h = new StreamHarness();
        Exception? fromSync = null;
        Exception? fromAsync = null;
        h.Stream.Message += (_, _) => fromSync = Record(() => h.Stream.RunForever());
        h.Stream.MessageAsync = async _ =>
        {
            await Task.Yield();
            fromAsync = await RecordAsync(() => h.Stream.RunForeverAsync(TestContext.Current.CancellationToken));
        };
        h.Stream.Start();

        h.Server.WaitForPeer(0).SendText("""{"t":"om","norenordno":"1"}""");

        StreamHarness.WaitUntil(() => fromSync is not null && fromAsync is not null, "both handlers");
        Assert.IsType<InvalidOperationException>(fromSync);
        Assert.IsType<InvalidOperationException>(fromAsync);
        Assert.Equal(StreamState.CONNECTED, h.Stream.State);
    }

    // --- async handlers (§9.6, §9.7)

    [Fact]
    public async Task AMessageAsyncTaskThatNeverCompletesBlocksNeitherReadingNorDisposeAsync()
    {
        await using var h = new StreamHarness();
        int calls = 0;
        h.Stream.MessageAsync = _ =>
        {
            Interlocked.Increment(ref calls);
            return new TaskCompletionSource().Task;
        };
        h.Stream.Start();
        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);

        peer.SendText("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}""");
        StreamHarness.WaitUntil(() => Volatile.Read(ref calls) == 1, "the first MessageAsync call");

        h.SendAndWaitRead(peer, """{"t":"tf","e":"NSE","tk":"22","lp":"2"}""");

        Assert.Equal("2", h.Stream.Snapshot("NSE|22")!["lp"]);
        Assert.Equal(1, Volatile.Read(ref calls)); // still waiting for the first task
        var watch = Stopwatch.StartNew();
        await h.Stream.DisposeAsync().AsTask().WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        watch.Stop();
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(8));
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
        Assert.Contains(
            h.LinesAt(LogLevel.Warning),
            l => l.Message == "a stream handler is still running 2.0s after close; the remaining handlers were abandoned");
    }

    [Fact]
    public async Task StopAsyncInsideAHandlerReturnsAtOnceAndTheCloseTimeoutStillEndsDelivery()
    {
        await using var h = new StreamHarness();
        var stopReturned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Stream.MessageAsync = async _ =>
        {
            Task stop = h.Stream.StopAsync();
            stopReturned.TrySetResult(stop.IsCompleted); // at once: completed before it returned, not after a wait
            await stop;
            await new TaskCompletionSource().Task; // never completes
        };
        Task runForever = h.Stream.RunForeverAsync(TestContext.Current.CancellationToken);
        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CONNECTED, "CONNECTED");
        var read = new List<string>();
        var reading = Task.Run(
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

        var watch = Stopwatch.StartNew();
        h.Server.WaitForPeer(0).SendText("""{"t":"om","norenordno":"1"}""");

        Assert.True(
            await stopReturned.Task.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken),
            "StopAsync() inside a handler returned a task still waiting");
        await runForever.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        await reading.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(8));
        Assert.Equal(["om"], read); // the message in flight still reaches the reader
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
        Assert.Contains(
            h.LinesAt(LogLevel.Warning),
            l => l.Message == "a stream handler is still running 2.0s after close; the remaining handlers were abandoned");
    }

    [Fact]
    public async Task AFailingMessageAsyncIsLoggedAndPassedToError()
    {
        await using var h = new StreamHarness();
        var errors = new List<Exception>();
        h.Stream.Error += (_, e) =>
        {
            lock (errors)
            {
                errors.Add(e);
            }
        };
        h.Stream.MessageAsync = async _ =>
        {
            await Task.Yield();
            throw new FormatException("synthetic async failure");
        };
        h.Stream.Start();

        h.Server.WaitForPeer(0).SendText("""{"t":"om","norenordno":"1"}""");

        StreamHarness.WaitUntil(() => Count(errors) == 1, "the error");
        Assert.IsType<FormatException>(errors[0]);
        Assert.Contains(h.LinesAt(LogLevel.Error), l => l.Message == "MessageAsync handler raised: FormatException");
    }

    [Fact]
    public async Task StateChangedAsyncRunsForEachTransitionAndIsGivenCloseTimeout()
    {
        await using var h = new StreamHarness();
        var states = new List<StreamState>();
        h.Stream.StateChangedAsync = s =>
        {
            lock (states)
            {
                states.Add(s);
            }

            return s == StreamState.CLOSED ? new TaskCompletionSource().Task : Task.CompletedTask;
        };
        h.Stream.Start();

        var watch = Stopwatch.StartNew();
        await h.Stream.StopAsync().WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);

        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1.9));
        Assert.Equal(
            [StreamState.CONNECTING, StreamState.AUTHENTICATING, StreamState.CONNECTED, StreamState.CLOSED], states);
        Assert.Contains(
            h.LinesAt(LogLevel.Warning),
            l => l.Message == "1 StateChangedAsync handler(s) still running 2.0s after close; abandoned");
    }

    // --- lifecycle

    [Fact]
    public async Task RunForeverAsyncCompletesOnceTheStreamHasEnded()
    {
        await using var h = new StreamHarness();
        int disconnects = 0;
        h.Stream.Connected += (_, _) => h.Stream.Stop(); // returns at once inside a handler
        h.Stream.Disconnected += (_, _) => Interlocked.Increment(ref disconnects);

        await h.Stream.RunForeverAsync(TestContext.Current.CancellationToken)
            .WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);

        Assert.Equal(StreamState.CLOSED, h.Stream.State);
        Assert.Equal(1, Volatile.Read(ref disconnects)); // every queued handler ran first
    }

    [Fact]
    public async Task CancellingRunForeverAsyncStopsTheStream()
    {
        await using var h = new StreamHarness();
        using var cancel = new CancellationTokenSource();
        h.Stream.Connected += (_, _) => cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => h.Stream.RunForeverAsync(cancel.Token).WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken));

        StreamHarness.WaitUntil(() => h.Stream.State == StreamState.CLOSED, "CLOSED");
        await Assert.ThrowsAsync<TradeSmartException>(() => h.Stream.StartAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFailedStartAsyncThrowsTheConnectErrorAndLeavesTheStreamClosed()
    {
        await using var h = new StreamHarness();
        h.Server.AckStatus = "Not_Ok";

        AuthenticationException e = await Assert.ThrowsAsync<AuthenticationException>(
            () => h.Stream.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal("WebSocket", e.Endpoint);
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
    }

    [Fact]
    public async Task StartGivesUpAfterItsTimeoutAndStopsTheStream()
    {
        await using var h = new StreamHarness();
        h.Server.AckStatus = null; // no ak: only Start's own timeout ends the wait (the engine's clock never moves)

        RequestTimeoutException e = Assert.Throws<RequestTimeoutException>(() => h.Stream.Start(TimeSpan.FromMilliseconds(200)));

        Assert.Equal("Stream did not connect within 0.2s", e.Message);
        Assert.Equal(StreamState.CLOSED, h.Stream.State);
    }

    [Fact]
    public async Task StartWhileRunningDoesNothingAndANegativeTimeoutIsRefused()
    {
        await using var h = new StreamHarness();
        h.Stream.Start();

        h.Stream.Start();
        await h.Stream.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, h.Server.Handshakes);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Stream.Stop(TimeSpan.FromSeconds(-1)));
    }

    // --- instruments (§2.6)

    [Fact]
    public async Task AnInvalidInstrumentsArgumentIsRequestValidationException()
    {
        await using var h = new StreamHarness();
        const string Message =
            "Invalid request parameters: instruments.0 (expected 'EXCH|TOKEN', (exchange, token) or a list of them)";

        Assert.Equal(Message, Assert.Throws<RequestValidationException>(() => h.Stream.SubscribeTouchline(22)).Message);
        Assert.Equal(Message, Assert.Throws<RequestValidationException>(() => h.Stream.SubscribeDepth(null!)).Message);
        Task pending = h.Stream.UnsubscribeTouchlineAsync(22, TestContext.Current.CancellationToken);
        Assert.Equal(Message, (await Assert.ThrowsAsync<RequestValidationException>(() => pending)).Message);
    }

    [Fact]
    public async Task SubscriptionsMadeBeforeStartAreSentOnConnect()
    {
        await using var h = new StreamHarness();
        h.Stream.SubscribeTouchline(new object[] { "nse|22", new ScripKey("BSE", "500325") });
        await h.Stream.SubscribeOrdersAsync(TestContext.Current.CancellationToken);

        await h.Stream.StartAsync(TestContext.Current.CancellationToken);

        TestWebSocketServer.Peer peer = h.Server.WaitForPeer(0);
        Assert.StartsWith("""{"t":"a",""", peer.NextFrame(), StringComparison.Ordinal);
        Assert.Equal("""{"t":"t","k":"BSE|500325#NSE|22"}""", peer.NextFrame()); // the replay is sorted
        Assert.Equal("""{"t":"o","actid":"TEST123"}""", peer.NextFrame());
        Assert.Equal(StreamState.CONNECTED, h.Stream.State);
    }

    [Fact]
    public async Task SubscribingAfterStopIsRefused()
    {
        await using var h = new StreamHarness();
        h.Stream.Start();
        await h.Stream.StopAsync();

        Assert.Throws<TradeSmartException>(() => h.Stream.SubscribePositions());
        await Assert.ThrowsAsync<TradeSmartException>(
            () => h.Stream.SubscribeDepthAsync("NSE|22", TestContext.Current.CancellationToken));
    }

    private static int Count<T>(List<T> list)
    {
        lock (list)
        {
            return list.Count;
        }
    }

    private static Exception? Record(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private static async Task<Exception?> RecordAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <summary>Records every event a stream raises, by name, with the thread it ran on.</summary>
    private sealed class Recorder
    {
        private readonly Lock _gate = new();
        private readonly List<string> _entries = [];
        private readonly List<(string?, bool)> _threads = [];
        private readonly List<Exception> _errors = [];

        public List<string> Entries
        {
            get
            {
                lock (_gate)
                {
                    return [.. _entries];
                }
            }
        }

        public List<(string? Name, bool Background)> Threads
        {
            get
            {
                lock (_gate)
                {
                    return [.. _threads];
                }
            }
        }

        public List<Exception> Errors
        {
            get
            {
                lock (_gate)
                {
                    return [.. _errors];
                }
            }
        }

        public void Attach(TradeSmartStream stream, bool states = true)
        {
            stream.Message += (_, m) => Add("Message:" + m.T);
            stream.Touchline += (_, m) => Add("Touchline:" + m.T);
            stream.Depth += (_, m) => Add("Depth:" + m.T);
            stream.OrderUpdate += (_, m) => Add("OrderUpdate:" + m.T);
            stream.Position += (_, m) => Add("Position:" + m.T);
            stream.Connected += (_, _) => Add("Connected");
            stream.Disconnected += (_, _) => Add("Disconnected");
            stream.Reconnected += (_, _) => Add("Reconnected");
            stream.Error += (_, e) =>
            {
                lock (_gate)
                {
                    _errors.Add(e);
                }

                Add("Error:" + e.GetType().Name);
            };
            if (states)
            {
                stream.StateChanged += (_, s) => Add("StateChanged:" + s);
            }
        }

        public void Add(string entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
                _threads.Add((Thread.CurrentThread.Name, Thread.CurrentThread.IsBackground));
            }
        }
    }
}

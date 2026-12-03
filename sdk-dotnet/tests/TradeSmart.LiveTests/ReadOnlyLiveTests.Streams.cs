using System.Diagnostics;
using System.Globalization;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>The stream half of the suite: touchline ticks and the live option chain.</summary>
public sealed partial class ReadOnlyLiveTests
{
    private static readonly TimeSpan StreamWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Touchline feeds through the events: INFY and RELIANCE at once, waiting up to
    /// <see cref="LiveLookups.TouchlineWait"/>; a feed from either is enough, and the test skips only when neither ticks.
    /// </summary>
    [Fact]
    public async Task ATouchlineTickThroughTheEvents()
    {
        using IDisposable gate = LiveGate.Enter();
        IReadOnlyList<string> keys = await TouchlineKeys();
        var ticks = new TouchlineTicks(keys);
        Exception? error = null;
        var watch = Stopwatch.StartNew();
        IReadOnlyDictionary<string, string>? snapshot = null;
        if (keys.Count > 0)
        {
            using var stream = TradeSmartStream.FromEnv();
            stream.Touchline += (_, message) => ticks.Observe(message); // a feed; the acknowledgement is not a tick
            stream.Error += (_, e) => Interlocked.CompareExchange(ref error, e, null);
            stream.Start();
            foreach (string key in keys)
            {
                stream.SubscribeTouchline(key);
            }

            await WaitFor(() => ticks.Count > 0 || Volatile.Read(ref error) is not null, LiveLookups.TouchlineWait);
            snapshot = stream.Snapshot(ticks.FirstTicked ?? keys[0]);
            stream.Stop();
        }

        FinishStreamTest("StreamTouchline:events", watch, ticks, error, snapshot);
    }

    /// <summary>Touchline feeds through <c>ReadAllAsync</c>, on the same two equities and the same wait.</summary>
    [Fact]
    public async Task ATouchlineTickThroughReadAllAsync()
    {
        using IDisposable gate = LiveGate.Enter();
        IReadOnlyList<string> keys = await TouchlineKeys();
        var ticks = new TouchlineTicks(keys);
        Exception? error = null;
        var watch = Stopwatch.StartNew();
        IReadOnlyDictionary<string, string>? snapshot = null;
        if (keys.Count > 0)
        {
            await using var stream = TradeSmartStream.FromEnv();
            stream.Error += (_, e) => Interlocked.CompareExchange(ref error, e, null);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            wait.CancelAfter(LiveLookups.TouchlineWait);
            IAsyncEnumerable<StreamMessage> messages = stream.ReadAllAsync(wait.Token);
            await stream.StartAsync(Ct);
            foreach (string key in keys)
            {
                await stream.SubscribeTouchlineAsync(key, Ct);
            }

            try
            {
                await foreach (StreamMessage message in messages)
                {
                    if (ticks.Observe(message))
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
            {
                // no tick within the wait
            }

            snapshot = stream.Snapshot(ticks.FirstTicked ?? keys[0]);
            await stream.StopAsync();
        }

        FinishStreamTest("StreamTouchline:ReadAllAsync", watch, ticks, error, snapshot);
    }

    [Fact]
    public async Task ALiveOptionChainOnNiftyThroughTheBlockingForm()
    {
        using IDisposable gate = LiveGate.Enter();
        NiftyOption option = await NiftyOptionOrSkip();
        await using var stream = TradeSmartStream.FromEnv();
        stream.Start();
        await WatchChain("LiveOptionChain:blocking", option, parameters => Task.FromResult(stream.OptionChain(Exchange.NFO, "NIFTY", parameters)));
        stream.Stop();
    }

    [Fact]
    public async Task ALiveOptionChainOnNiftyThroughTheAsyncForm()
    {
        using IDisposable gate = LiveGate.Enter();
        NiftyOption option = await NiftyOptionOrSkip();
        await using var stream = TradeSmartStream.FromEnv();
        await stream.StartAsync(Ct);
        await WatchChain("LiveOptionChain:async", option, parameters => stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, Ct));
        await stream.StopAsync();
    }

    /// <summary>
    /// Opens a live chain (count 2, centred on <paramref name="option"/>'s strike and expiry), waits for a few live ticks
    /// (<see cref="LiveChainTicks"/>: each contract's subscription acknowledgement is not one), checks the window's shape
    /// and records it. No live tick within the wait (market closed), no matching contract or the subscription limit
    /// skips the test.
    /// </summary>
    private async Task WatchChain(string test, NiftyOption option, Func<OptionChainParams, Task<LiveOptionChain>> open)
    {
        const int WantedTicks = 3;
        var ticks = new LiveChainTicks();
        var parameters = new OptionChainParams
        {
            Strike = option.Strike,
            Expiry = option.Expiry,
            Count = 2,
            Updated = (_, row) => ticks.Observe(row),
        };
        var watch = Stopwatch.StartNew();
        LiveOptionChain chain;
        try
        {
            chain = await open(parameters);
        }
        catch (ArgumentException e) when (LiveLookups.IsNoMatchingContract(e))
        {
            Assert.Skip(test + ": no NIFTY option contracts on NFO expiring " + option.Expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                + " in the script master the stream loaded");
            throw new UnreachableException();
        }
        catch (SubscriptionLimitException e)
        {
            Assert.Skip(test + ": the subscription limit refused the chain (" + e.GetType().Name + ")");
            throw new UnreachableException();
        }

        await using (chain)
        {
            await WaitFor(() => ticks.Count >= WantedTicks);
            IReadOnlyList<decimal> strikes = chain.Strikes;
            IReadOnlyList<ChainRow> rows = chain.Rows();
            LiveRecorder.Record(
                Suite,
                test,
                new Dictionary<string, object?>
                {
                    ["ms"] = watch.ElapsedMilliseconds,
                    ["live_ticks"] = (long)ticks.Count,
                    ["strikes"] = (long)strikes.Count,
                    ["rows"] = LiveRecorder.ShapeOf(rows, OwnIds),
                    ["snapshot"] = LiveRecorder.ShapeOf(chain.Snapshot(), OwnIds),
                },
                OwnIds);
            Assert.Equal(option.Expiry, chain.Expiry);
            if (ticks.Count == 0)
            {
                Assert.Skip(test + ": no live ticks within " + StreamWait.TotalSeconds + " s (market closed?)");
            }

            Assert.InRange(strikes.Count, 1, 4); // count 2: at most two listed strikes on each side
            Assert.Equal(strikes.Distinct().Order(), strikes);
            Assert.NotEmpty(rows);
            Assert.All(rows, row => Assert.Contains(row.Strike, strikes));
        }
    }

    /// <summary>Waits until <paramref name="done"/> holds or <paramref name="wait"/> (default <see cref="StreamWait"/>) has passed.</summary>
    private static async Task WaitFor(Func<bool> done, TimeSpan? wait = null)
    {
        TimeSpan limit = wait ?? StreamWait;
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed < limit)
        {
            await Task.Delay(200, Ct);
        }
    }

    private void FinishStreamTest(
        string test, Stopwatch watch, TouchlineTicks ticks, Exception? error, IReadOnlyDictionary<string, string>? snapshot)
    {
        LiveRecorder.Record(
            Suite,
            test,
            new Dictionary<string, object?>
            {
                ["ms"] = watch.ElapsedMilliseconds,
                ["ticks"] = (long)ticks.Count,
                ["error"] = error?.GetType().Name,
                ["snapshot"] = LiveRecorder.ShapeOf(snapshot, OwnIds),
            },
            OwnIds);
        Assert.Null(error);
        if (ticks.SkipReason() is { } reason)
        {
            Assert.Skip(reason);
        }
    }
}

using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The client-side rate limits (contract §3.4): sliding windows per group, waits in <c>wait</c> mode (orders capped at
/// <c>order_rate_limit_max_wait</c>), <c>raise</c> mode, cancellation, and one shared state for every thread and both
/// forms. Time is a <see cref="FakeClock"/>: nothing here sleeps in real time.
/// </summary>
public sealed class RateLimiterTests
{
    private const string Orders = RequestNames.OrdersGroup;
    private const string Quotes = RequestNames.QuotesGroup;
    private const string TpSeries = RequestNames.TpSeriesGroup;
    private const string OptionChain = RequestNames.OptionChainGroup;

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 4, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    /// <summary>A lowered minute window (the default is 600 since 2026-12-05) so a test fills it in 20 seconds.</summary>
    private static readonly ClientConfig TwoHundredPerMinute = ClientConfig.Default with { OrderRateLimitPerMinute = 200 };
    private static readonly TimeSpan Minute = TimeSpan.FromSeconds(60);

    public static TheoryData<bool> BothForms() => [false, true];

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task TenOrdersInASecondPassAndTheEleventhWaits(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(ClientConfig.Default);

        await Take(limiter, Orders, useAsync, times: 10);
        Assert.Empty(sleeper.Waits);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await Take(limiter, Orders, useAsync);

        Assert.Equal([TimeSpan.FromMilliseconds(750)], sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnOrderMayWaitExactlyTheMaxWait(bool useAsync)
    {
        var (_, sleeper, limiter) = Make(ClientConfig.Default);

        await Take(limiter, Orders, useAsync, times: 11);

        Assert.Equal([TimeSpan.FromSeconds(1)], sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task TwoHundredOrdersPerMinuteHold(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(TwoHundredPerMinute);
        await TakeEverySecond(limiter, clock, Orders, perSecond: 10, seconds: 20, useAsync);

        // t = 20 s: the second window is free, the minute window is full until t = 60 s: a 40 s wait is above the
        // 1 s order_rate_limit_max_wait, so the order is refused at once and nothing is recorded.
        var refused = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, Orders, useAsync));

        Assert.Equal("client-side rate limit for orders (200 per minute)", refused.Message);
        Assert.Equal("PlaceOrder", refused.Endpoint);
        Assert.Null(refused.HttpStatus);
        Assert.Equal(TimeSpan.FromSeconds(40), refused.RetryAfter);
        Assert.Empty(sleeper.Waits);

        clock.Advance(TimeSpan.FromSeconds(40));
        sleeper.Forbidden = true;
        await Take(limiter, Orders, useAsync, times: 10);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnOrderWaitsForTheMinuteWindowWithinALargerMaxWait(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(TwoHundredPerMinute with { OrderRateLimitMaxWait = 60 });
        await TakeEverySecond(limiter, clock, Orders, perSecond: 10, seconds: 20, useAsync);

        await Take(limiter, Orders, useAsync);

        Assert.Equal([TimeSpan.FromSeconds(40)], sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AMaxWaitOfZeroRefusesAnyOrderThatMustWait(bool useAsync)
    {
        var (_, sleeper, limiter) = Make(ClientConfig.Default with { OrderRateLimitMaxWait = 0 });
        await Take(limiter, Orders, useAsync, times: 10);

        var refused = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, Orders, useAsync));

        Assert.Equal("client-side rate limit for orders (10 per second)", refused.Message);
        Assert.Equal(TimeSpan.FromSeconds(1), refused.RetryAfter);
        Assert.Empty(sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task RaiseModeThrowsAtOnceWithRetryAfterAndRecordsNothing(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(ClientConfig.Default with { RateLimitMode = "raise" });
        await Take(limiter, Orders, useAsync, times: 10);
        clock.Advance(TimeSpan.FromMilliseconds(250));

        var refused = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, Orders, useAsync));

        Assert.Equal("client-side rate limit for orders (10 per second)", refused.Message);
        Assert.Equal(TimeSpan.FromMilliseconds(750), refused.RetryAfter);
        Assert.Null(refused.HttpStatus);
        Assert.Empty(sleeper.Waits);

        // Had the refused call been recorded at 0.25 s, the tenth order at 1 s would be refused.
        clock.Advance(TimeSpan.FromMilliseconds(750));
        await Take(limiter, Orders, useAsync, times: 10);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task RaiseModeAppliesToEveryGroup(bool useAsync)
    {
        var (_, _, limiter) = Make(ClientConfig.Default with { RateLimitMode = "raise" });
        await Take(limiter, Quotes, useAsync, times: 100);

        var refused = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, Quotes, useAsync));

        Assert.Equal("client-side rate limit for quotes (100 per second)", refused.Message);
        Assert.Equal("GetQuotes", refused.Endpoint);
        Assert.Equal(TimeSpan.FromSeconds(1), refused.RetryAfter);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task OptionChainSixthCallInASecondWaits(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(ClientConfig.Default);

        await Take(limiter, OptionChain, useAsync, times: 5);
        Assert.Empty(sleeper.Waits);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        await Take(limiter, OptionChain, useAsync);

        Assert.Equal([TimeSpan.FromMilliseconds(900)], sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task OptionChainSixtyPerMinuteWaitWithoutACap(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(ClientConfig.Default);
        await TakeEverySecond(limiter, clock, OptionChain, perSecond: 5, seconds: 12, useAsync);

        await Take(limiter, OptionChain, useAsync);

        Assert.Equal([TimeSpan.FromSeconds(48)], sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task OptionChainRefusalsNameTheirWindow(bool useAsync)
    {
        var (clock, _, limiter) = Make(ClientConfig.Default with { RateLimitMode = "raise" });
        await Take(limiter, OptionChain, useAsync, times: 5);

        var perSecond = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, OptionChain, useAsync));
        Assert.Equal("client-side rate limit for option_chain (5 per second)", perSecond.Message);
        Assert.Equal("GetOptionChain", perSecond.Endpoint);

        clock.Advance(TimeSpan.FromSeconds(1));
        await TakeEverySecond(limiter, clock, OptionChain, perSecond: 5, seconds: 11, useAsync);
        var perMinute = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, OptionChain, useAsync));
        Assert.Equal("client-side rate limit for option_chain (60 per minute)", perMinute.Message);
        Assert.Equal(TimeSpan.FromSeconds(48), perMinute.RetryAfter);
    }

    [Fact]
    public async Task TheOrderSettingsChangeOnlyTheOrdersGroup()
    {
        var config = ClientConfig.Default with
        {
            OrderRateLimitPerSecond = 30,
            OrderRateLimitPerMinute = 600,
            AlgoId = "ALGO1",
        };
        var (_, sleeper, limiter) = Make(config);

        await Take(limiter, Orders, useAsync: false, times: 30);
        Assert.Empty(sleeper.Waits);
        await Take(limiter, OptionChain, useAsync: false, times: 6);

        Assert.Equal([TimeSpan.FromSeconds(1)], sleeper.Waits);
    }

    [Fact]
    public async Task QuotesAndTpSeriesHaveTheirOwnWindowsWithoutACap()
    {
        var (clock, sleeper, limiter) = Make(ClientConfig.Default);

        await Take(limiter, Quotes, useAsync: false, times: 100);
        await Take(limiter, TpSeries, useAsync: false, times: 100);
        await Take(limiter, Orders, useAsync: false, times: 10);
        Assert.Empty(sleeper.Waits);

        clock.Advance(TimeSpan.FromSeconds(1));
        await TakeEverySecond(limiter, clock, Quotes, perSecond: 100, seconds: 9, useAsync: false);
        await Take(limiter, Quotes, useAsync: false);

        // 1000 quotes from 0 s to 9 s: the 1001st at 10 s waits until 60 s, far beyond the orders' 1 s cap.
        Assert.Equal([TimeSpan.FromSeconds(50)], sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task TpSeriesAllowsFiveHundredAMinuteAndQuotesAThousand(bool useAsync)
    {
        var (clock, sleeper, limiter) = Make(ClientConfig.Default with { RateLimitMode = "raise" });

        // 500 TPSeries calls in 5 s (100 a second, never over the second window), then the 501st in the same minute.
        await TakeEverySecond(limiter, clock, TpSeries, perSecond: 100, seconds: 5, useAsync);
        var tpRefused = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, TpSeries, useAsync));
        Assert.Equal("client-side rate limit for tpseries (500 per minute)", tpRefused.Message);
        Assert.Equal("TPSeries", tpRefused.Endpoint);
        Assert.Equal(TimeSpan.FromSeconds(55), tpRefused.RetryAfter);

        // The quotes group keeps its 1000 a minute.
        await TakeEverySecond(limiter, clock, Quotes, perSecond: 100, seconds: 10, useAsync);
        var quotesRefused = await Assert.ThrowsAsync<RateLimitException>(() => Take(limiter, Quotes, useAsync));
        Assert.Equal("client-side rate limit for quotes (1000 per minute)", quotesRefused.Message);
        Assert.Empty(sleeper.Waits);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnEndpointWithoutAGroupNeverWaits(bool useAsync)
    {
        var (_, sleeper, limiter) = Make(ClientConfig.Default with { RateLimitMode = "raise" });

        await Take(limiter, group: null, useAsync, times: 2000);

        Assert.Empty(sleeper.Waits);
    }

    [Fact]
    public async Task AnUnknownGroupIsAProgrammingError()
    {
        var (_, _, limiter) = Make(ClientConfig.Default);

        Assert.Throws<ArgumentException>(() => limiter.Acquire("place_order", "PlaceOrder", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(
            () => limiter.AcquireAsync("place_order", "PlaceOrder", TestContext.Current.CancellationToken).AsTask());
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnAlreadyCancelledCallThrowsAndTakesNoSlot(bool useAsync)
    {
        var (_, sleeper, limiter) = Make(ClientConfig.Default);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TakeOnce(limiter, OptionChain, useAsync, cts.Token));

        sleeper.Forbidden = true;
        await Take(limiter, OptionChain, useAsync, times: 5);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task CancellingTheWaitThrowsAndConsumesNoSlot(bool useAsync)
    {
        // The real waits on the fake clock's timers: the sixth call blocks until the test cancels it.
        var clock = new FakeClock(Start);
        var sleeper = new GuardedSleeper(new TimeProviderSleeper(clock));
        var limiter = new RateLimiter(ClientConfig.Default, clock, sleeper);
        await Take(limiter, OptionChain, useAsync, times: 5);
        clock.Advance(TimeSpan.FromMilliseconds(500));

        using var cts = new CancellationTokenSource();
        Task waiting = Begin(limiter, OptionChain, useAsync, cts.Token);
        clock.WaitForTimers(1);
        Assert.False(waiting.IsCompleted);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Generous, TestContext.Current.CancellationToken));
        Assert.Equal(0, clock.PendingTimers);

        // At 1 s the five calls of 0 s have left the window. Had the cancelled call been recorded at 0.5 s, the fifth
        // call now would have to wait (and the guard would fail it).
        sleeper.Forbidden = true;
        clock.Advance(TimeSpan.FromMilliseconds(500));
        await Take(limiter, OptionChain, useAsync, times: 5);
    }

    [Fact]
    public void EightThreadsAtOnceNeverExceedTheRate()
    {
        var clock = new FakeClock(Start);
        var limiter = new RateLimiter(ClientConfig.Default with { RateLimitMode = "raise" }, clock, new AdvancingSleeper(clock));
        int passed = 0;
        int refused = 0;
        Exception? unexpected = null;
        CancellationToken token = TestContext.Current.CancellationToken;
        using var barrier = new Barrier(8);

        Thread[] threads = [.. Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            barrier.SignalAndWait(token);
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    limiter.Acquire(Orders, "PlaceOrder", token);
                    Interlocked.Increment(ref passed);
                }
                catch (RateLimitException)
                {
                    Interlocked.Increment(ref refused);
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref unexpected, e, null);
                }
            }
        }) { IsBackground = true })];
        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        Assert.All(threads, thread => Assert.True(thread.Join(Generous)));
        Assert.Null(unexpected);
        Assert.Equal(10, passed);
        Assert.Equal(70, refused);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task EightCallersAtOnceShareOneWindowAndTheWaitersPassWhenItMoves(bool useAsync)
    {
        var clock = new FakeClock(Start);
        var limiter = new RateLimiter(ClientConfig.Default, clock, new TimeProviderSleeper(clock));
        int passed = 0;

        Task[] callers = [.. Enumerable.Range(0, 8).Select(_ => Begin(limiter, OptionChain, useAsync, TestContext.Current.CancellationToken)
            .ContinueWith(
                t =>
                {
                    t.GetAwaiter().GetResult();
                    Interlocked.Increment(ref passed);
                },
                TestContext.Current.CancellationToken,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default))];

        // Five pass at once; three wait on the clock, which does not move until the test moves it.
        clock.WaitForTimers(3);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref passed) == 5, Generous));
        Assert.Equal(5, Volatile.Read(ref passed));

        clock.Advance(TimeSpan.FromSeconds(1));
        await Task.WhenAll(callers).WaitAsync(Generous, TestContext.Current.CancellationToken);
        Assert.Equal(8, passed);
    }

    [Fact]
    public void WaitForIsZeroWhileTheCallsFitTheWindow()
    {
        var (clock, sleeper, limiter) = Make(TwoHundredPerMinute);

        Assert.Equal(TimeSpan.Zero, limiter.WaitFor(Orders, 200, Minute));
        limiter.Acquire(Orders, "PlaceOrder", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.Zero, limiter.WaitFor(Orders, 199, Minute));
        Assert.Empty(sleeper.Waits);
    }

    [Fact]
    public void WaitForIsTheTimeUntilTheOldestCallsLeaveTheWindow()
    {
        var (clock, _, limiter) = Make(TwoHundredPerMinute);

        // 10 calls at t = 0 s, 1 s, ..., 19 s: 200 in the minute window, the oldest ten at t = 0.
        for (int s = 0; s < 20; s++)
        {
            for (int i = 0; i < 10; i++)
            {
                limiter.Acquire(Orders, "PlaceOrder", TestContext.Current.CancellationToken);
            }

            clock.Advance(TimeSpan.FromSeconds(1));
        }

        // t = 20 s: 3 more need the 3 oldest (t = 0) to leave at t = 60 s; 11 more need one call of t = 1 s too.
        Assert.Equal(TimeSpan.FromSeconds(40), limiter.WaitFor(Orders, 3, Minute));
        Assert.Equal(TimeSpan.FromSeconds(41), limiter.WaitFor(Orders, 11, Minute));
        clock.Advance(TimeSpan.FromSeconds(40));
        Assert.Equal(TimeSpan.Zero, limiter.WaitFor(Orders, 10, Minute));
        Assert.Equal(TimeSpan.FromSeconds(1), limiter.WaitFor(Orders, 11, Minute));
    }

    [Fact]
    public void WaitForRecordsNothing()
    {
        var (_, sleeper, limiter) = Make(ClientConfig.Default);

        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(TimeSpan.Zero, limiter.WaitFor(Orders, 10, TimeSpan.FromSeconds(1)));
        }

        sleeper.Forbidden = true;
        for (int i = 0; i < 10; i++)
        {
            limiter.Acquire(Orders, "PlaceOrder", TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void WaitForMoreCallsThanTheWindowAllowsIsNever()
    {
        var (_, _, limiter) = Make(ClientConfig.Default with { OrderRateLimitPerMinute = 30 });

        Assert.Equal(TimeSpan.Zero, limiter.WaitFor(Orders, 30, Minute));
        Assert.Null(limiter.WaitFor(Orders, 31, Minute));
    }

    [Fact]
    public void WaitForWithoutAGroupIsZero()
    {
        var (_, _, limiter) = Make(ClientConfig.Default);

        Assert.Equal(TimeSpan.Zero, limiter.WaitFor(null, 1000, Minute));
    }

    [Fact]
    public void WaitForRefusesAnUnknownGroupOrWindow()
    {
        var (_, _, limiter) = Make(ClientConfig.Default);

        Assert.Throws<ArgumentException>(() => limiter.WaitFor("nope", 1, Minute));
        Assert.Throws<ArgumentException>(() => limiter.WaitFor(Orders, 1, TimeSpan.FromSeconds(30)));
        Assert.Throws<ArgumentOutOfRangeException>(() => limiter.WaitFor(Orders, 0, Minute));
    }

    private static (FakeClock Clock, AdvancingSleeper Sleeper, RateLimiter Limiter) Make(ClientConfig config)
    {
        var clock = new FakeClock(Start);
        var sleeper = new AdvancingSleeper(clock);
        return (clock, sleeper, new RateLimiter(config.Validate(), clock, sleeper));
    }

    private static string EndpointOf(string? group) => group switch
    {
        Orders => "PlaceOrder",
        Quotes => "GetQuotes",
        TpSeries => "TPSeries",
        OptionChain => "GetOptionChain",
        _ => "Limits",
    };

    /// <summary><paramref name="times"/> calls one after the other, in the blocking or the async form.</summary>
    private static async Task Take(RateLimiter limiter, string? group, bool useAsync, int times = 1)
    {
        for (int i = 0; i < times; i++)
        {
            await TakeOnce(limiter, group, useAsync, TestContext.Current.CancellationToken);
        }
    }

    private static async Task TakeOnce(
        RateLimiter limiter, string? group, bool useAsync, CancellationToken cancellationToken)
    {
        if (useAsync)
        {
            await limiter.AcquireAsync(group, EndpointOf(group), cancellationToken);
        }
        else
        {
            limiter.Acquire(group, EndpointOf(group), cancellationToken);
        }
    }

    /// <summary><paramref name="perSecond"/> calls at the start of each of <paramref name="seconds"/> seconds.</summary>
    private static async Task TakeEverySecond(
        RateLimiter limiter, FakeClock clock, string group, int perSecond, int seconds, bool useAsync)
    {
        for (int s = 0; s < seconds; s++)
        {
            await Take(limiter, group, useAsync, times: perSecond);
            clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>Starts one call that may block: the blocking form on its own thread, the async form as it is.</summary>
    private static Task Begin(RateLimiter limiter, string group, bool useAsync, CancellationToken cancellationToken) =>
        useAsync
            ? limiter.AcquireAsync(group, EndpointOf(group), cancellationToken).AsTask()
            : Task.Factory.StartNew(
                () => limiter.Acquire(group, EndpointOf(group), cancellationToken),
                TestContext.Current.CancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

    /// <summary>The real sleeper, until <see cref="Forbidden"/> makes any further wait fail the test.</summary>
    private sealed class GuardedSleeper(ISleeper inner) : ISleeper
    {
        public bool Forbidden { get; set; }

        public void Sleep(TimeSpan delay, CancellationToken cancellationToken)
        {
            Check(delay);
            inner.Sleep(delay, cancellationToken);
        }

        public ValueTask SleepAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Check(delay);
            return inner.SleepAsync(delay, cancellationToken);
        }

        private void Check(TimeSpan delay)
        {
            if (Forbidden)
            {
                throw new InvalidOperationException("unexpected wait of " + delay);
            }
        }
    }
}

using System.Diagnostics;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>
/// Read-only smoke tests against the real service. Opt-in: every test is skipped unless
/// <c>TRADESMART_LIVE_TESTS=1</c>, and refused when tests run in parallel (<see cref="LiveGate"/>). The owner starts it
/// after logging in with the Python SDK's login command (the saved login is shared):
/// <code>
/// docker compose run --rm -e TRADESMART_LIVE_TESTS=1 live dotnet test tests/TradeSmart.LiveTests -c Release
/// </code>
/// The client comes from <c>TradeSmart.FromEnv()</c>; every read goes through the blocking form, then the async one.
/// Only read methods are used (<c>LiveScanTests</c> in the main suite enforces it). A closed market, an empty account
/// or a missing contract skips a test with the reason; it never fails one. What was observed (shapes and latencies,
/// ids only as <c>*_matches</c>) goes to the git-ignored <c>.live-results/readonly.jsonl</c> (<see cref="LiveRecorder"/>),
/// never into the output.
/// </summary>
public sealed partial class ReadOnlyLiveTests(LiveClients clients) : IClassFixture<LiveClients>
{
    private const string Suite = "readonly";
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    private TradeSmart Client => clients.Client;

    private IReadOnlyCollection<string> OwnIds => clients.OwnIds;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly TodayIst => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Ist).DateTime);

    // --- account

    [Fact]
    public async Task Profile()
    {
        using IDisposable gate = LiveGate.Enter();
        UserDetails profile = await Both("Profile", Client.Profile, Client.ProfileAsync);
        Assert.Equal("Ok", profile.Stat);
    }

    [Fact]
    public async Task Margins()
    {
        using IDisposable gate = LiveGate.Enter();
        Limits limits = await Both("Margins", Client.Margins, Client.MarginsAsync);
        Assert.Equal("Ok", limits.Stat);
    }

    [Fact]
    public async Task Positions()
    {
        using IDisposable gate = LiveGate.Enter();
        Assert.NotNull(await Both("Positions", Client.Positions, Client.PositionsAsync));
    }

    [Fact]
    public async Task Holdings()
    {
        using IDisposable gate = LiveGate.Enter();
        Assert.NotNull(await Both("Holdings", c => Client.Holdings(null, c), c => Client.HoldingsAsync(null, c)));
    }

    [Fact]
    public async Task OrdersAndTheHistoryOfTheFirstOrder()
    {
        using IDisposable gate = LiveGate.Enter();
        IReadOnlyList<Order> orders = await Both("Orders", Client.Orders, Client.OrdersAsync);
        string? orderId = orders.Count == 0 ? null : orders[0].OrderId;
        if (orderId is null)
        {
            Assert.Skip("the order book is empty: no order history to read");
        }

        Assert.NotNull(await Both("OrderHistory", c => Client.OrderHistory(orderId, c), c => Client.OrderHistoryAsync(orderId, c)));
    }

    [Fact]
    public async Task Trades()
    {
        using IDisposable gate = LiveGate.Enter();
        Assert.NotNull(await Both("Trades", Client.Trades, Client.TradesAsync));
    }

    // Three tests, so an empty list ("no data", a skip) of one never hides the others.

    [Fact]
    public async Task PendingGtts()
    {
        using IDisposable gate = LiveGate.Enter();
        Assert.NotNull(await Both("PendingGtts", Client.PendingGtts, Client.PendingGttsAsync));
    }

    [Fact]
    public async Task TriggeredGtts()
    {
        using IDisposable gate = LiveGate.Enter();
        Assert.NotNull(await Both("TriggeredGtts", Client.TriggeredGtts, Client.TriggeredGttsAsync));
    }

    [Fact]
    public async Task GttAlertTypes()
    {
        using IDisposable gate = LiveGate.Enter();
        Assert.NotNull(await Both("GttAlertTypes", Client.GttAlertTypes, Client.GttAlertTypesAsync));
    }

    // --- market data

    [Fact]
    public async Task SearchAndQuote()
    {
        using IDisposable gate = LiveGate.Enter();
        string token = (await InfyEquity()).Token!;
        Quote quote = await Both("Quote", c => Client.Quote(Exchange.NSE, token, c), c => Client.QuoteAsync(Exchange.NSE, token, c));
        Assert.Equal("Ok", quote.Stat);
    }

    /// <summary>
    /// The margin a one-share CNC LIMIT buy of INFY would need, priced at the last traded price: a read (nothing is
    /// placed). No last price (no trading yet), or a margin read the account refuses (an API error such as an
    /// insufficient balance on an empty account; an authentication error still fails), skips it.
    /// </summary>
    [Fact]
    public async Task OrderMarginOfOneShare()
    {
        using IDisposable gate = LiveGate.Enter();
        ScripMatch match = await InfyEquity();
        Quote quote = await Once("Quote:for-margin", c => Client.QuoteAsync(Exchange.NSE, match.Token!, c));
        decimal last = quote.LastPrice ?? 0;
        if (last <= 0)
        {
            Assert.Skip("no last traded price for INFY: no margin to price");
        }

        var parameters = new OrderMarginParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = match.Tradingsymbol,
            Quantity = 1,
            Price = Prices.RoundToTick(last, quote.TickSize is { } tick && tick > 0 ? tick : 0.05m),
            Product = Product.CNC,
            TransactionType = TransactionType.BUY,
            OrderType = OrderType.LIMIT,
        };
        OrderMargin margin;
        try
        {
            margin = await Both("OrderMargin", c => Client.OrderMargin(parameters, c), c => Client.OrderMarginAsync(parameters, c));
        }
        catch (ApiException e) when (LiveLookups.MarginSkipReason(e) is { } reason)
        {
            // An account condition (an insufficient balance on an empty account): recorded by type, never by text.
            LiveRecorder.Record(
                Suite,
                "OrderMargin:refused",
                new Dictionary<string, object?> { ["error"] = e.GetType().Name, ["emsg_present"] = !string.IsNullOrWhiteSpace(e.Emsg) },
                OwnIds);
            Assert.Skip(reason);
            throw new UnreachableException();
        }

        Assert.NotNull(margin.Stat);
    }

    [Fact]
    public async Task SecurityInfo()
    {
        using IDisposable gate = LiveGate.Enter();
        string token = (await InfyEquity()).Token!;
        SecurityInfo info = await Both(
            "SecurityInfo", c => Client.SecurityInfo(Exchange.NSE, token, c), c => Client.SecurityInfoAsync(Exchange.NSE, token, c));
        Assert.Equal("Ok", info.Stat);
    }

    [Fact]
    public async Task IntradayAndDailyHistory()
    {
        using IDisposable gate = LiveGate.Enter();
        ScripMatch match = await InfyEquity();
        string token = match.Token!;
        string symbol = match.Tradingsymbol!;
        TimeInput from = TodayIst.AddDays(-10); // a trading day is an IST day
        TimeInput to = DateTimeOffset.UtcNow;
        var parameters = new HistoricalDataParams { From = from, To = to, Interval = "5" };
        Assert.NotNull(await Both(
            "HistoricalData",
            c => Client.HistoricalData(Exchange.NSE, token, parameters, c),
            c => Client.HistoricalDataAsync(Exchange.NSE, token, parameters, c)));
        Assert.NotNull(await Both(
            "DailyHistory",
            c => Client.DailyHistory(Exchange.NSE, symbol, from, to, c),
            c => Client.DailyHistoryAsync(Exchange.NSE, symbol, from, to, c)));
    }

    [Fact]
    public async Task OptionChainAroundANiftyOption()
    {
        using IDisposable gate = LiveGate.Enter();
        // The contract comes from the NFO script master (the nearest NIFTY expiry, a middle strike), not from a search
        // whose results need not hold an option.
        NiftyOption option = await NiftyOptionOrSkip();
        string symbol = option.Row["TradingSymbol"].Trim();
        Assert.NotNull(await Both(
            "OptionChain",
            c => Client.OptionChain(Exchange.NFO, symbol, option.Strike, 2, c),
            c => Client.OptionChainAsync(Exchange.NFO, symbol, option.Strike, 2, c)));
    }

    // --- instruments

    [Fact]
    public async Task TheNseScriptMasterDownloadsAndHasTheColumnsTheSdkReads()
    {
        using IDisposable gate = LiveGate.Enter();
        // One download: the async form finds the file just saved still fresh (until the next 07:00 IST refresh).
        string file = await Both(
            "DownloadInstruments:NSE",
            c => Client.DownloadInstruments(Exchange.NSE, null, c),
            c => Client.DownloadInstrumentsAsync(Exchange.NSE, null, c));
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows = await Both(
            "Instruments:NSE", c => Client.Instruments(Exchange.NSE, c), c => Client.InstrumentsAsync(Exchange.NSE, c));
        string[] columns = rows.Count == 0 ? [] : [.. rows[0].Keys];
        LiveRecorder.Record(
            Suite,
            "ScriptMaster:NSE",
            new Dictionary<string, object?> { ["file"] = Path.GetFileName(file), ["rows"] = (long)rows.Count, ["columns"] = columns },
            OwnIds);
        Assert.NotEmpty(rows);
        Assert.Contains("Token", columns);
        Assert.Contains("TradingSymbol", columns);
    }
    // --- helpers

    /// <summary>Runs <paramref name="call"/>, records its latency and the result's shape, and returns the result.</summary>
    private async Task<T> Observe<T>(string test, Func<Task<T>> call)
    {
        var watch = Stopwatch.StartNew();
        T result = await call();
        LiveRecorder.Record(
            Suite,
            test,
            new Dictionary<string, object?> { ["ms"] = watch.ElapsedMilliseconds, ["shape"] = LiveRecorder.ShapeOf(result, OwnIds) },
            OwnIds);
        return result;
    }

    /// <summary>
    /// The same read through the blocking form, then the async one; returns the blocking result. "No data"
    /// (<see cref="NotFoundException"/>) is an account or market condition: the test is skipped.
    /// </summary>
    private Task<T> Both<T>(string test, Func<CancellationToken, T> blocking, Func<CancellationToken, Task<T>> nonBlocking) =>
        SkipOnNoData(test, async () =>
        {
            T result = await Observe(test + ":blocking", () => Task.FromResult(blocking(Ct)));
            await Observe(test + ":async", () => nonBlocking(Ct));
            return result;
        });

    /// <summary>One read, recorded like <c>Both</c> and skipped the same way on "no data".</summary>
    private Task<T> Once<T>(string test, Func<CancellationToken, Task<T>> call) =>
        SkipOnNoData(test, () => Observe(test, () => call(Ct)));

    private static async Task<T> SkipOnNoData<T>(string test, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (NotFoundException e)
        {
            Assert.Skip(test + ": no data (" + e.GetType().Name + ")");
            throw new UnreachableException();
        }
    }

    /// <summary>An NSE equity match for INFY with a token (searched once per run), or the test is skipped.</summary>
    private async Task<ScripMatch> InfyEquity()
    {
        ScripMatch? found = await NseEquity("INFY");
        if (found is null)
        {
            Assert.Skip("no NSE -EQ match for INFY in the search results");
        }

        return found;
    }

    /// <summary>The NSE equity match of <paramref name="symbol"/> (<c>&lt;symbol&gt;-EQ</c> with a token), searched once per run.</summary>
    private Task<ScripMatch?> NseEquity(string symbol) => clients.Equity(symbol, async () =>
    {
        IReadOnlyList<ScripMatch> matches = await Both(
            "SearchInstruments:" + symbol, c => Client.SearchInstruments(symbol, c), c => Client.SearchInstrumentsAsync(symbol, c));
        return LiveLookups.NseEquity(matches, symbol);
    });

    /// <summary>
    /// The touchline keys of <see cref="LiveLookups.TouchlineSymbols"/>: each scrip is searched on its own, and a failed
    /// search for an account or market condition drops only that scrip, any other error fails the test
    /// (<see cref="LiveLookups.PlanTouchline"/>, <see cref="LiveLookups.Droppable"/>); with none found the test is skipped.
    /// </summary>
    private async Task<IReadOnlyList<string>> TouchlineKeys()
    {
        var lookups = new List<EquityLookup>();
        foreach (string symbol in LiveLookups.TouchlineSymbols)
        {
            try
            {
                lookups.Add(new EquityLookup(symbol, await NseEquity(symbol), null));
            }
            catch (Exception e) when (e is not OperationCanceledException || !Ct.IsCancellationRequested)
            {
                lookups.Add(new EquityLookup(symbol, null, e));
            }
        }

        TouchlinePlan plan = LiveLookups.PlanTouchline(lookups);
        if (plan.SkipReason is { } reason)
        {
            Assert.Skip(reason);
        }

        return plan.Keys;
    }

    /// <summary>The NIFTY option the chain tests centre on (from the NFO script master), or the test is skipped.</summary>
    private async Task<NiftyOption> NiftyOptionOrSkip()
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows = await Both(
            "Instruments:NFO", c => Client.Instruments(Exchange.NFO, c), c => Client.InstrumentsAsync(Exchange.NFO, c));
        NiftyOption? option = LiveLookups.FindNiftyOption(rows, TodayIst);
        if (option is null)
        {
            Assert.Skip("no current NIFTY option in the NFO script master");
        }

        return option;
    }
}

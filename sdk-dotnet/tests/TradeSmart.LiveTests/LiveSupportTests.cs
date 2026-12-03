using System.Text.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>
/// The live suite's own machinery, offline (no network, no credentials): these always run, so a run without the opt-in
/// executes tests and reports every live test as skipped.
/// </summary>
public sealed class LiveSupportTests
{
    private static readonly string[] OwnIds = ["OWN01"];

    // --- the gate

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData(" 1")]
    public void TheSuiteIsSkippedUnlessTheOptInIsExactlyOne(string? value)
    {
        string? reason = LiveGate.SkipReason(name => name == LiveGate.OptIn ? value : null);
        Assert.Equal("TRADESMART_LIVE_TESTS is not 1: the read-only live suite is opt-in", reason);
    }

    [Fact]
    public void TheOptInLetsTheSuiteRun()
    {
        Assert.Null(LiveGate.SkipReason(name => name == LiveGate.OptIn ? "1" : null));
    }

    [Fact]
    public void ThisAssemblyDisablesTestParallelization()
    {
        Assert.True(LiveGate.ParallelizationDisabled(typeof(LiveGate).Assembly));
        Assert.False(LiveGate.ParallelizationDisabled(typeof(TradeSmart).Assembly));
    }

    [Fact]
    public void ASerialRunIsAllowed()
    {
        Assert.Null(LiveGate.Refusal(true, ["TradeSmart.LiveTests.dll"], 0));
        Assert.Null(LiveGate.Refusal(true, ["x", "--parallel", "none"], 0));
        Assert.Null(LiveGate.Refusal(true, ["x", "--parallel=none"], 0));
    }

    [Theory]
    [InlineData(false, "", 0, "the assembly must disable test parallelization")]
    [InlineData(true, "--parallel collections", 0, "drop the --parallel option")]
    [InlineData(true, "--parallel=all", 0, "drop the --parallel option")]
    [InlineData(true, "-parallel assemblies", 0, "drop the --parallel option")]
    [InlineData(true, "--parallel", 0, "drop the --parallel option")]
    [InlineData(true, "", 1, "another live test is running at the same time")]
    public void AParallelRunIsRefused(bool disabled, string arguments, int running, string why)
    {
        string[] commandLine = ["x", .. arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        string? refusal = LiveGate.Refusal(disabled, commandLine, running);
        Assert.NotNull(refusal);
        Assert.StartsWith("the live suite runs serially and refuses parallel execution", refusal, StringComparison.Ordinal);
        Assert.EndsWith(why, refusal, StringComparison.Ordinal);
    }

    // --- the recorder

    private sealed record Account(string ClientId, string Uid, string Name, decimal Cash, IReadOnlyDictionary<string, object?> Raw);

    [Fact]
    public void AccountIdsBecomeMatchesAndSecretsAreRedacted()
    {
        var data = new Dictionary<string, object?>
        {
            ["client_id"] = "OWN01",
            ["user_id"] = "SOMEONE",
            ["account_id"] = null,
            ["actid"] = "OWN01",
            ["access_token"] = "abc",
            ["susertoken"] = "abc",
            ["code"] = "abc",
            ["token"] = "2885",
            ["Token"] = new string('a', 30),
            ["ms"] = 12L,
            ["model"] = new Account("OWN01", "OTHER", "INFY", 1.50m, new Dictionary<string, object?> { ["actid"] = "OWN01" }),
        };

        var clean = Assert.IsType<IReadOnlyDictionary<string, object?>>(LiveRecorder.Sanitize(data, OwnIds), exactMatch: false);

        Assert.Equal(true, clean["client_id_matches"]);
        Assert.Equal(false, clean["user_id_matches"]);
        Assert.Equal(false, clean["account_id_matches"]);
        Assert.Equal(true, clean["actid_matches"]);
        Assert.False(clean.ContainsKey("client_id"));
        Assert.Equal("<redacted>", clean["access_token"]);
        Assert.Equal("<redacted>", clean["susertoken"]);
        Assert.Equal("<redacted>", clean["code"]);
        Assert.Equal("2885", clean["token"]); // an instrument token
        Assert.Equal("<redacted>", clean["Token"]); // long: looks secret
        Assert.Equal(12L, clean["ms"]);
        var model = Assert.IsType<IReadOnlyDictionary<string, object?>>(clean["model"], exactMatch: false);
        Assert.Equal(true, model["ClientId_matches"]);
        Assert.Equal(false, model["Uid_matches"]);
        Assert.False(model.ContainsKey("Raw"));
        Assert.Equal(1.50m, model["Cash"]);
    }

    [Fact]
    public void AShapeHasTypesAndLengthsButNoValues()
    {
        var value = new Dictionary<string, object?>
        {
            ["rows"] = new List<Account> { new("OWN01", "X", "INFY", 2m, new Dictionary<string, object?>()), new("B", "Y", "TCS", 3m, new Dictionary<string, object?>()) },
            ["none"] = new List<string>(),
            ["at"] = DateTimeOffset.UnixEpoch,
            ["count"] = 3,
            ["flag"] = true,
            ["missing"] = null,
            ["exchange"] = Enums.Exchange.NSE,
        };

        string json = JsonSerializer.Serialize(LiveRecorder.ShapeOf(value, OwnIds));

        Assert.Equal(
            "{\"rows\":[{\"ClientId_matches\":true,\"Uid_matches\":false,\"Name\":\"string\",\"Cash\":\"decimal\"},\"length 2\"],"
            + "\"none\":[\"empty\"],\"at\":\"date\",\"count\":\"number\",\"flag\":\"boolean\",\"missing\":\"null\",\"exchange\":\"string\"}",
            json);
        Assert.DoesNotContain("INFY", json, StringComparison.Ordinal);
        Assert.DoesNotContain("OWN01", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordIsOneJsonLineAppendedToTheSuiteFile()
    {
        string folder = Path.Combine(Path.GetTempPath(), "tradesmart-live-" + Guid.NewGuid().ToString("N"));
        try
        {
            string file = LiveRecorder.Record("readonly", "Profile:blocking", new Dictionary<string, object?> { ["ms"] = 5L, ["uid"] = "OWN01" }, OwnIds, folder);
            LiveRecorder.Record("readonly", "Profile:async", new Dictionary<string, object?> { ["ms"] = 6L }, OwnIds, folder);

            Assert.Equal(Path.Combine(folder, "readonly.jsonl"), file);
            string[] lines = File.ReadAllLines(file);
            Assert.Equal(2, lines.Length);
            using var first = JsonDocument.Parse(lines[0]);
            Assert.Equal("Profile:blocking", first.RootElement.GetProperty("test").GetString());
            Assert.Equal(5, first.RootElement.GetProperty("ms").GetInt64());
            Assert.True(first.RootElement.GetProperty("uid_matches").GetBoolean());
            Assert.True(first.RootElement.TryGetProperty("at", out _));
            Assert.DoesNotContain("OWN01", lines[0], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("")]
    public void ASuiteMustBeAPlainFileName(string suite)
    {
        Assert.Throws<ArgumentException>(() => LiveRecorder.Record(suite, "t", new Dictionary<string, object?>(), OwnIds, Path.GetTempPath()));
    }

    [Fact]
    public void ResultsGoToTheIgnoredFolderOfTheSdk()
    {
        Assert.Equal(".live-results", Path.GetFileName(LiveRecorder.ResultsFolder));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(LiveRecorder.ResultsFolder)!, "TradeSmart.slnx")));
    }

    // --- the lookups

    private static Dictionary<string, string> Row(string instrument, string symbol, string expiry, string strike, string tradingSymbol) =>
        new()
        {
            ["Instrument"] = instrument,
            ["Symbol"] = symbol,
            ["Expiry"] = expiry,
            ["StrikePrice"] = strike,
            ["TradingSymbol"] = tradingSymbol,
        };

    [Fact]
    public void TheNiftyOptionIsTheMiddleStrikeOfTheNearestExpiry()
    {
        IReadOnlyDictionary<string, string>[] rows =
        [
            Row("OPTIDX", "NIFTY", "26-Nov-2026", "24000", "EXPIRED"), // before today
            Row("OPTIDX", "BANKNIFTY", "03-Dec-2026", "50000", "OTHER"),
            Row("FUTIDX", "NIFTY", "03-Dec-2026", "0", "FUTURE"),
            Row("OPTIDX", "NIFTY", "bad", "24000", "UNREADABLE"),
            Row("OPTIDX", "NIFTY", "10-DEC-2026", "24000", "LATER"),
            Row(" OPTIDX ", " NIFTY ", "03-dec-2026", "23900.00", "N-23900-PE"),
            Row("OPTIDX", "NIFTY", "03-Dec-2026", "24000", "N-24000-PE"),
            Row("OPTIDX", "NIFTY", "03-Dec-2026", "24000", "N-24000-CE"),
            Row("OPTIDX", "NIFTY", "03-Dec-2026", "24100", "N-24100-CE"),
            Row("OPTIDX", "NIFTY", "03-Dec-2026", "24200", "N-24200-CE"),
        ];

        NiftyOption? option = LiveLookups.FindNiftyOption(rows, new DateOnly(2026, 12, 1));

        // Strikes 23900, 24000, 24100, 24200: median 24050, closest 24000 and 24100, the lower one wins.
        Assert.NotNull(option);
        Assert.Equal(new DateOnly(2026, 12, 3), option.Expiry);
        Assert.Equal(24000m, option.Strike);
        Assert.Equal("N-24000-CE", option.Row["TradingSymbol"]);
    }

    [Fact]
    public void NoCurrentNiftyOptionIsNull()
    {
        IReadOnlyDictionary<string, string>[] rows = [Row("OPTIDX", "NIFTY", "26-Nov-2026", "24000", "EXPIRED")];
        Assert.Null(LiveLookups.FindNiftyOption(rows, new DateOnly(2026, 12, 1)));
        Assert.Null(LiveLookups.FindNiftyOption([], new DateOnly(2026, 12, 1)));
    }

    /// <summary>
    /// Only the chain's own "no contracts" refusal skips a live chain test: a parameter check (the count's range, an
    /// expiry close) is a regression and fails it.
    /// </summary>
    [Fact]
    public void OnlyTheNoMatchingContractRefusalSkipsAChainTest()
    {
        const string NoMatch = "no option contracts for symbol \"NIFTY\" on NFO expiring 2026-12-03; no option symbol of NFO starts with \"N\"";
        Assert.True(LiveLookups.IsNoMatchingContract(new ArgumentException(NoMatch)));
        Assert.False(LiveLookups.IsNoMatchingContract(new ArgumentOutOfRangeException("count", NoMatch)));
        Assert.False(LiveLookups.IsNoMatchingContract(new ArgumentException("unknown exchange for an expiry close: pass ExpiryTime explicitly", "exchange")));
        Assert.False(LiveLookups.IsNoMatchingContract(new ArgumentException("count must be between 1 and 50")));
        Assert.False(LiveLookups.IsNoMatchingContract(new InvalidOperationException(NoMatch)));
    }

    // --- account conditions

    /// <summary>
    /// A refused margin read (an API error such as an insufficient balance on an empty account) skips the test, naming
    /// the exception type and whether the server sent a message, never the message itself; an authentication error and
    /// anything that is not an API error fail it.
    /// </summary>
    [Fact]
    public void ARefusedMarginReadSkipsWithoutTheServersText()
    {
        const string Text = "Insufficient balance synthetic-detail";
        string? withText = LiveLookups.MarginSkipReason(
            new ApiException("OrderMargin failed: " + Text, "GetOrderMargin", 200, Text, null, null));
        string? blank = LiveLookups.MarginSkipReason(new ServerException("x", "GetOrderMargin", 502, null, null, null));

        Assert.Equal("OrderMargin: the account's margin read was refused (ApiException, server message present)", withText);
        Assert.Equal("OrderMargin: the account's margin read was refused (ServerException, no server message)", blank);
        Assert.DoesNotContain("synthetic-detail", withText, StringComparison.Ordinal);
        Assert.Null(LiveLookups.MarginSkipReason(new AuthenticationException("x", "GetOrderMargin", 401, Text, null, null)));
        Assert.Null(LiveLookups.MarginSkipReason(new InvalidOperationException(Text)));
        Assert.Null(LiveLookups.MarginSkipReason(new TradeSmartException(Text)));
    }

    // --- touchline ticks

    /// <summary>
    /// The touchline tests wait up to 45 s and watch two liquid NSE equities, INFY and RELIANCE (a 20 s quiet spell on
    /// one scrip once skipped both tests on 2026-12-01).
    /// </summary>
    [Fact]
    public void TheTouchlineTestsWait45SecondsOnInfyAndReliance()
    {
        Assert.Equal(TimeSpan.FromSeconds(45), LiveLookups.TouchlineWait);
        string[] symbols = ["INFY", "RELIANCE"];
        Assert.Equal(symbols, LiveLookups.TouchlineSymbols);
    }

    [Fact]
    public void TheTouchlineEquityIsTheExactNseEqMatchWithAToken()
    {
        ScripMatch[] matches =
        [
            new() { Exchange = "BSE", Tradingsymbol = "RELIANCE", Token = "500325" },
            new() { Exchange = "NSE", Tradingsymbol = "RELIANCEP1-EQ", Token = "1" },
            new() { Exchange = "NSE", Tradingsymbol = "RELIANCE-EQ", Token = null },
            new() { Exchange = "NSE", Tradingsymbol = "RELIANCE-EQ", Token = "2885" },
        ];

        Assert.Equal("2885", LiveLookups.NseEquity(matches, "RELIANCE")?.Token);
        Assert.Null(LiveLookups.NseEquity(matches, "INFY"));
        Assert.Null(LiveLookups.NseEquity([], "RELIANCE"));
    }

    /// <summary>
    /// A feed (<c>tf</c>) from either watched key is a tick; an acknowledgement (<c>tk</c>) or another key's feed is not;
    /// the test skips only when neither key ticked.
    /// </summary>
    [Fact]
    public void AFeedFromEitherEquityCountsAndOnlyNoFeedAtAllSkips()
    {
        var infyOnly = new TouchlineTicks(["NSE|1594", "NSE|2885"]);
        Assert.False(infyOnly.Observe(new TouchlineAck { Exchange = "NSE", Token = "1594" }));
        Assert.False(infyOnly.Observe(new TouchlineFeed { Exchange = "NSE", Token = "9999" }));
        Assert.False(infyOnly.Observe(new TouchlineFeed { Exchange = "BSE", Token = "1594" }));
        Assert.Equal(0, infyOnly.Count);
        Assert.Equal("no touchline tick from NSE|1594 or NSE|2885 within 45 s (market closed?)", infyOnly.SkipReason());

        Assert.True(infyOnly.Observe(new TouchlineFeed { Exchange = "NSE", Token = "1594" }));
        Assert.Equal(1, infyOnly.Count);
        Assert.Null(infyOnly.SkipReason());

        var relianceOnly = new TouchlineTicks(["NSE|1594", "NSE|2885"]);
        Assert.True(relianceOnly.Observe(new TouchlineFeed { Exchange = "NSE", Token = "2885" }));
        Assert.Null(relianceOnly.SkipReason());
        Assert.Equal("NSE|2885", relianceOnly.FirstTicked);
    }

    private static ScripMatch Equity(string symbol, string token) =>
        new() { Exchange = "NSE", Tradingsymbol = symbol + "-EQ", Token = token };

    /// <summary>A search that failed (a 5xx, a timeout, no data) drops only its own scrip: the test goes on with the other.</summary>
    [Fact]
    public void AFailedSearchDropsOnlyItsScrip()
    {
        TouchlinePlan plan = LiveLookups.PlanTouchline(
        [
            new EquityLookup("INFY", Equity("INFY", "1594"), null),
            new EquityLookup("RELIANCE", null, new ServerException("x", "SearchScrip", 502, null, null, null)),
        ]);

        Assert.Equal(["NSE|1594"], plan.Keys);
        Assert.Null(plan.SkipReason);

        TouchlinePlan other = LiveLookups.PlanTouchline(
        [
            new EquityLookup("INFY", null, new RequestTimeoutException("x")),
            new EquityLookup("RELIANCE", Equity("RELIANCE", "2885"), null),
        ]);
        Assert.Equal(["NSE|2885"], other.Keys);
    }

    /// <summary>Only when no scrip was found does the test skip, naming why for each (the error type, never its text).</summary>
    [Fact]
    public void NoScripFoundSkipsNamingEachReason()
    {
        TouchlinePlan plan = LiveLookups.PlanTouchline(
        [
            new EquityLookup("INFY", null, null),
            new EquityLookup("RELIANCE", null, new ServerException("synthetic-detail", "SearchScrip", 502, null, null, null)),
        ]);

        Assert.Empty(plan.Keys);
        Assert.Equal("no NSE equity for the touchline test: INFY (no NSE -EQ match), RELIANCE (ServerException)", plan.SkipReason);
    }

    /// <summary>
    /// Only an account or market condition drops a scrip: a server error, a timeout, a network error, no data
    /// (<see cref="NotFoundException"/>, named by its own type in the skip reason) or a skip inside the search.
    /// </summary>
    [Fact]
    public void EachDroppableSearchErrorDropsItsScripAndIsNamedInTheSkipReason()
    {
        TouchlinePlan plan = LiveLookups.PlanTouchline(
        [
            new EquityLookup("A", null, new ServerException("x", "SearchScrip", 502, null, null, null)),
            new EquityLookup("B", null, new RequestTimeoutException("x")),
            new EquityLookup("C", null, new NetworkException("x")),
            new EquityLookup("D", null, new NotFoundException("x", "SearchScrip", 200, null, null, null)),
            new EquityLookup("E", null, CaughtSkip()),
        ]);

        Assert.Empty(plan.Keys);
        Assert.Equal(
            "no NSE equity for the touchline test: A (ServerException), B (RequestTimeoutException), "
            + "C (NetworkException), D (NotFoundException), E (skipped)",
            plan.SkipReason);
    }

    /// <summary>
    /// Any other error is an SDK defect or a real failure, not an account condition: it fails the test (the same
    /// exception), even when another scrip was found.
    /// </summary>
    [Fact]
    public void AnyOtherSearchErrorFailsTheTest()
    {
        Exception[] defects =
        [
            new ResponseParseException("x", "SearchScrip", 200, "{}"),
            CaughtNullReference(),
            new ApiException("x", "SearchScrip", 200, null, null, null),
            new RateLimitException("x", "SearchScrip", 429, null, null, null, null),
            new InvalidOperationException("x"),
        ];
        foreach (Exception defect in defects)
        {
            Exception thrown = Assert.ThrowsAny<Exception>(() => LiveLookups.PlanTouchline(
            [
                new EquityLookup("INFY", Equity("INFY", "1594"), null),
                new EquityLookup("RELIANCE", null, defect),
            ]));
            Assert.Same(defect, thrown);
        }
    }

    private static NullReferenceException CaughtNullReference()
    {
        try
        {
            string? missing = Environment.GetEnvironmentVariable("TRADESMART_SYNTHETIC_NEVER_SET");
            _ = missing!.Length;
        }
        catch (NullReferenceException e)
        {
            return e;
        }

        throw new InvalidOperationException("unreachable");
    }

    private static Exception CaughtSkip()
    {
        try
        {
            Assert.Skip("no data");
        }
        catch (Exception e)
        {
            return e;
        }

        throw new InvalidOperationException("unreachable");
    }

    /// <summary>A login or configuration problem is no account condition: it fails the test (the same exception).</summary>
    [Fact]
    public void ALoginOrConfigurationProblemFailsTheTest()
    {
        var expired = new AuthenticationException("x", "SearchScrip", 401, null, null, null);
        var config = new ConfigurationException("x");

        Assert.Same(expired, Assert.Throws<AuthenticationException>(() => LiveLookups.PlanTouchline(
        [
            new EquityLookup("INFY", Equity("INFY", "1594"), null),
            new EquityLookup("RELIANCE", null, expired),
        ])));
        Assert.Same(config, Assert.Throws<ConfigurationException>(
            () => LiveLookups.PlanTouchline([new EquityLookup("INFY", null, config)])));
    }

    [Fact]
    public void WithoutAnyKeyTheTouchlineTestSkips()
    {
        var none = new TouchlineTicks([]);
        Assert.Equal("no NSE equity for the touchline test in the search results", none.SkipReason());
    }

    // --- live chain ticks

    private static ChainRow ChainRowOf(string token, decimal? lastPrice, int second) => new(
        25000m, "CE", "NIFTY03DEC2625000CE", token, lastPrice, null, null, null, null, null, null,
        new DateTimeOffset(2026, 12, 1, 10, 0, second, TimeSpan.FromHours(5.5)));

    /// <summary>
    /// The first priced value of each contract is its subscription acknowledgement (sent even when the market is closed)
    /// and is not a tick; a later update with a new time is; a repeat of the same time, or a row without a price, is not.
    /// </summary>
    [Fact]
    public void OnlyUpdatesAfterEachContractsAcknowledgementAreLiveTicks()
    {
        var ticks = new LiveChainTicks();

        Assert.False(ticks.Observe(ChainRowOf("50000", null, 0))); // no price yet
        Assert.False(ticks.Observe(ChainRowOf("50000", 10.00m, 0))); // the acknowledgement
        Assert.False(ticks.Observe(ChainRowOf("50001", 11.00m, 0))); // another contract's acknowledgement
        Assert.False(ticks.Observe(ChainRowOf("50000", 10.00m, 0))); // the same instant again
        Assert.Equal(0, ticks.Count);

        Assert.True(ticks.Observe(ChainRowOf("50000", 10.05m, 1)));
        Assert.False(ticks.Observe(ChainRowOf("50000", 10.05m, 1)));
        Assert.True(ticks.Observe(ChainRowOf("50001", 11.05m, 2)));
        Assert.Equal(2, ticks.Count);
    }
}

using System.Collections;
using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// Every typed read (contract §2.3, §4.3) against a loopback HTTP server answering with the shared
/// <c>specifications/test-fixtures/*_success.json</c>: the models parsed from it, the "no data" signal as an empty list,
/// the blocking and the async form alike, and a local <see cref="DateTime"/> refused before anything is sent.
/// </summary>
public sealed class ReadsTests
{
    private const string NoData = "{\"stat\":\"Not_Ok\",\"emsg\":\"Error Occurred : 5 \\\"no data\\\"\"}";

    private static readonly string[] AlertFamilies = ["ATP", "LTP"];

    private static readonly string Fixtures = Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "test-fixtures");

    /// <summary>Each read: its endpoint, fixture, both forms, and where its rows sit in the fixture.</summary>
    private static readonly Dictionary<string, ReadCase> Reads = new(StringComparer.Ordinal)
    {
        ["profile"] = new("UserDetails", "user_details_success.json", Shape.Object, c => c.Profile(), async c => await c.ProfileAsync()),
        ["margins"] = new("Limits", "limits_success.json", Shape.Object, c => c.Margins(), async c => await c.MarginsAsync()),
        ["positions"] = new(
            "PositionBook", "position_book_success.json", Shape.List, c => c.Positions(), async c => await c.PositionsAsync()),
        ["holdings"] = new(
            "Holdings", "holdings_success.json", Shape.List, c => c.Holdings(), async c => await c.HoldingsAsync()),
        ["orders"] = new("OrderBook", "order_book_success.json", Shape.List, c => c.Orders(), async c => await c.OrdersAsync()),
        ["order_history"] = new(
            "SingleOrdHist",
            "single_ord_hist_success.json",
            Shape.List,
            c => c.OrderHistory("26062000004241"),
            async c => await c.OrderHistoryAsync("26062000004241")),
        ["trades"] = new("TradeBook", "trade_book_success.json", Shape.List, c => c.Trades(), async c => await c.TradesAsync()),
        ["pending_gtts"] = new(
            "GetPendingGTTOrder",
            "pending_gtts_success.json",
            Shape.List,
            c => c.PendingGtts(),
            async c => await c.PendingGttsAsync()),
        ["triggered_gtts"] = new(
            "GetTrgOi", "triggered_gtts_success.json", Shape.List, c => c.TriggeredGtts(), async c => await c.TriggeredGttsAsync()),
        ["gtt_alert_types"] = new(
            "GetEnabledGTTs", "enabled_gtts_success.json", Shape.AlertTypes, c => c.GttAlertTypes(), async c => await c.GttAlertTypesAsync()),
        ["search_instruments"] = new(
            "SearchScrip",
            "search_scrip_success.json",
            Shape.Values,
            c => c.SearchInstruments("TCS"),
            async c => await c.SearchInstrumentsAsync("TCS")),
        ["quote"] = new(
            "GetQuotes", "get_quotes_success.json", Shape.Object, c => c.Quote(Exchange.NSE, "11536"), async c => await c.QuoteAsync("nse", "11536")),
        ["security_info"] = new(
            "GetSecurityInfo",
            "security_info_success.json",
            Shape.Object,
            c => c.SecurityInfo(Exchange.NSE, "11536"),
            async c => await c.SecurityInfoAsync(Exchange.NSE, "11536")),
        ["option_chain"] = new(
            "GetOptionChain",
            "option_chain_success.json",
            Shape.Values,
            c => c.OptionChain(Exchange.NFO, "NIFTY24NOV26C24000", 24000m, 2),
            async c => await c.OptionChainAsync(Exchange.NFO, "NIFTY24NOV26C24000", "24000", 2)),
        ["historical_data"] = new(
            "TPSeries", "tpseries_success.json", Shape.List, c => c.HistoricalData(Exchange.NSE, "22"), async c => await c.HistoricalDataAsync(Exchange.NSE, "22")),
        ["daily_history"] = new(
            "EODChartData",
            "eod_chart_success.json",
            Shape.EncodedList,
            c => c.DailyHistory(Exchange.NSE, "RELIANCE-EQ", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10)),
            async c => await c.DailyHistoryAsync(Exchange.NSE, "RELIANCE-EQ", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10))),
    };

    private enum Shape
    {
        /// <summary>One model from the success object.</summary>
        Object,

        /// <summary>A model per item of the success list.</summary>
        List,

        /// <summary>A model per row of the object's <c>values</c>.</summary>
        Values,

        /// <summary>A model per JSON-encoded string of the success list.</summary>
        EncodedList,

        /// <summary>The <c>ai_ts[].ai_t</c> strings.</summary>
        AlertTypes,
    }

    public static TheoryData<string> Names() => [.. Reads.Keys];

    public static TheoryData<string> ListNames() => [.. Reads.Where(pair => pair.Value.Shape != Shape.Object).Select(pair => pair.Key)];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task EachReadParsesItsFixtureInBothForms(string name)
    {
        ReadCase read = Reads[name];
        string fixture = await System.IO.File.ReadAllTextAsync(Path.Combine(Fixtures, read.Fixture), TestContext.Current.CancellationToken);
        await using var server = Respond(fixture);
        object blocking;
        object nonBlocking;
        using (TradeSmart client = Client(server))
        {
            blocking = read.Sync(client);
            nonBlocking = await read.Async(client);
        }

        await server.StopAsync();
        Assert.Equal(2, server.Requests.Count);
        Assert.All(server.Requests, request => Assert.Equal("/" + read.Endpoint, request.Path));

        List<object?> expected = ExpectedRows(read.Shape, JsonReader.Parse(fixture));
        Assert.NotEmpty(expected);
        foreach (object result in new[] { blocking, nonBlocking })
        {
            List<object> rows = Rows(result);
            Assert.Equal(expected.Count, rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                if (read.Shape == Shape.AlertTypes)
                {
                    Assert.Equal(expected[i], rows[i]);
                }
                else
                {
                    Assert.True(
                        JsonValues.Equal(ModelSupport.Raw((IReadOnlyDictionary<string, object?>)expected[i]!), RawOf(rows[i])),
                        name + " row " + i.ToString(CultureInfo.InvariantCulture) + " keeps its wire object as Raw");
                }
            }
        }

        Assert.Equal(blocking.GetType(), nonBlocking.GetType());
    }

    [Fact]
    public async Task TypedFieldsComeFromTheFixtures()
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => Reply(Fixture(Reads.Values.Single(read => "/" + read.Endpoint == request.Path).Fixture)));
        using (TradeSmart client = Client(server))
        {
            Quote quote = client.Quote(Exchange.NSE, "11536", Ct);
            Assert.Equal("TCS-EQ", quote.Tradingsymbol);
            IReadOnlyList<Candle> candles = await client.HistoricalDataAsync(Exchange.NSE, "22", cancellationToken: Ct);
            Assert.Equal(1583.50m, candles[0].Into);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1750672740), candles[0].Ssboe);
            IReadOnlyList<DailyCandle> days = client.DailyHistory(
                "nse", "RELIANCE-EQ", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10), Ct);
            Assert.Equal(3, days.Count);
            Assert.Equal(594.80m, days[0].Into);
            Assert.Equal(AlertFamilies, client.GttAlertTypes(Ct));
        }

        await server.StopAsync();
    }

    [Theory]
    [MemberData(nameof(ListNames))]
    public async Task NoDataIsAnEmptyListInBothForms(string name)
    {
        ReadCase read = Reads[name];
        await using var server = Respond(NoData);
        using (TradeSmart client = Client(server))
        {
            Assert.Empty(Rows(read.Sync(client)));
            Assert.Empty(Rows(await read.Async(client)));
        }

        await server.StopAsync();
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("margins")]
    [InlineData("quote")]
    [InlineData("security_info")]
    public async Task NoDataIsAnErrorForAnObjectRead(string name)
    {
        ReadCase read = Reads[name];
        await using var server = Respond(NoData);
        using (TradeSmart client = Client(server))
        {
            Assert.IsType<ApiException>(Record.Exception(() => read.Sync(client)));
            Assert.IsType<ApiException>(await Record.ExceptionAsync(() => read.Async(client)));
        }

        await server.StopAsync();
    }

    [Theory]
    [InlineData("search_instruments")]
    [InlineData("option_chain")]
    public async Task AValuesReadWithoutValuesIsAParseError(string name)
    {
        ReadCase read = Reads[name];
        await using var server = Respond("{\"stat\":\"Ok\"}");
        using (TradeSmart client = Client(server))
        {
            ResponseParseException error = Assert.IsType<ResponseParseException>(Record.Exception(() => read.Sync(client)));
            Assert.Equal(read.Endpoint, error.Endpoint);
            Assert.IsType<ResponseParseException>(await Record.ExceptionAsync(() => read.Async(client)));
        }

        await server.StopAsync();
        Assert.Equal(2, server.Requests.Count); // one per form (MaxRetries 0)
    }

    [Theory]
    [InlineData("[\"x\"]")]
    [InlineData("[1]")]
    public async Task AListItemThatIsNotAnObjectIsAParseError(string body)
    {
        await using var server = Respond(body);
        using (TradeSmart client = Client(server))
        {
            ResponseParseException error = Assert.Throws<ResponseParseException>(() => client.Orders(Ct));
            Assert.Contains("expected a JSON object", error.Message, StringComparison.Ordinal);
        }

        await server.StopAsync();
    }

    [Theory]
    [InlineData("{\"stat\":\"Ok\"}")]
    [InlineData("{\"stat\":\"Ok\",\"ai_ts\":null}")]
    [InlineData("[]")]
    public async Task NoAlertFamiliesIsAnEmptyList(string body)
    {
        await using var server = Respond(body);
        using (TradeSmart client = Client(server))
        {
            Assert.Empty(client.GttAlertTypes(Ct));
        }

        await server.StopAsync();
    }

    [Theory]
    [InlineData("{\"stat\":\"Ok\",\"ai_ts\":\"LTP\"}")]
    [InlineData("{\"stat\":\"Ok\",\"ai_ts\":[{\"ai_t\":1}]}")]
    [InlineData("{\"stat\":\"Ok\",\"ai_ts\":[\"LTP\"]}")]
    public async Task UnusableAlertFamiliesAreAParseError(string body)
    {
        await using var server = Respond(body);
        using (TradeSmart client = Client(server))
        {
            Assert.Throws<ResponseParseException>(() => client.GttAlertTypes(Ct));
        }

        await server.StopAsync();
    }

    [Theory]
    [InlineData("[\"{not json\"]")]
    [InlineData("[\"[1]\"]")]
    [InlineData("{\"stat\":\"Ok\"}")]
    public async Task AnUnusableDailyCandleIsAParseError(string body)
    {
        await using var server = Respond(body);
        using (TradeSmart client = Client(server))
        {
            Assert.Throws<ResponseParseException>(
                () => client.DailyHistory(Exchange.NSE, "RELIANCE-EQ", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10), Ct));
        }

        await server.StopAsync();
    }

    /// <summary>A local or unspecified <see cref="DateTime"/> is refused on field <c>time</c>; nothing is sent.</summary>
    [Theory]
    [InlineData(DateTimeKind.Local, false)]
    [InlineData(DateTimeKind.Unspecified, false)]
    [InlineData(DateTimeKind.Local, true)]
    [InlineData(DateTimeKind.Unspecified, true)]
    public async Task HistoricalDataRefusesALocalOrUnspecifiedDateTime(DateTimeKind kind, bool useAsync)
    {
        DateTime from = kind == DateTimeKind.Local ? DateTime.Now : new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Unspecified);
        await using var server = Respond(Fixture("tpseries_success.json"));
        Exception? error;
        using (TradeSmart client = Client(server))
        {
            var parameters = new HistoricalDataParams { From = from };
            error = useAsync
                ? await Record.ExceptionAsync(() => client.HistoricalDataAsync(Exchange.NSE, "22", parameters, Ct))
                : Record.Exception(() => client.HistoricalData(Exchange.NSE, "22", parameters, Ct));
        }

        await server.StopAsync();
        RequestValidationException refused = Assert.IsType<RequestValidationException>(error);
        Assert.Equal("time", Assert.Single(refused.Errors).Loc.Single());
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task HistoricalDataAcceptsAUtcDateTime()
    {
        await using var server = Respond(Fixture("tpseries_success.json"));
        using (TradeSmart client = Client(server))
        {
            var parameters = new HistoricalDataParams { From = DateTime.UtcNow, To = new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc) };
            Assert.Equal(5, client.HistoricalData(Exchange.NSE, "22", parameters, Ct).Count);
        }

        await server.StopAsync();
        Assert.Contains("\"et\":\"1796029200\"", Assert.Single(server.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionChainIsInItsOwnRateGroup()
    {
        var config = ClientConfig.Default with { RateLimitMode = "raise" };
        await using var server = Respond(Fixture("option_chain_success.json"));
        using (TradeSmart client = Client(server, config))
        {
            for (int i = 0; i < 5; i++)
            {
                client.OptionChain(Exchange.NFO, "NIFTY24NOV26C24000", "24000", 2, Ct);
            }

            RateLimitException limited = Assert.Throws<RateLimitException>(
                () => client.OptionChain(Exchange.NFO, "NIFTY24NOV26C24000", "24000", 2, Ct));
            Assert.Contains("option_chain (5 per second)", limited.Message, StringComparison.Ordinal);
        }

        await server.StopAsync();
        Assert.Equal(5, server.Requests.Count);
    }

    [Theory]
    [InlineData("", "strprc")]
    [InlineData("  ", "strprc")]
    [InlineData("abc", "strprc")]
    public async Task OptionChainRefusesABadStrike(string strike, string field)
    {
        await using var server = Respond(NoData);
        using (TradeSmart client = Client(server))
        {
            RequestValidationException refused = Assert.Throws<RequestValidationException>(
                () => client.OptionChain(Exchange.NFO, "NIFTY24NOV26C24000", strike, 2, Ct));
            Assert.Equal(field, Assert.Single(refused.Errors).Loc.Single());
        }

        await server.StopAsync();
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task EveryRefusedArgumentOfTheOptionChainIsNamed()
    {
        await using var server = Respond(NoData);
        using (TradeSmart client = Client(server))
        {
            RequestValidationException refused = Assert.Throws<RequestValidationException>(
                () => client.OptionChain(Exchange.NFO, null!, "abc", 0, Ct));
            Assert.Equal(["cnt", "strprc", "tsym"], refused.Errors.Select(e => (string)e.Loc.Single()).Order(StringComparer.Ordinal));
        }

        await server.StopAsync();
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void AnUnreadableFieldAndAnUnknownTimeShapeAreWarnings()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"request_time\":\"@@ReadsTests@@\"}"));
        harness.Transport.Reply(ScriptedReply.Ok("[{\"stat\":\"Ok\",\"al_id\":\"26111200000010\",\"d\":\"abc\"}]"));
        using TradeSmart client = harness.Create();

        Quote quote = client.Quote(Exchange.NSE, "2885", Ct);

        Gtt gtt = Assert.Single(client.PendingGtts(Ct));

        Assert.Null(quote.RequestTime);
        Assert.Null(gtt.TriggerValue);
        Assert.Equal("abc", gtt.Raw["d"]);
        List<string> warnings = [.. harness.AllLines
            .Where(line => line.Category == "tradesmart" && line.Level == Microsoft.Extensions.Logging.LogLevel.Warning)
            .Select(line => line.Message)];
        Assert.Contains("Could not parse field(s) d of a GetPendingGTTOrder record; set to null (original value kept in Raw)", warnings);
        Assert.Contains(warnings, line => line.StartsWith("Unrecognised timestamp format '", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NullTextArgumentsAreRefusedOnTheirWireKey()
    {
        await using var server = Respond(NoData);
        using (TradeSmart client = Client(server))
        {
            Assert.Equal("norenordno", Field(() => client.OrderHistory(null!)));
            Assert.Equal("stext", Field(() => client.SearchInstruments(null!)));
            Assert.Equal("token", Field(() => client.Quote(Exchange.NSE, null!)));
            Assert.Equal("token", Field(() => client.SecurityInfo(Exchange.NSE, null!)));
            Assert.Equal("token", Field(() => client.HistoricalData(Exchange.NSE, null!)));
            Assert.Equal("exch", Field(() => client.Quote(default, "2885")));
            Assert.Equal("tsym", Field(() => client.DailyHistory(Exchange.NSE, null!, 0, 1)));
            Assert.Equal("time", Field(() => client.DailyHistory(Exchange.NSE, "RELIANCE-EQ", default, 1)));
            Assert.Equal("prd", Field(() => client.Holdings(new HoldingsParams { Product = default })));
        }

        await server.StopAsync();
        Assert.Empty(server.Requests);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Field(Action call) =>
        (string)Assert.Single(Assert.Throws<RequestValidationException>(call).Errors).Loc.Single();

    private static string Fixture(string file) => System.IO.File.ReadAllText(Path.Combine(Fixtures, file));

    private static LoopbackHttpServer Respond(string body) =>
        new(_ => ServerAction.Respond, responder: _ => Reply(body));

    private static TradeSmart Client(LoopbackHttpServer server, ClientConfig? config = null) => new(
        "TEST123",
        new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = (config ?? ClientConfig.Default) with { BaseUrl = server.BaseUri.AbsoluteUri, MaxRetries = 0 },
        });

    /// <summary>The rows a read's fixture holds, as parsed JSON (the alert families as strings).</summary>
    private static List<object?> ExpectedRows(Shape shape, object? fixture) => shape switch
    {
        Shape.Object => [fixture],
        Shape.List => [.. (IReadOnlyList<object?>)fixture!],
        Shape.Values => [.. (IReadOnlyList<object?>)((IReadOnlyDictionary<string, object?>)fixture!)["values"]!],
        Shape.EncodedList => [.. ((IReadOnlyList<object?>)fixture!).Select(item => JsonReader.Parse((string)item!))],
        Shape.AlertTypes => [.. ((IReadOnlyList<object?>)((IReadOnlyDictionary<string, object?>)fixture!)["ai_ts"]!)
            .Select(item => ((IReadOnlyDictionary<string, object?>)item!)["ai_t"])],
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    /// <summary>A list result's items, or a model as a one-item list.</summary>
    private static List<object> Rows(object result) =>
        result is IEnumerable items and not string ? [.. items.Cast<object>()] : [result];

    private static object? RawOf(object model) => model.GetType().GetProperty("Raw")!.GetValue(model);

    private static string Reply(string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        return "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "
            + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + Encoding.Latin1.GetString(bytes);
    }

    private sealed record ReadCase(
        string Endpoint, string Fixture, Shape Shape, Func<TradeSmart, object> Sync, Func<TradeSmart, Task<object>> Async);
}

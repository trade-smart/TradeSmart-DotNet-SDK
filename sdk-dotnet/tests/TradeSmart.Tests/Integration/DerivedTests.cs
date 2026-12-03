using System.Diagnostics;
using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Analytics;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The derived reads <c>OptionGreeks</c>, <c>OptionChainSnapshot</c> and <c>Buildup</c> (contract §10.7, §11.3, §11.4),
/// blocking and async, end to end against the loopback HTTP server of the tests (<see cref="LoopbackHttpServer"/>): the
/// script master, <c>GetQuotes</c>, <c>GetOptionChain</c> and <c>TPSeries</c> are answered by path and token, so the
/// requests the server saw give the call order, and their arrival times give the async snapshot's concurrency. The
/// client is the harness's (fake clock, isolated environment) on the production transports.
/// </summary>
public sealed class DerivedTests
{
    private const string NoData = QuoteServer.NoData;

    private const string NotOk = "{\"stat\":\"Not_Ok\",\"emsg\":\"synthetic contract refusal\"}";

    private const string SessionExpired = "{\"stat\":\"Not_Ok\",\"emsg\":\"Session Expired :  Invalid Session Key\"}";

    private const double SecondsPerYear = 365 * 86_400;

    private static readonly TimeSpan Ist = new(5, 30, 0);

    /// <summary>The harness's start, 2026-11-30 15:00 IST.</summary>
    private static readonly DateTimeOffset Now = ClientHarness.Start;

    private static readonly DateTimeOffset DecemberExpiry = new(2026, 12, 29, 15, 30, 0, Ist);

    private static readonly DateTimeOffset NovemberExpiry = new(2026, 11, 24, 15, 30, 0, Ist);

    private static readonly DateTimeOffset JanuaryExpiry = new(2027, 1, 26, 15, 30, 0, Ist);

    public enum Form
    {
        Blocking,
        Async,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ================================================================================== OptionGreeks: before any request

    [Theory]
    [InlineData(Form.Blocking, "rate", double.NaN, "NaN")]
    [InlineData(Form.Async, "rate", double.PositiveInfinity, "Infinity")]
    [InlineData(Form.Blocking, "dividendYield", double.NegativeInfinity, "-Infinity")]
    [InlineData(Form.Async, "dividendYield", double.NaN, "NaN")]
    public async Task ANonFiniteRateOrDividendYieldIsRefusedBeforeAnyRequest(Form form, string name, double value, string text)
    {
        var options = name == "rate"
            ? new OptionGreeksParams { Rate = value, OptionPrice = "abc" }
            : new OptionGreeksParams { DividendYield = value, OptionPrice = "abc" };
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC24000CE", options));

        Assert.Equal(name, error.ParamName);
        Assert.StartsWith(name + " must be a finite number, got " + text, error.Message, StringComparison.Ordinal);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking, "optionPrice")]
    [InlineData(Form.Async, "optionPrice")]
    [InlineData(Form.Blocking, "underlyingPrice")]
    [InlineData(Form.Async, "spotPrice")]
    public async Task PriceTextThatIsNotADecimalIsRefusedNamingTheParameterButNotTheValue(Form form, string name)
    {
        const string Bad = "12,5x";
        OptionGreeksParams options = name switch
        {
            "optionPrice" => new() { OptionPrice = Bad },
            "underlyingPrice" => new() { UnderlyingPrice = Bad },
            _ => new() { SpotPrice = Bad },
        };
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC24000CE", options));

        Assert.Equal(name, error.ParamName);
        Assert.StartsWith(name + " must be a finite number", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Bad, error.Message, StringComparison.Ordinal);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ADefaultPriceInputIsRefusedLikeOtherNonNumbers(Form form)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { OptionPrice = default(PriceInput) }));

        Assert.Equal("optionPrice", error.ParamName);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task TheRateIsCheckedBeforeThePricesAndThePricesBeforeTheExchange(Form form)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException rate = await Assert.ThrowsAsync<ArgumentException>(() => GreeksOf(
            client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { Rate = double.NaN, SpotPrice = "x" }));
        ArgumentException price = await Assert.ThrowsAsync<ArgumentException>(() => GreeksOf(
            client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { SpotPrice = "x" }, Exchange.Of("XYZ")));

        Assert.Equal("rate", rate.ParamName);
        Assert.Equal("spotPrice", price.ParamName);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking, false)]
    [InlineData(Form.Async, false)]
    [InlineData(Form.Blocking, true)]
    [InlineData(Form.Async, true)]
    public async Task SpotAndUnderlyingPricesTogetherAreRefusedWithNothingSent(Form form, bool nonFinite)
    {
        var options = nonFinite
            ? new OptionGreeksParams { SpotPrice = double.NaN, UnderlyingPrice = double.PositiveInfinity }
            : new OptionGreeksParams { SpotPrice = 24000m, UnderlyingPrice = 24100m };
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC24000CE", options));

        Assert.StartsWith(
            "pass spotPrice (Black-Scholes-Merton) or underlyingPrice (Black-76), not both", error.Message, StringComparison.Ordinal);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking, "25:00")]
    [InlineData(Form.Async, "9:30")]
    [InlineData(Form.Blocking, "15:30:60")]
    [InlineData(Form.Async, "15:60")]
    [InlineData(Form.Blocking, " 15:30")]
    [InlineData(Form.Async, "١٥:٣٠")]
    [InlineData(Form.Blocking, "15:30+05:30")]
    [InlineData(Form.Async, "")]
    public async Task AMalformedExpiryTimeIsRefusedWithNothingSent(Form form, string expiryTime)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { ExpiryTime = expiryTime }));

        Assert.Equal("expiryTime", error.ParamName);
        Assert.StartsWith("expiryTime must be HH:MM[:SS] in IST", error.Message, StringComparison.Ordinal);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnUnknownExchangeOrANullSymbolIsRefusedWithNothingSent(Form form)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException exchange = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC24000CE", null, Exchange.Of("XYZ")));
        ArgumentNullException symbol = await Assert.ThrowsAsync<ArgumentNullException>(() => GreeksOf(client, form, null!, null));

        Assert.Equal("exchange", exchange.ParamName);
        Assert.Equal("tradingSymbol", symbol.ParamName);
        Assert.Empty(broker.Http.Requests);
    }

    [Fact]
    public void TheSymbolParameterIsSpelledAsInOptionChain()
    {
        string[] methods =
        [
            nameof(TradeSmart.OptionGreeks), nameof(TradeSmart.OptionGreeksAsync), nameof(TradeSmart.OptionChainSnapshot),
            nameof(TradeSmart.OptionChainSnapshotAsync), nameof(TradeSmart.OptionChain), nameof(TradeSmart.OptionChainAsync),
        ];

        Assert.All(methods, name => Assert.Equal(
            "tradingSymbol", typeof(TradeSmart).GetMethod(name)!.GetParameters()[1].Name));
    }

    [Fact]
    public async Task TheAsyncFormRefusesWhenAwaitedNeverFromTheCallItself()
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        Task<OptionGreeks>? greeks = null;
        Task<OptionChainSnapshot>? snapshot = null;
        Task<BuildupReading>? buildup = null;
        var nanRate = new OptionGreeksParams { Rate = double.NaN };
        Assert.Null(Record.Exception(() => { greeks = client.OptionGreeksAsync(Exchange.NFO, "X", nanRate, Ct); }));
        Assert.Null(Record.Exception(() => { snapshot = client.OptionChainSnapshotAsync(Exchange.Of("XYZ"), "X", 100, 1, Ct); }));
        Assert.Null(Record.Exception(() => { buildup = client.BuildupAsync(Exchange.Of("XYZ"), null!, Ct); }));

        await Assert.ThrowsAsync<ArgumentException>(() => greeks!);
        await Assert.ThrowsAsync<ArgumentException>(() => snapshot!);
        await Assert.ThrowsAnyAsync<TradeSmartException>(() => buildup!);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnOptionNotInTheScriptMasterIsRefusedAfterTheDownloadOnly(Form form)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "NIFTY26DEC99999CE", null));

        Assert.Equal("tradingSymbol", error.ParamName);
        Assert.DoesNotContain("99999", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip"], broker.Endpoints());
    }

    // ================================================================================== OptionGreeks: the flow

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task Black76OnTheSameExpiryFutureQuotesTheFutureThenTheOption(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35010", "24100.00").Quote("35001", "150.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, " nifty26dec24000ce ", null, "nfo");

        Assert.Equal(["zip", "GetQuotes", "GetQuotes"], broker.Endpoints());
        Assert.Equal(["35010", "35001"], broker.QuoteTokens());
        Assert.Contains("\"exch\":\"NFO\"", broker.Http.Requests[1].Body, StringComparison.Ordinal);
        double years = Years(Now, DecemberExpiry);
        Greeks.Greeks expected = OptionPricing.GreeksFromPrice(150.0, 24100.0, 24000.0, years, 0.065, "CE", "black76", 0.0, 0.05);
        Assert.Equal(
            Expected(expected, "NIFTY26DEC24000CE", 150.0, "NIFTY26DECFUT", 24100.0, 24100.0, true, "black76", 0.065, 0.0, DecemberExpiry),
            result);
        Assert.Equal("ok", result.Status);
        Assert.Equal(Ist, result.Expiry.Offset);
        Assert.Equal(Ist, result.CalculatedAt.Offset);
        Assert.Equal(Now, result.CalculatedAt);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ALaterFutureIsCarriedToTheOptionsExpiryWithTheDividendYield(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("36010", "50500.00").Quote("36001", "900.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(
            client, form, "BANKNIFTY26DEC50000PE", new OptionGreeksParams { Rate = 0.07, DividendYield = 0.01 });

        Assert.Equal(["36010", "36001"], broker.QuoteTokens());
        double optionYears = Years(Now, DecemberExpiry);
        double futureYears = Years(Now, JanuaryExpiry);
        double forward = 50500.0 * Math.Exp(-(0.07 - 0.01) * (futureYears - optionYears));
        Greeks.Greeks expected = OptionPricing.GreeksFromPrice(900.0, forward, 50000.0, optionYears, 0.07, "PE", "black76", 0.01, 0.05);
        Assert.Equal(
            Expected(expected, "BANKNIFTY26DEC50000PE", 900.0, "BANKNIFTY27JANFUT", 50500.0, forward, false, "black76", 0.07, 0.01, DecemberExpiry),
            result);
        Assert.NotEqual(50500.0, result.Forward);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AGivenOptionPriceSkipsTheOptionQuote(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35010", "24100.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { OptionPrice = "150.00" });

        Assert.Equal(["zip", "GetQuotes"], broker.Endpoints());
        Assert.Equal(["35010"], broker.QuoteTokens());
        Assert.Equal(150.0, result.OptionPrice);
        Assert.Equal("ok", result.Status);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AGivenUnderlyingPriceIsTheForwardAndNoFutureIsSelected(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35001", "150.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { UnderlyingPrice = 24100L });

        Assert.Equal(["35001"], broker.QuoteTokens());
        Greeks.Greeks expected = OptionPricing.GreeksFromPrice(
            150.0, 24100.0, 24000.0, Years(Now, DecemberExpiry), 0.065, "CE", "black76", 0.0, 0.05);
        Assert.Equal(
            Expected(expected, "NIFTY26DEC24000CE", 150.0, null, 24100.0, 24100.0, null, "black76", 0.065, 0.0, DecemberExpiry),
            result);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AGivenSpotPriceSelectsBlackScholesWithNoForward(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35001", "150.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(
            client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { SpotPrice = 23950.5, DividendYield = 0.012 });

        Assert.Equal(["35001"], broker.QuoteTokens());
        Greeks.Greeks expected = OptionPricing.GreeksFromPrice(
            150.0, 23950.5, 24000.0, Years(Now, DecemberExpiry), 0.065, "CE", "bsm", 0.012, 0.05);
        Assert.Equal(
            Expected(expected, "NIFTY26DEC24000CE", 150.0, null, 23950.5, null, null, "bsm", 0.065, 0.012, DecemberExpiry),
            result);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task BothPricesGivenMeanNoQuoteAtAll(Form form)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(
            client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { OptionPrice = 150m, UnderlyingPrice = "24100" });

        Assert.Equal(["zip"], broker.Endpoints());
        Assert.Equal("ok", result.Status);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ANonFinitePriceCountsAsNoPriceAndIsNotQuoted(Form form)
    {
        await using var broker = new QuoteServer();
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks option = await GreeksOf(
            client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { OptionPrice = double.NaN, UnderlyingPrice = 24100.0 });
        OptionGreeks underlying = await GreeksOf(
            client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { OptionPrice = 150.0, UnderlyingPrice = double.NegativeInfinity });

        Assert.Equal("no_price", option.Status);
        Assert.Null(option.OptionPrice);
        Assert.Null(option.Price);
        Assert.Equal("no_price", underlying.Status);
        Assert.Null(underlying.UnderlyingPrice);
        Assert.Null(underlying.Forward);
        Assert.Null(underlying.UnderlyingTradingsymbol);
        Assert.Empty(broker.QuoteTokens());
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AQuoteWithNoLastPriceGivesNoPrice(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35010", "24100.00").Reply("35001", Json("{\"stat\":\"Ok\",\"exch\":\"NFO\",\"token\":\"35001\"}"));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26DEC24000CE", null);

        Assert.Equal("no_price", result.Status);
        Assert.Null(result.OptionPrice);
        Assert.Equal(24100.0, result.UnderlyingPrice);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnExpiredOptionIsNotQuotedAndUsesTheFuture(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35010", "24500.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26NOV24000CE", null);

        Assert.Equal(["zip", "GetQuotes"], broker.Endpoints());
        Assert.Equal(["35010"], broker.QuoteTokens());
        double optionYears = Years(Now, NovemberExpiry);
        double forward = 24500.0 * Math.Exp(-(0.065 - 0.0) * (Years(Now, DecemberExpiry) - optionYears));
        Assert.Equal("expired", result.Status);
        Assert.Null(result.OptionPrice);
        Assert.Equal(forward, result.Forward);
        Assert.Equal(forward - 24000.0, result.Price);
        Assert.Equal(optionYears, result.YearsToExpiry);
        Assert.True(result.YearsToExpiry < 0);
        Assert.False(result.SameExpiryFuture);
        Assert.Equal("NIFTY26DECFUT", result.UnderlyingTradingsymbol);
    }

    [Theory]
    [InlineData(Form.Blocking, 200, NotOk)]
    [InlineData(Form.Async, 200, NotOk)]
    [InlineData(Form.Blocking, 404, NotOk)]
    [InlineData(Form.Async, 404, "{}")]
    [InlineData(Form.Blocking, 200, "not json")]
    [InlineData(Form.Async, 200, "{\"stat\":\"Ok\",\"lp\":\"abc\"}")]
    public async Task AnExpiredOptionWhoseFutureQuoteFailsForThatContractHasNoPrice(Form form, int status, string body)
    {
        await using var broker = new QuoteServer();
        broker.Reply("35010", Http(status, body));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26NOV24000CE", null);

        Assert.Equal(["35010"], broker.QuoteTokens());
        Assert.Equal("no_price", result.Status);
        Assert.Null(result.UnderlyingPrice);
        Assert.Null(result.Forward);
        Assert.Null(result.Price);
        Assert.Equal("NIFTY26DECFUT", result.UnderlyingTradingsymbol);
    }

    [Theory]
    [InlineData(Form.Blocking, 401, "{}")]
    [InlineData(Form.Async, 200, SessionExpired)]
    [InlineData(Form.Blocking, 500, "{}")]
    [InlineData(Form.Async, 429, "{}")]
    public async Task AnExpiredOptionWhoseFutureQuoteFailsOtherwisePropagates(Form form, int status, string body)
    {
        await using var broker = new QuoteServer();
        broker.Reply("35010", Http(status, body));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        Exception error = await Assert.ThrowsAnyAsync<ApiException>(() => GreeksOf(client, form, "NIFTY26NOV24000CE", null));

        Assert.NotEqual(typeof(ApiException), error.GetType());
        Assert.Equal(["35010"], broker.QuoteTokens());
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ALiveOptionWhoseFutureQuoteFailsPropagatesEvenForThatContract(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Reply("35010", Json(NotOk));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        Exception? error = await Record.ExceptionAsync(() => GreeksOf(client, form, "NIFTY26DEC24000CE", null));

        Assert.IsType<ApiException>(error);
        Assert.Equal(["zip", "GetQuotes"], broker.Endpoints());
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task TheClockIsReadOnceBeforeTheQuotes(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35010", "24100.00").Quote("35001", "150.00");
        using var harness = new ClientHarness();
        broker.OnQuote = () => harness.Clock.Advance(TimeSpan.FromMinutes(7));
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26DEC24000CE", null);

        Assert.Equal(Now.AddMinutes(14), harness.Clock.GetUtcNow());
        Assert.Equal(Now, result.CalculatedAt);
        Assert.Equal(Years(result.CalculatedAt, result.Expiry), result.YearsToExpiry);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnExpiryTimeOverridesTheCloseForTheExpiredCheckAndTheYears(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("35010", "24100.00").Quote("35001", "150.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionGreeks result = await GreeksOf(client, form, "NIFTY26DEC24000CE", new OptionGreeksParams { ExpiryTime = "14:00:30" });

        var expiry = new DateTimeOffset(2026, 12, 29, 14, 0, 30, Ist);
        Assert.Equal(expiry, result.Expiry);
        Assert.Equal(Years(Now, expiry), result.YearsToExpiry);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnAbsurdRateThatOverflowsTheCarryIsRefusedAfterTheQuotes(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Quote("36010", "50500.00").Quote("36001", "900.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => GreeksOf(client, form, "BANKNIFTY26DEC50000PE", new OptionGreeksParams { Rate = -1e6 }));

        Assert.Equal("rate", error.ParamName);
        Assert.Equal(["36010", "36001"], broker.QuoteTokens());
    }

    // ================================================================================== OptionChainSnapshot

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task TheSnapshotIsOneOptionChainThenOneQuotePerContract(Form form)
    {
        await using var broker = new QuoteServer { Chain = Fixtures.Text("option_chain_success.json") };
        broker.Quote("175200", "12.50", oi: "1000", volume: "10")
            .Quote("144182", "8.25", oi: "2000", volume: "20")
            .Quote("175201", "30.00", oi: "1500", volume: "30")
            .Reply("144183", Json(Fixtures.Text("get_quotes_success.json")));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionChainSnapshot snapshot = await SnapshotOf(client, form, "nfo", "TCS30JUN26C2280", "2290", 2);

        Assert.Equal("GetOptionChain", broker.Endpoints()[0]);
        Assert.Equal(["GetOptionChain", "GetQuotes", "GetQuotes", "GetQuotes", "GetQuotes"], broker.Endpoints());
        if (form == Form.Blocking)
        {
            Assert.Equal(["175200", "144182", "175201", "144183"], broker.QuoteTokens());
        }
        else
        {
            Assert.Equal(["144182", "144183", "175200", "175201"], broker.QuoteTokens().Order(StringComparer.Ordinal));
        }

        string chain = broker.Http.Requests[0].Body!;
        Assert.Contains("\"exch\":\"NFO\"", chain, StringComparison.Ordinal);
        Assert.Contains("\"tsym\":\"TCS30JUN26C2280\"", chain, StringComparison.Ordinal);
        Assert.Contains("\"strprc\":\"2290\"", chain, StringComparison.Ordinal);
        Assert.Contains("\"cnt\":\"2\"", chain, StringComparison.Ordinal);
        Assert.Equal("NFO", snapshot.Exchange);
        Assert.Equal("TCS30JUN26C2280", snapshot.Tradingsymbol);
        Assert.Equal(Now, snapshot.FetchedAt);
        Assert.Equal(Ist, snapshot.FetchedAt.Offset);
        Assert.Empty(snapshot.Missing);
        Assert.Equal(
            [
                Row(2280.00m, "CE", "TCS30JUN26C2280", "175200", 12.50m, 1000m, 10m, 100.00m),
                Row(2280.00m, "PE", "TCS30JUN26P2280", "175201", 30.00m, 1500m, 30m, 100.00m),
                Row(2300.00m, "CE", "TCS30JUN26C2300", "144182", 8.25m, 2000m, 20m, 100.00m),
                Row(2300.00m, "PE", "TCS30JUN26P2300", "144183", 2099.00m, null, 1881324m, 2125.00m),
            ],
            snapshot.Rows);
        Assert.Equal(Analytics.Analytics.Pcr(snapshot.Rows), snapshot.Pcr());
        Assert.Equal(1500m / 3000m, snapshot.Pcr());
        Assert.Equal(62711.8m, snapshot.Pcr("volume"));
        MaxPain? pain = snapshot.MaxPain();
        Assert.NotNull(pain);
        Assert.Equal(2280m, pain.Strike);
        Assert.Equal(new Dictionary<decimal, decimal> { [2280m] = 0m, [2300m] = 20000m }, pain.Payouts);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ContractSpecificFailuresAndUnusableContractsGoToMissing(Form form)
    {
        await using var broker = new QuoteServer { Chain = MixedChain };
        broker.Quote("501", "5.00", oi: "100")
            .Reply("502", Json(NotOk))
            .Reply("503", Http(404, "{}"))
            .Reply("504", Json("not json"))
            .Quote("507", "1.00")
            .Quote("510", "2.00", oi: "300")
            .Quote("511", "3.00", oi: "200");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionChainSnapshot snapshot = await SnapshotOf(client, form, Exchange.NFO, "SYN26DEC100CE", 100m, 3);

        string[] quoted = ["501", "502", "503", "504", "507", "510", "511"];
        if (form == Form.Blocking)
        {
            Assert.Equal(quoted, broker.QuoteTokens());
        }
        else
        {
            Assert.Equal(quoted, broker.QuoteTokens().Order(StringComparer.Ordinal));
        }

        Assert.Equal(["SYN26DEC100PE", "503", "504", "SYN26DEC120CE", "120.50 PE", "507", "? XX", "? ?"], snapshot.Missing);
        Assert.Equal(
            [
                Row(90.0m, "CE", "SYN26DEC90CE", "511", 3.00m, 200m, 50m, 100.00m),
                Row(90m, "PE", "SYN26DEC90PE", "510", 2.00m, 300m, 50m, 100.00m),
                Row(100.00m, "CE", "SYN26DEC100CE", "501", 5.00m, 100m, 50m, 100.00m),
            ],
            snapshot.Rows);
    }

    [Theory]
    [InlineData(Form.Blocking, 401, "{}", typeof(AuthenticationException))]
    [InlineData(Form.Async, 200, SessionExpired, typeof(AuthenticationException))]
    [InlineData(Form.Blocking, 429, "{}", typeof(RateLimitException))]
    [InlineData(Form.Async, 500, "{}", typeof(ServerException))]
    [InlineData(Form.Blocking, 503, NotOk, typeof(ServerException))]
    public async Task AnyOtherQuoteErrorPropagates(Form form, int status, string body, Type expected)
    {
        await using var broker = new QuoteServer { Chain = Fixtures.Text("option_chain_success.json") };
        broker.Reply("144182", Http(status, body));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        Exception? error = await Record.ExceptionAsync(() => SnapshotOf(client, form, Exchange.NFO, "TCS30JUN26C2280", 2290, 2));

        Assert.IsType(expected, error);
        if (form == Form.Blocking)
        {
            Assert.Equal(["175200", "144182"], broker.QuoteTokens());
        }
    }

    [Fact]
    public async Task TheAsyncSnapshotKeepsExactlyTenQuotesInFlight()
    {
        // Every quote is held unanswered: the server counts each one in, none out, so what arrives is what is in flight.
        // Ten arrive (the slots fill), and no eleventh while they are held.
        await using var broker = new QuoteServer { Chain = Chain(30) };
        broker.Hold = _ => true;
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task<OptionChainSnapshot> call = client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, 8, cancel.Token);
        await WaitUntil(() => broker.QuoteArrivals >= 10);
        await Task.Delay(300, Ct);
        int inFlight = broker.QuoteArrivals;
        await cancel.CancelAsync();
        _ = await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        client.Dispose(); // before the server stops: its idle connections close
        await broker.Http.StopAsync();

        Assert.Equal(10, inFlight);
    }

    [Fact]
    public async Task TheAsyncSnapshotStartsAQuoteAsAnotherEnds()
    {
        // Only the first quote to arrive is answered; the others are held unanswered. The eleventh quote can then only
        // have taken the slot the first one freed while the other nine were still in flight: a slot is reused as soon as
        // its quote ends, not once a whole batch of ten has ended. (TheAsyncSnapshotKeepsExactlyTenQuotesInFlight checks
        // the upper bound.)
        await using var broker = new QuoteServer { Chain = Chain(30) };
        broker.Hold = arrival => arrival != 1;
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task<OptionChainSnapshot> call = client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, 8, cancel.Token);
        await WaitUntil(() => broker.QuoteArrivals >= 11);
        await cancel.CancelAsync();
        Exception? error = await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        client.Dispose(); // before the server stops: its idle connections close
        await broker.Http.StopAsync();

        Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Equal(11, broker.QuoteArrivals); // ten held in flight: no twelfth
    }

    [Fact]
    public async Task TheAsyncSnapshotOfQuotesThatEachTakeAWhileHasEveryRow()
    {
        var pause = TimeSpan.FromMilliseconds(100);
        await using var broker = new QuoteServer(pause) { Chain = Chain(30) };
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionChainSnapshot snapshot = await client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, 8, Ct);

        Assert.Equal(30, snapshot.Rows.Count);
        Assert.Equal(30, broker.QuoteTokens().Count);
        // The upper bound only: a quote starts only once one of ten has ended. (Concurrency itself is pinned without the
        // clock by TheAsyncSnapshotKeepsExactlyTenQuotesInFlight.)
        int most = broker.MostQuotesWithin(pause * 0.9);
        Assert.True(most <= 10, most + " quotes started within one pause");
    }

    [Fact]
    public async Task TheBlockingSnapshotSendsOneQuoteAtATime()
    {
        var pause = TimeSpan.FromMilliseconds(150);
        await using var broker = new QuoteServer(pause) { Chain = Chain(4) };
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        OptionChainSnapshot snapshot = await Task.Run(() => client.OptionChainSnapshot(Exchange.NFO, "SYN26DEC1000CE", 1000, 1), Ct);

        Assert.Equal(4, snapshot.Rows.Count);
        Assert.Equal(1, broker.MostQuotesWithin(pause * 0.9));
    }

    [Fact]
    public async Task AFatalQuoteErrorCancelsTheRemainingAsyncQuotesFirst()
    {
        // The fifth quote to arrive fails for the session; every other quote is held unanswered. The call ends only if
        // the quotes in flight are cancelled, and none of the twenty waiting for a slot is ever sent.
        await using var broker = new QuoteServer { Chain = Chain(30) };
        broker.Hold = arrival => arrival != 5;
        broker.Failure = Http(401, "{}");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        Task<OptionChainSnapshot> call = client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, 8, Ct);
        Exception? error = await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        client.Dispose(); // before the server stops: its idle connections close
        await broker.Http.StopAsync();

        Assert.IsType<AuthenticationException>(error);
        Assert.InRange(broker.QuoteArrivals, 5, 10);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ACancellationMidSnapshotEndsWithOperationCanceledAndNoLaterRequest(Form form)
    {
        // Quotes are held from the fourth arrival on; the test cancels once the client has nothing more to send (blocking:
        // the fourth quote; async: three answered, then ten held in flight).
        await using var broker = new QuoteServer { Chain = Chain(30) };
        broker.Hold = arrival => arrival >= 4;
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task<OptionChainSnapshot> call = form == Form.Blocking
            ? Task.Run(() => client.OptionChainSnapshot(Exchange.NFO, "SYN26DEC1000CE", 1000, 8, cancel.Token), Ct)
            : client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, 8, cancel.Token);
        int target = form == Form.Blocking ? 4 : 13;
        await WaitUntil(() => broker.QuoteArrivals >= target);
        await cancel.CancelAsync();
        Exception? error = await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        await Task.Delay(200, Ct);
        client.Dispose(); // before the server stops: its idle connections close
        await broker.Http.StopAsync();

        OperationCanceledException canceled = Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Equal(cancel.Token, canceled.CancellationToken); // the caller's token, never an internal one
        Assert.Equal(target, broker.QuoteArrivals);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnAlreadyCancelledTokenSendsNothing(Form form)
    {
        await using var broker = new QuoteServer { Chain = Chain(2) };
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        Exception? snapshot = await Record.ExceptionAsync(() => form == Form.Blocking
            ? Task.Run(() => client.OptionChainSnapshot(Exchange.NFO, "SYN26DEC1000CE", 1000, 1, cancel.Token), Ct)
            : client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, 1, cancel.Token));
        Exception? buildup = await Record.ExceptionAsync(() => form == Form.Blocking
            ? Task.Run(() => client.Buildup(Exchange.NFO, "35001", cancel.Token), Ct)
            : client.BuildupAsync(Exchange.NFO, "35001", cancel.Token));
        Exception? greeks = await Record.ExceptionAsync(() => form == Form.Blocking
            ? Task.Run(() => client.OptionGreeks(Exchange.NFO, "NIFTY26DEC24000CE", null, cancel.Token), Ct)
            : client.OptionGreeksAsync(Exchange.NFO, "NIFTY26DEC24000CE", null, cancel.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(snapshot);
        Assert.IsAssignableFrom<OperationCanceledException>(buildup);
        Assert.IsAssignableFrom<OperationCanceledException>(greeks);
        Assert.Empty(broker.Http.Requests);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnUnknownExchangeOrABadCountIsRefusedWithNothingSent(Form form)
    {
        await using var broker = new QuoteServer { Chain = Chain(2) };
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        ArgumentException exchange = await Assert.ThrowsAsync<ArgumentException>(
            () => SnapshotOf(client, form, Exchange.Of("XYZ"), "SYN26DEC1000CE", 1000, 1));
        RequestValidationException count = await Assert.ThrowsAsync<RequestValidationException>(
            () => SnapshotOf(client, form, Exchange.NFO, "SYN26DEC1000CE", 1000, 51));

        Assert.Equal("exchange", exchange.ParamName);
        Assert.Equal("cnt", Assert.Single(count.Errors).Loc.Single());
        Assert.Empty(broker.Http.Requests);
    }

    [Fact]
    public async Task TheDefaultCountIsTwentyFive()
    {
        await using var broker = new QuoteServer { Chain = Chain(2) };
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        _ = client.OptionChainSnapshot(Exchange.NFO, "SYN26DEC1000CE", 1000, cancellationToken: Ct);
        _ = await client.OptionChainSnapshotAsync(Exchange.NFO, "SYN26DEC1000CE", 1000, cancellationToken: Ct);

        Assert.All(
            broker.Http.Requests.Where(r => r.Path.EndsWith("/GetOptionChain", StringComparison.Ordinal)),
            r => Assert.Contains("\"cnt\":\"25\"", r.Body, StringComparison.Ordinal));
    }

    // ================================================================================== Buildup

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task BuildupIsOneQuoteThenOneOneMinuteSeriesFromMidnightIstToNow(Form form)
    {
        await using var broker = new QuoteServer { Series = Fixtures.Text("tpseries_success.json") };
        broker.Reply("11536", Json(Fixtures.Text("get_quotes_success.json")));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        BuildupReading reading = await BuildupOf(client, form, "nse", "11536");

        Assert.Equal(["GetQuotes", "TPSeries"], broker.Endpoints());
        string series = broker.Http.Requests[1].Body!;
        long midnight = new DateTimeOffset(2026, 11, 30, 0, 0, 0, Ist).ToUnixTimeSeconds();
        Assert.Contains("\"exch\":\"NSE\"", series, StringComparison.Ordinal);
        Assert.Contains("\"token\":\"11536\"", series, StringComparison.Ordinal);
        Assert.Contains("\"st\":\"" + midnight.ToString(CultureInfo.InvariantCulture) + "\"", series, StringComparison.Ordinal);
        Assert.Contains("\"et\":\"" + Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + "\"", series, StringComparison.Ordinal);
        Assert.Contains("\"intrv\":\"1\"", series, StringComparison.Ordinal);
        Assert.Equal(new BuildupReading(Buildup.NEUTRAL, -26.00m, 0m, "since_open"), reading);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task BuildupSumsTheIntervalOpenInterest(Form form)
    {
        string series = Fixtures.Text("tpseries_success.json").Replace("\"intoi\": \"0\"", "\"intoi\": \"-12.5\"", StringComparison.Ordinal);
        await using var broker = new QuoteServer { Series = series };
        broker.Quote("2885", "101.25", close: "100.00");
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        BuildupReading reading = await BuildupOf(client, form, Exchange.NSE, "2885");

        Assert.Equal(new BuildupReading(Buildup.SHORT_COVERING, 1.25m, -62.5m, "since_open"), reading);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task BuildupWithNoSeriesOrNoCloseIsNeutralWithTheMissingChangeNull(Form form)
    {
        await using var broker = new QuoteServer { Series = NoData };
        broker.Reply("2885", Json("{\"stat\":\"Ok\",\"exch\":\"NSE\",\"token\":\"2885\",\"lp\":\"101.25\"}"));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        BuildupReading reading = await BuildupOf(client, form, Exchange.NSE, "2885");

        Assert.Equal(new BuildupReading(Buildup.NEUTRAL, null, null, "since_open"), reading);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ABuildupQuoteFailurePropagatesWithNoSeriesRequest(Form form)
    {
        await using var broker = new QuoteServer();
        broker.Reply("2885", Json(NotOk));
        using var harness = new ClientHarness();
        using TradeSmart client = broker.Client(harness);

        Exception? error = await Record.ExceptionAsync(() => BuildupOf(client, form, Exchange.NSE, "2885"));

        Assert.IsType<ApiException>(error);
        Assert.Equal(["GetQuotes"], broker.Endpoints());
    }

    // ================================================================================== helpers

    /// <summary>A chain whose contracts all have a token, a strike and CE/PE: strikes 1000, 1010, ... in pairs.</summary>
    private static string Chain(int contracts)
    {
        var values = new StringBuilder();
        for (int i = 0; i < contracts; i++)
        {
            string kind = i % 2 == 0 ? "CE" : "PE";
            string strike = (1000 + (i / 2 * 10)).ToString(CultureInfo.InvariantCulture);
            string token = (9000 + i).ToString(CultureInfo.InvariantCulture);
            values.Append(i == 0 ? "" : ",")
                .Append("{\"exch\":\"NFO\",\"token\":\"").Append(token).Append("\",\"tsym\":\"SYN26DEC").Append(strike).Append(kind)
                .Append("\",\"optt\":\"").Append(kind).Append("\",\"strprc\":\"").Append(strike).Append("\"}");
        }

        return "{\"stat\":\"Ok\",\"values\":[" + values + "]}";
    }

    /// <summary>The §11.4 cases: usable contracts, contract-specific quote failures and contracts that cannot be rows.</summary>
    private const string MixedChain =
        "{\"stat\":\"Ok\",\"values\":["
        + "{\"exch\":\"NFO\",\"token\":\"501\",\"tsym\":\"SYN26DEC100CE\",\"optt\":\"CE\",\"strprc\":\"100.00\"},"
        + "{\"exch\":\"NFO\",\"token\":\"502\",\"tsym\":\"SYN26DEC100PE\",\"optt\":\"PE\",\"strprc\":\"100.00\"},"
        + "{\"exch\":\"NFO\",\"token\":\"503\",\"tsym\":\"\",\"optt\":\"CE\",\"strprc\":\"110.00\"},"
        + "{\"exch\":\"NFO\",\"token\":\"504\",\"optt\":\"PE\",\"strprc\":\"110.00\"},"
        + "{\"exch\":\"NFO\",\"tsym\":\"SYN26DEC120CE\",\"optt\":\"CE\",\"strprc\":\"120.00\"},"
        + "{\"exch\":\"NFO\",\"optt\":\"PE\",\"strprc\":\"120.50\"},"
        + "{\"exch\":\"NFO\",\"token\":\"507\",\"optt\":\"CE\"},"
        + "{\"exch\":\"NFO\",\"optt\":\" xx \"},"
        + "{\"exch\":\"NFO\"},"
        + "{\"exch\":\"NFO\",\"token\":\"510\",\"tsym\":\"SYN26DEC90PE\",\"optt\":\" pe \",\"strprc\":\"90\"},"
        + "{\"exch\":\"NFO\",\"token\":\"511\",\"tsym\":\"SYN26DEC90CE\",\"optt\":\"CE\",\"strprc\":\"90.0\"}"
        + "]}";

    private static double Years(DateTimeOffset from, DateTimeOffset to) => (to - from).TotalSeconds / SecondsPerYear;

    private static OptionGreeks Expected(
        Greeks.Greeks g,
        string option,
        double? optionPrice,
        string? future,
        double? underlying,
        double? forward,
        bool? sameExpiry,
        string model,
        double rate,
        double dividendYield,
        DateTimeOffset expiry) =>
        new(
            g.Price, g.Iv, g.Delta, g.Gamma, g.Theta, g.Vega, g.Rho, g.Status, g.YearsToExpiry, option, optionPrice, future,
            underlying, forward, sameExpiry, model, rate, dividendYield, expiry, Now.ToOffset(Ist));

    private static ChainRow Row(
        decimal strike, string kind, string symbol, string token, decimal? last, decimal? oi, decimal? volume, decimal? close) =>
        new(strike, kind, symbol, token, last, oi, volume, close, null, null, null, null);

    private static Task<OptionGreeks> GreeksOf(
        TradeSmart client, Form form, string symbol, OptionGreeksParams? options, Exchange? exchange = null)
    {
        Exchange exch = exchange ?? Exchange.NFO;
        return form == Form.Blocking
            ? Task.Run(() => client.OptionGreeks(exch, symbol, options, Ct), Ct)
            : client.OptionGreeksAsync(exch, symbol, options, Ct);
    }

    private static Task<OptionChainSnapshot> SnapshotOf(
        TradeSmart client, Form form, Exchange exchange, string symbol, PriceInput strike, int count) =>
        form == Form.Blocking
            ? Task.Run(() => client.OptionChainSnapshot(exchange, symbol, strike, count, Ct), Ct)
            : client.OptionChainSnapshotAsync(exchange, symbol, strike, count, Ct);

    private static Task<BuildupReading> BuildupOf(TradeSmart client, Form form, Exchange exchange, string token) =>
        form == Form.Blocking
            ? Task.Run(() => client.Buildup(exchange, token, Ct), Ct)
            : client.BuildupAsync(exchange, token, Ct);

    private static async Task WaitUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "the condition never held");
            await Task.Delay(10, Ct);
        }
    }

    private static string Json(string body) => QuoteServer.Json(body);

    private static string Http(int status, string body) => QuoteServer.Answer(status, body);
}

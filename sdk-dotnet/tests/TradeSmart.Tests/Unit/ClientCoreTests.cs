using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The client core (contract §2.2, §2.5, §5.2, §5.6, §6.3): construction and token rules,
/// <c>Request</c>, <c>GenerateSession</c>, disposal, the error mapping of the one call path, and cancellation before
/// and after sending.
/// </summary>
public sealed class ClientCoreTests
{
    private const string Ack = "{\"stat\":\"Ok\",\"norenordno\":\"26111000000001\"}";
    private const string Session =
        "{\"stat\":\"Ok\",\"access_token\":\"synthetic-session-token\",\"susertoken\":\"synthetic-user-token\","
        + "\"refresh_token\":\"synthetic-refresh\",\"expires_in\":86400,\"uid\":\"SYNTH01\",\"actid\":\"SYNTH01\","
        + "\"uname\":\"Synthetic User\"}";

    private static readonly RequestParams Read = new() { StateChanging = false };
    private static readonly RequestParams Write = new() { StateChanging = true };
    private static readonly string[] Names = ["a", "b"];

    public static TheoryData<bool> BothForms() => [false, true];

    // ------------------------------------------------------------------ construction and tokens

    [Fact]
    public void AnEmptyClientIdIsRefused()
    {
        Assert.Throws<ConfigurationException>(() => new TradeSmart(""));
        Assert.Throws<ConfigurationException>(() => new TradeSmart(null!));
    }

    [Fact]
    public void BothTokenFormsAtOnceAreRefused()
    {
        var options = new TradeSmartOptions
        {
            AccessToken = "synthetic-token",
            Token = AccessToken.Of("synthetic-token", ClientHarness.Start),
        };

        Assert.Throws<ConfigurationException>(() => new TradeSmart("SYNTH01", options));
    }

    [Theory]
    [InlineData("bad token")]
    [InlineData("synthetic\ttoken")]
    [InlineData("synthétique")]
    public void AnUnsendableTokenIsRefusedWithoutShowingIt(string token)
    {
        var text = Assert.Throws<ConfigurationException>(
            () => new TradeSmart("SYNTH01", new TradeSmartOptions { AccessToken = token }));
        var typed = Assert.Throws<ConfigurationException>(
            () => new TradeSmart("SYNTH01", new TradeSmartOptions { Token = AccessToken.Of(token, ClientHarness.Start) }));

        Assert.DoesNotContain(token, text.Message, StringComparison.Ordinal);
        Assert.Contains("printable ASCII", typed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetAccessTokenRefusesABadTokenAndKeepsTheOldOne()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create();

        var error = Assert.Throws<ConfigurationException>(() => client.SetAccessToken("bad token"));
        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("bad token", error.Message, StringComparison.Ordinal);
        Assert.Equal("Bearer " + ClientHarness.Token, harness.Transport.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public void ATextTokenIsStrippedAndABlankOneIsNoToken()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create();

        client.SetAccessToken("  synthetic-other\r\n");
        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);
        client.SetAccessToken("   ");

        Assert.Equal("Bearer synthetic-other", harness.Transport.Requests[0].Headers["Authorization"]);
        Assert.Null(client.AccessToken);
        Assert.Throws<AuthenticationException>(() => client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken));
        Assert.Equal(1, harness.Transport.Count);
    }

    [Fact]
    public void SetAccessTokenWithAnAccessTokenExposesIt()
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create();
        var token = AccessToken.Of("synthetic-typed", ClientHarness.Start);

        client.SetAccessToken(token);

        Assert.Same(token, client.AccessToken);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnExpiredAccessTokenFailsAReadWithNothingSent(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create(
            new TradeSmartOptions { Token = AccessToken.Of(ClientHarness.Token, ClientHarness.Start.AddDays(-3)) });

        var error = await Assert.ThrowsAsync<AuthenticationException>(() => Call(client, "Limits", Empty(), Read, useAsync, TestContext.Current.CancellationToken));

        Assert.Contains("expired", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ClientHarness.Token, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Transport.Count);
    }

    [Fact]
    public void WithoutTheExpiryCheckAnExpiredAccessTokenIsSent()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create(new TradeSmartOptions
        {
            Token = AccessToken.Of(ClientHarness.Token, ClientHarness.Start.AddDays(-3)),
            Config = ClientConfig.Default with { CheckTokenExpiry = false },
        });

        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);

        Assert.Equal(1, harness.Transport.Count);
    }

    [Fact]
    public void WithoutATokenAReadIsAnAuthenticationErrorWithNothingSent()
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create(new TradeSmartOptions());

        var error = Assert.Throws<AuthenticationException>(() => client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken));

        Assert.Contains("GenerateSession", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Transport.Count);
    }

    [Fact]
    public void ToStringShowsTheClientIdAndNeverATokenOrKey()
    {
        var options = new TradeSmartOptions
        {
            AccessToken = "synthetic-token-1234",
            AppKey = "synthetic-app-key",
            SecretKey = "synthetic-secret-key",
        };
        using var client = new TradeSmart("SYNTH01", options);

        Assert.Equal("TradeSmart(client_id=SYNTH01, environment=production)", client.ToString());
        foreach (string text in (string[])[client.ToString(), options.ToString()])
        {
            Assert.DoesNotContain("synthetic-token-1234", text, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-app-key", text, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-secret-key", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheConfigurationIsValidatedWhenTheClientIsBuilt()
    {
        var bad = ClientConfig.Default with { MaxRetries = -1 };

        Assert.Throws<ConfigurationException>(() => new TradeSmart("SYNTH01", new TradeSmartOptions { Config = bad }));
    }

    [Fact]
    public void ClientIdAndConfigAreExposed()
    {
        var config = ClientConfig.Default with { ReadTimeout = 7 };
        using var client = new TradeSmart("SYNTH01", new TradeSmartOptions { Config = config });

        Assert.Equal("SYNTH01", client.ClientId);
        Assert.Equal(config with { Environment = TradeSmartEnvironment.Production }, client.Config);
    }

    // ------------------------------------------------------------------ FromEnv

    [Fact]
    public void FromEnvTakesTheClientIdAndTokenFromTheEnvironment()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using var env = TestEnvironment.Create(new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = "SYNTH02",
            ["TRADESMART_ACCESS_TOKEN"] = " synthetic-env-token \n",
        });

        using var client = TradeSmart.FromEnv(null, harness.Transport, env, harness.Clock, harness.Sleeper);
        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);

        Assert.Equal("SYNTH02", client.ClientId);
        Assert.Equal("Bearer synthetic-env-token", harness.Transport.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public void FromEnvRefusesAnUnsendableEnvironmentToken()
    {
        using var harness = new ClientHarness();
        using var env = TestEnvironment.Create(new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = "SYNTH02",
            ["TRADESMART_ACCESS_TOKEN"] = "synthetic env token",
        });

        Assert.Throws<ConfigurationException>(
            () => TradeSmart.FromEnv(null, harness.Transport, env, harness.Clock, harness.Sleeper));
    }

    [Fact]
    public void FromEnvWithAnAppKeyAndNoTokenFailsTheFirstCallWithTheReason()
    {
        using var harness = new ClientHarness();
        using var env = TestEnvironment.Create(new Dictionary<string, string?>
        {
            ["TRADESMART_CLIENT_ID"] = "SYNTH02",
            ["TRADESMART_APP_KEY"] = "synthetic-app-key",
        });

        using var client = TradeSmart.FromEnv(null, harness.Transport, env, harness.Clock, harness.Sleeper);
        var error = Assert.Throws<AuthenticationException>(() => client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken));

        Assert.Contains("no saved login", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Transport.Count);
    }

    // ------------------------------------------------------------------ disposal

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AfterDisposeEveryCallIsRefusedAndAnOrderLogsNotSent(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack), 2);
        TradeSmart client = harness.Create();
        client.Dispose();
        client.Dispose();
        await client.DisposeAsync();

        var read = await Assert.ThrowsAsync<ConfigurationException>(() => Call(client, "Limits", Empty(), Read, useAsync, TestContext.Current.CancellationToken));
        var order = await Assert.ThrowsAsync<ConfigurationException>(
            () => Call(client, "PlaceOrder", Empty(), Write, useAsync, TestContext.Current.CancellationToken));

        Assert.Equal("client is closed; create a new client", read.Message);
        Assert.Equal("client is closed; create a new client", order.Message);
        Assert.Equal(0, harness.Transport.Count);
        Assert.True(harness.Transport.IsDisposed);
        Assert.Equal(["PlaceOrder not_sent order_id=-"], harness.OutcomeLines);
        Assert.Empty(harness.OutcomeWarnings);
    }

    // ------------------------------------------------------------------ Request

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task RequestPlaceOrderGoesToPlaceOrderAndIsNotRetriedOn503(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Of(503, "<html>Service Unavailable</html>"), 3);
        using TradeSmart client = harness.Create();

        await Assert.ThrowsAsync<OrderStatusUnknownException>(
            () => Call(client, " /placeorder/ ", Payload(("exch", "NSE")), Read, useAsync, TestContext.Current.CancellationToken));

        Assert.Equal(1, harness.Transport.Count);
        Assert.Equal("https://v2api.tradesmartonline.in/NorenWClientAPIv2/PlaceOrder", harness.Transport.Requests[0].Uri.AbsoluteUri);
        Assert.Equal(["PlaceOrder unknown order_id=-"], harness.OutcomeLines);
    }

    [Theory]
    [InlineData("26111000000001\r\nPlaceOrder accepted order_id=9", "-")]
    [InlineData("2611\n1000", "-")]
    [InlineData("26111 000", "-")]
    [InlineData("2611é", "-")]
    [InlineData("26111000000001", "26111000000001")]
    public void ARequestWritesPayloadIdIsLoggedOnlyWhenItIsVisibleAscii(string orderNumber, string logged)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Not_Ok\",\"emsg\":\"Rejected\"}"));
        using TradeSmart client = harness.Create();

        Assert.ThrowsAny<TradeSmartException>(
            () => client.Request("CancelOrder", Payload(("norenordno", orderNumber)), Write, TestContext.Current.CancellationToken));

        Assert.Equal(["CancelOrder rejected order_id=" + logged], harness.OutcomeLines);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AReadAnswered503IsRetriedTwice(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Of(503, "<html>Service Unavailable</html>"), 3);
        using TradeSmart client = harness.Create();

        await Assert.ThrowsAsync<ServerException>(() => Call(client, "Limits", Empty(), Read, useAsync, TestContext.Current.CancellationToken));

        Assert.Equal(3, harness.Transport.Count);
        Assert.Equal(2, harness.Sleeper!.Waits.Count);
    }

    [Fact]
    public void TheRateLimiterIsAcquiredBeforeEveryAttemptOfARetriedRead()
    {
        using var harness = new ClientHarness();
        harness.Transport
            .Reply(ScriptedReply.Ok("[]"), 4)
            .Reply(ScriptedReply.Of(503, "busy"), 2)
            .Reply(ScriptedReply.Ok("[]"));
        using TradeSmart client = harness.Create();
        var list = new RequestParams { StateChanging = false, Expect = Expect.List };
        for (int i = 0; i < 4; i++)
        {
            client.Request("GetOptionChain", Empty(), list, TestContext.Current.CancellationToken);
        }

        // The fifth request fills the 5-per-second window at t = 0; its retry after the back-off must wait for that
        // window to free a slot at t = 1 s.
        client.Request("GetOptionChain", Empty(), list, TestContext.Current.CancellationToken);

        IReadOnlyList<TimeSpan> waits = harness.Sleeper!.Waits;
        Assert.Equal(3, waits.Count);
        Assert.Equal(TimeSpan.FromSeconds(1) - waits[0], waits[1]);
        Assert.Equal(7, harness.Transport.Count);
    }

    [Fact]
    public void AServer429RetryAfterSetsTheBackOff()
    {
        using var harness = new ClientHarness();
        var limited = new ScriptedReply(
            429, "{\"stat\":\"Not_Ok\",\"emsg\":\"Too many\"}", null, new Dictionary<string, string> { ["Retry-After"] = "2" });
        harness.Transport.Reply(limited).Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create();

        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);

        Assert.Equal([TimeSpan.FromSeconds(2)], harness.Sleeper!.Waits);
    }

    [Fact]
    public void RequestSendsTheWireBodyWithUidAndAuthorization()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"), 2);
        using TradeSmart client = harness.Create();

        client.Request(
            "Limits",
            Payload(
                ("prc", 101.10m),
                ("qty", 65L),
                ("n", 3),
                ("amo", true),
                ("ret", false),
                ("tsym", "M&M-EQ"),
                ("legs", new object?[] { Payload(("d", 1.5m)) }),
                ("names", Names)),
            Read,
            TestContext.Current.CancellationToken);
        client.Request("Limits", Payload(("uid", "OTHER"), ("x", "1")), Read, TestContext.Current.CancellationToken);

        Assert.Equal(
            "jData={\"prc\":\"101.10\",\"qty\":\"65\",\"n\":\"3\",\"amo\":\"Yes\",\"ret\":\"No\",\"tsym\":\"M%26M-EQ\","
                + "\"legs\":[{\"d\":\"1.5\"}],\"names\":[\"a\",\"b\"],\"uid\":\"SYNTH01\"}",
            Body(harness.Transport.Requests[0]));
        Assert.Equal("jData={\"uid\":\"OTHER\",\"x\":\"1\"}", Body(harness.Transport.Requests[1]));
        Assert.Equal("Bearer " + ClientHarness.Token, harness.Transport.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public void RequestSendsDecimalsInvariantUnderAnyCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            using var harness = new ClientHarness();
            harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
            using TradeSmart client = harness.Create();

            client.Request("Limits", Payload(("prc", 101.10m)), Read, TestContext.Current.CancellationToken);

            Assert.Equal("jData={\"prc\":\"101.10\",\"uid\":\"SYNTH01\"}", Body(harness.Transport.Requests[0]));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    public static TheoryData<string, bool> RefusedValues() => new()
    {
        { "double", false }, { "double", true }, { "float", false }, { "null", false }, { "null", true },
        { "nested-null", false }, { "nested-double", true }, { "object", false },
    };

    [Theory]
    [MemberData(nameof(RefusedValues))]
    public async Task ARefusedPayloadValueIsAnArgumentErrorBeforeSending(string kind, bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack));
        using TradeSmart client = harness.Create();
        object? value = kind switch
        {
            "double" => 1.5,
            "float" => 1.5f,
            "null" => null,
            "nested-null" => Payload(("d", null)),
            "nested-double" => new object?[] { 2.5 },
            _ => new object(),
        };

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => Call(client, "PlaceOrder", Payload(("prc", value)), Write, useAsync, TestContext.Current.CancellationToken));

        Assert.Contains("prc", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Transport.Count);
        Assert.Empty(harness.OutcomeLines);
    }

    [Fact]
    public void StateChangingMustBeSet()
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create();

        Assert.Throws<ArgumentException>(() => client.Request("Limits", Empty(), new RequestParams(), TestContext.Current.CancellationToken));
        Assert.Equal(0, harness.Transport.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Limits.json")]
    [InlineData("Order Book")]
    [InlineData("../Limits")]
    public void AnEndpointThatIsNotLettersIsAConfigurationError(string endpoint)
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create();

        Assert.Throws<ConfigurationException>(() => client.Request(endpoint, Empty(), Read, TestContext.Current.CancellationToken));
        Assert.Equal(0, harness.Transport.Count);
    }

    [Fact]
    public void RequestReturnsTheParsedBodyWithNumbersAsTheirText()
    {
        using var harness = new ClientHarness();
        harness.Transport
            .Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"cash\":1234.50,\"ok\":true,\"x\":null,\"l\":[1,{\"a\":\"b\"}]}"))
            .Reply(ScriptedReply.Ok("[{\"norenordno\":26111000000001234}]"));
        using TradeSmart client = harness.Create();

        var map = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken));
        var list = Assert.IsAssignableFrom<IReadOnlyList<object?>>(client.Request(
            "OrderBook", Empty(), new RequestParams { StateChanging = false, Expect = Expect.List },
            TestContext.Current.CancellationToken));

        Assert.Equal(["stat", "cash", "ok", "x", "l"], map.Keys);
        Assert.Equal("1234.50", map["cash"]);
        Assert.Equal(true, map["ok"]);
        Assert.Null(map["x"]);
        var nested = Assert.IsAssignableFrom<IReadOnlyList<object?>>(map["l"]);
        Assert.Equal("1", nested[0]);
        Assert.Equal("26111000000001234", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(list[0])["norenordno"]);
    }

    [Fact]
    public void ANoDataReplyToRequestIsAnApiErrorNotAnEmptyList()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Not_Ok\",\"emsg\":\"no data\"}"));
        using TradeSmart client = harness.Create();

        Assert.Throws<ApiException>(() => client.Request("OrderBook", Empty(), new RequestParams { StateChanging = false, Expect = Expect.List }, TestContext.Current.CancellationToken));
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnAsyncValidationErrorSurfacesOnAwaitNotFromTheCall(bool stateChangingUnset)
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create();
        RequestParams parameters = stateChangingUnset ? new RequestParams() : Read;
        IReadOnlyDictionary<string, object?> payload = stateChangingUnset ? Empty() : Payload(("prc", 1.5));

        Task<object?> pending = client.RequestAsync("Limits", payload, parameters, TestContext.Current.CancellationToken);
        Task<object?> badName = client.RequestAsync("Lim its", Empty(), Read, TestContext.Current.CancellationToken);
        Task<AccessToken> noKeys = client.GenerateSessionAsync("code", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentException>(() => pending);
        await Assert.ThrowsAsync<ConfigurationException>(() => badName);
        await Assert.ThrowsAsync<ConfigurationException>(() => noKeys);
        Assert.Equal(0, harness.Transport.Count);
    }

    [Fact]
    public void ALoneSurrogateIsAValidationErrorAndAnOrderLogsNotSent()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack));
        using TradeSmart client = harness.Create();

        var error = Assert.Throws<RequestValidationException>(
            () => client.Request("PlaceOrder", Payload(("tsym", "A\uD800")), Write, TestContext.Current.CancellationToken));

        Assert.Equal("tsym", error.Errors[0].Name);
        Assert.Equal(0, harness.Transport.Count);
        Assert.Equal(["PlaceOrder not_sent order_id=-"], harness.OutcomeLines);
    }

    // ------------------------------------------------------------------ the call path

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AModelParseFailureIsAParseErrorOnAReadAndUnknownOnAWrite(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"uid\":[]}"), 2);
        using TradeSmart client = harness.Create();
        CallSpec<string> Spec(string endpoint, bool stateChanging) => new(
            endpoint,
            Payload(("uid", "SYNTH01")),
            (_, _) => throw new ModelParseException("UserDetails", endpoint, ["uid"], protectedKey: false),
            stateChanging: stateChanging);

        Exception read = (await Record.ExceptionAsync(() => Engine(client, Spec("UserDetails", false), useAsync)))!;
        Exception write = (await Record.ExceptionAsync(() => Engine(client, Spec("CancelOrder", true), useAsync)))!;

        var parse = Assert.IsType<ResponseParseException>(read);
        var unknown = Assert.IsType<OrderStatusUnknownException>(write);
        Assert.Null(parse.InnerException);
        Assert.Null(unknown.InnerException);
        Assert.Contains("uid", parse.Message, StringComparison.Ordinal);
        Assert.Contains("check orders()", unknown.Message, StringComparison.Ordinal);
        Assert.Equal(["CancelOrder unknown order_id=-"], harness.OutcomeLines);
        Assert.Equal(2, harness.Transport.Count);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnyOtherDecoderFailureIsAParseErrorOnAReadAndUnknownOnAWrite(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"norenordno\":\"synthetic-body-text\"}"), 2);
        using TradeSmart client = harness.Create();
        CallSpec<string> Spec(string endpoint, bool stateChanging) => new(
            endpoint,
            Payload(("uid", "SYNTH01")),
            (_, _) => throw new InvalidOperationException("decoder detail synthetic-body-text"),
            stateChanging: stateChanging);

        Exception read = (await Record.ExceptionAsync(() => Engine(client, Spec("UserDetails", false), useAsync)))!;
        Exception write = (await Record.ExceptionAsync(() => Engine(client, Spec("PlaceOrder", true), useAsync)))!;

        var parse = Assert.IsType<ResponseParseException>(read);
        var unknown = Assert.IsType<OrderStatusUnknownException>(write);
        Assert.Null(parse.InnerException);
        Assert.Null(unknown.InnerException);
        Assert.Contains("InvalidOperationException", parse.Message, StringComparison.Ordinal);
        Assert.Contains("the acknowledgement could not be read (InvalidOperationException)", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("check orders()", unknown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-body-text", parse.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-body-text", unknown.Message, StringComparison.Ordinal);
        Assert.Equal(["PlaceOrder unknown order_id=-"], harness.OutcomeLines);
        Assert.Equal(2, harness.Transport.Count);
    }

    [Fact]
    public void AGttWriteMarkedReadByItsSpecIsStillStateChanging()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"al_id\":\"1\"}"), 3);
        using TradeSmart client = harness.Create();
        var spec = new CallSpec<object?>("placegttorder", Empty(), (result, _) => result, stateChanging: false);

        Assert.Equal("PlaceGTTOrder", spec.Endpoint);
        Assert.True(spec.StateChanging);
        Assert.Throws<OrderStatusUnknownException>(() => client.Engine.Call(spec, TestContext.Current.CancellationToken));
        Assert.Equal(1, harness.Transport.Count);
    }

    [Fact]
    public void TheTransportLogsOneDebugLinePerResponseWithoutTheBody()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"secret_value\":\"synthetic-body\"}"));
        using TradeSmart client = harness.Create();

        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);

        LogLine line = Assert.Single(harness.AllLines, line => line.Category == SdkLog.TransportName);
        Assert.Equal(LogLevel.Debug, line.Level);
        Assert.StartsWith("POST /Limits -> HTTP 200 stat=Ok in ", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-body", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PayloadLoggingIsOffByDefaultAndRedactedWhenOn()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"), 2);
        using TradeSmart quiet = harness.Create();
        using TradeSmart loud = harness.Create(new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = ClientConfig.Default with { LogPayloads = true },
        });

        quiet.Request("Limits", Payload(("code", "synthetic-code")), Read, TestContext.Current.CancellationToken);
        int before = harness.AllLines.Count(line => line.Message.Contains("payload", StringComparison.Ordinal));
        loud.Request("Limits", Payload(("code", "synthetic-code")), Read, TestContext.Current.CancellationToken);
        LogLine[] payloadLines = [.. harness.AllLines.Where(line => line.Message.Contains("payload", StringComparison.Ordinal))];

        Assert.Equal(0, before);
        LogLine logged = Assert.Single(payloadLines);
        Assert.Equal(LogLevel.Debug, logged.Level);
        Assert.DoesNotContain("synthetic-code", logged.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ClientHarness.Token, string.Join("\n", harness.AllLines.Select(l => l.Message)), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ cancellation

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task CancelledDuringTheRateLimitWaitAnOrderSendsNothingAndLogsNothing(bool useAsync)
    {
        using var harness = new ClientHarness(ClientHarness.WaitMode.FakeTimers);
        harness.Transport.Reply(ScriptedReply.Ok(Ack), 11);
        using TradeSmart client = harness.Create();
        for (int i = 0; i < 10; i++)
        {
            client.Request("PlaceOrder", Payload(("exch", "NSE")), Write, TestContext.Current.CancellationToken);
        }

        harness.Transport.ClearRequests();
        harness.ClearLogs();
        using var cancel = new CancellationTokenSource();
        Task<object?> pending = useAsync
            ? client.RequestAsync("PlaceOrder", Payload(("exch", "NSE")), Write, cancel.Token)
            : Task.Run(() => client.Request("PlaceOrder", Payload(("exch", "NSE")), Write, cancel.Token), TestContext.Current.CancellationToken);
        harness.Clock.WaitForTimers(1);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(0, harness.Transport.Count);
        Assert.Empty(harness.OutcomeLines);
        Assert.Empty(harness.OutcomeWarnings);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task CancelledDuringThePermitWaitAnOrderSendsNothingAndLogsNothing(bool useAsync)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        var logs = new InMemoryLoggerProvider();
        using ILoggerFactory factory = logs.CreateFactory();
        var config = new ClientConfig
        {
            BaseUrl = server.BaseUri.AbsoluteUri,
            MaxConnections = 1,
            MaxKeepaliveConnections = 1,
            ConnectTimeout = 60, // the pool wait of an order, and the held read below: far beyond the test's steps
            ReadTimeout = 60,
            LoggerFactory = factory,
        };
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int waits = 0;
        var transport = new Core.Transport.HandlerTransport(config)
        {
            PermitWaitStarting = () =>
            {
                if (Interlocked.Increment(ref waits) == 2)
                {
                    waiting.TrySetResult(); // the order waits for the permit the held read has
                }
            },
        };
        var client = new TradeSmart(
            "SYNTH01",
            new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = config },
            transport,
            new Core.Auth.ProcessEnvironment(),
            TimeProvider.System,
            null);
        using var holder = new CancellationTokenSource();
        Task<object?> held = client.RequestAsync("Limits", Empty(), Read, holder.Token);
        await WaitUntilAsync(() => server.Requests.Count == 1);

        using var cancel = new CancellationTokenSource();
        Task<object?> order = useAsync
            ? client.RequestAsync("PlaceOrder", Payload(("exch", "NSE")), Write, cancel.Token)
            : Task.Run(() => client.Request("PlaceOrder", Payload(("exch", "NSE")), Write, cancel.Token), TestContext.Current.CancellationToken);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => order);

        await holder.CancelAsync();
        await Record.ExceptionAsync(() => held);
        client.Dispose();
        await server.StopAsync();
        Assert.Single(server.Requests);
        Assert.DoesNotContain(logs.Lines, line => line.Category == SdkLog.OrdersName);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task DisposedDuringThePermitWaitAnOrderIsRefusedAsClosedAndLogsNotSent(bool useAsync)
    {
        await using var server = new LoopbackHttpServer(_ => ServerAction.Hold);
        var logs = new InMemoryLoggerProvider();
        using ILoggerFactory factory = logs.CreateFactory();
        var config = new ClientConfig
        {
            BaseUrl = server.BaseUri.AbsoluteUri,
            MaxConnections = 1,
            MaxKeepaliveConnections = 1,
            ConnectTimeout = 60, // the pool wait of an order, and the held read below: far beyond the test's steps
            ReadTimeout = 60,
            LoggerFactory = factory,
        };
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int waits = 0;
        var transport = new Core.Transport.HandlerTransport(config)
        {
            PermitWaitStarting = () =>
            {
                if (Interlocked.Increment(ref waits) == 2)
                {
                    waiting.TrySetResult(); // the order passed the first closed check and waits for the permit
                }
            },
        };
        var client = new TradeSmart(
            "SYNTH01",
            new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = config },
            transport,
            new Core.Auth.ProcessEnvironment(),
            TimeProvider.System,
            null);
        Task<object?> held = client.RequestAsync("Limits", Empty(), Read, TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => server.Requests.Count == 1);
        Task<object?> order = useAsync
            ? client.RequestAsync("PlaceOrder", Payload(("exch", "NSE")), Write, TestContext.Current.CancellationToken)
            : Task.Run(() => client.Request("PlaceOrder", Payload(("exch", "NSE")), Write, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        client.Dispose();

        var error = await Assert.ThrowsAsync<ConfigurationException>(() => order);
        await Record.ExceptionAsync(() => held);
        await server.StopAsync();
        Assert.Contains("client is closed", error.Message, StringComparison.Ordinal);
        Assert.Single(server.Requests);
        LogLine outcome = Assert.Single(logs.Lines, line => line.Category == SdkLog.OrdersName);
        Assert.StartsWith("PlaceOrder not_sent order_id=-", outcome.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task ACallCancelledBeforeItStartsSendsNothing(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Ack));
        using TradeSmart client = harness.Create();
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Call(client, "PlaceOrder", Payload(("exch", "NSE")), Write, useAsync, cancel.Token));

        Assert.Equal(0, harness.Transport.Count);
        Assert.Empty(harness.OutcomeLines);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AReadCancelledAfterSendingIsNotRetried(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Failing("keyboard_interrupt"), 3);
        using TradeSmart client = harness.Create();
        using var cancel = new CancellationTokenSource();
        harness.Transport.AfterSent = cancel.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Call(client, "Limits", Empty(), Read, useAsync, cancel.Token));

        Assert.Equal(1, harness.Transport.Count);
        Assert.Empty(harness.OutcomeLines);
    }

    // ------------------------------------------------------------------ login

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task GenerateSessionSendsNoAuthorizationHeaderAndStoresTheToken(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Session)).Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create(Keys());

        AccessToken token = useAsync
            ? await client.GenerateSessionAsync("synthetic-code", TestContext.Current.CancellationToken)
            : client.GenerateSession("synthetic-code", TestContext.Current.CancellationToken);
        client.Request("Limits", Empty(), Read, TestContext.Current.CancellationToken);

        PreparedRequestView first = new(harness.Transport.Requests[0]);
        Assert.Equal("/NorenWClientAPIv2/GenAcsTok", first.Path);
        Assert.False(first.Headers.ContainsKey("Authorization"));
        Assert.StartsWith("jData={\"code\":\"synthetic-code\",\"checksum\":\"", first.Body, StringComparison.Ordinal);
        Assert.Equal("synthetic-session-token", token.Value.Reveal());
        Assert.Equal("synthetic-user-token", token.SuserToken!.Reveal());
        Assert.Equal("synthetic-refresh", token.RefreshToken!.Reveal());
        Assert.Equal("86400", token.ExpiresIn);
        Assert.Equal("SYNTH01", token.UserId);
        Assert.Equal("SYNTH01", token.AccountId);
        Assert.Equal("Synthetic User", token.Uname);
        Assert.Equal("***", token.Raw["access_token"]);
        Assert.Equal(ClientHarness.Start, token.IssuedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.FromHours(5.5)), token.ExpiresAt);
        Assert.Same(token, client.AccessToken);
        Assert.Equal("Bearer synthetic-session-token", harness.Transport.Requests[1].Headers["Authorization"]);
        Assert.Empty(harness.OutcomeLines);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task GenerateSessionReadsTheSharedGenAcsTokFixtureAndSendsItsToken(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text("gen_acs_tok_success.json")))
            .Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create(Keys());

        AccessToken token = useAsync
            ? await client.GenerateSessionAsync("x1y2z3", TestContext.Current.CancellationToken)
            : client.GenerateSession("x1y2z3", TestContext.Current.CancellationToken);
        client.Request("UserDetails", Empty(), Read, TestContext.Current.CancellationToken);

        Assert.Equal("TEST123", token.UserId);
        Assert.Equal("TEST123", token.AccountId);
        Assert.Equal("test-access-token", token.Value.Reveal());
        Assert.Equal("test-access-token", token.SuserToken!.Reveal());
        Assert.Equal("test-refresh-token", token.RefreshToken!.Reveal());
        Assert.Equal("Bearer test-access-token", harness.Transport.Requests[1].Headers["Authorization"]);
    }

    [Fact]
    public void GenerateSessionAnsweredTheSharedNoDataErrorIsAnAuthenticationError()
    {
        using var errors = System.Text.Json.JsonDocument.Parse(Fixtures.Text("errors.json"));
        System.Text.Json.JsonElement noData = errors.RootElement.GetProperty("no_data");
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(noData.GetRawText()));
        using TradeSmart client = harness.Create(Keys());

        var error = Assert.Throws<AuthenticationException>(
            () => client.GenerateSession("used-code", TestContext.Current.CancellationToken));

        Assert.Equal(noData.GetProperty("emsg").GetString(), error.Emsg);
        Assert.Equal(200, error.HttpStatus);
        Assert.DoesNotContain("used-code", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, harness.Transport.Count);
    }

    [Fact]
    public void GenerateSessionNeedsBothKeysAndACode()
    {
        using var harness = new ClientHarness();
        using TradeSmart noKeys = harness.Create(new TradeSmartOptions { AppKey = "synthetic-app-key" });
        using TradeSmart keys = harness.Create(Keys());

        Assert.Throws<ConfigurationException>(() => noKeys.GenerateSession("synthetic-code", TestContext.Current.CancellationToken));
        Assert.Throws<ConfigurationException>(() => keys.GenerateSession("", TestContext.Current.CancellationToken));
        Assert.Equal(0, harness.Transport.Count);
    }

    public static TheoryData<string, string> SessionFailures() => new()
    {
        { "not_ok", "GenAcsTok failed: Invalid code" },
        { "not_ok_blank", "GenAcsTok failed (no error message from the server)" },
        { "unknown", "single-use; restart the login" },
        { "unparseable", "could not be parsed; the authorisation code is single-use; restart the login" },
        { "blank_token", "could not be parsed; the authorisation code is single-use; restart the login" },
        { "empty_token", "could not be parsed; the authorisation code is single-use; restart the login" },
        { "non_ascii_token", "could not be parsed; the authorisation code is single-use; restart the login" },
        { "session_expired", "GenAcsTok failed: Session Expired" },
        { "connect_error", "could not connect" },
    };

    [Theory]
    [MemberData(nameof(SessionFailures))]
    public void GenerateSessionErrorsAreAuthenticationErrorsUnlessNothingWasSent(string kind, string message)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(kind switch
        {
            "not_ok" => ScriptedReply.Ok("{\"stat\":\"Not_Ok\",\"emsg\":\"Invalid code\"}"),
            "not_ok_blank" => ScriptedReply.Of(400, "{\"stat\":\"Not_Ok\",\"emsg\":\"  \"}"),
            "unknown" => ScriptedReply.Failing("read_timeout"),
            "unparseable" => ScriptedReply.Ok("{\"stat\":\"Ok\",\"access_token\":7}"),
            "blank_token" => ScriptedReply.Ok("{\"stat\":\"Ok\",\"access_token\":\"   \"}"),
            "empty_token" => ScriptedReply.Ok("{\"stat\":\"Ok\",\"access_token\":\"\"}"),
            "non_ascii_token" => ScriptedReply.Ok("{\"stat\":\"Ok\",\"access_token\":\"synthétique\"}"),
            "session_expired" => ScriptedReply.Of(401, "{\"stat\":\"Not_Ok\",\"emsg\":\"Session Expired\"}"),
            _ => ScriptedReply.Failing("connect_error"),
        });
        using TradeSmart client = harness.Create(Keys());

        var error = Assert.ThrowsAny<TradeSmartException>(() => client.GenerateSession("synthetic-code", TestContext.Current.CancellationToken));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.IsType(kind == "connect_error" ? typeof(NetworkException) : typeof(AuthenticationException), error);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("synthetic-code", error.Message, StringComparison.Ordinal);
        Assert.Null(client.AccessToken);
        Assert.Equal(1, harness.Transport.Count);
    }

    [Fact]
    public void LoginUrlNeedsTheAppKey()
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create(Keys());
        using TradeSmart none = harness.Create(new TradeSmartOptions());

        Assert.Equal(
            "https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth?client_id=synthetic-app-key",
            client.LoginUrl());
        Assert.Throws<ConfigurationException>(() => none.LoginUrl());
    }

    // ------------------------------------------------------------------ helpers

    private static TradeSmartOptions Keys() => new() { AppKey = "synthetic-app-key", SecretKey = "synthetic-secret-key" };

    private static Dictionary<string, object?> Empty() => new(StringComparer.Ordinal);

    private static Dictionary<string, object?> Payload(params (string Key, object? Value)[] entries)
    {
        Dictionary<string, object?> payload = Empty();
        foreach ((string key, object? value) in entries)
        {
            payload[key] = value;
        }

        return payload;
    }

    private static string Body(Core.Transport.PreparedRequest request) => Encoding.UTF8.GetString(request.Body!);

    private static Task<object?> Call(
        TradeSmart client,
        string endpoint,
        IReadOnlyDictionary<string, object?> payload,
        RequestParams parameters,
        bool useAsync,
        CancellationToken cancellationToken = default)
    {
        if (useAsync)
        {
            return client.RequestAsync(endpoint, payload, parameters, cancellationToken);
        }

        try
        {
            return Task.FromResult(client.Request(endpoint, payload, parameters, cancellationToken));
        }
        catch (Exception e)
        {
            return Task.FromException<object?>(e);
        }
    }

    private static Task<T> Engine<T>(TradeSmart client, CallSpec<T> spec, bool useAsync)
    {
        if (useAsync)
        {
            return client.Engine.CallAsync(spec, TestContext.Current.CancellationToken);
        }

        try
        {
            return Task.FromResult(client.Engine.Call(spec, TestContext.Current.CancellationToken));
        }
        catch (Exception e)
        {
            return Task.FromException<T>(e);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the condition never held");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed record PreparedRequestView(Core.Transport.PreparedRequest Request)
    {
        public string Path => Request.Uri.AbsolutePath;

        public IReadOnlyDictionary<string, string> Headers => Request.Headers;

        public string Body => Encoding.UTF8.GetString(Request.Body!);
    }
}

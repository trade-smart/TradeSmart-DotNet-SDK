using System.Globalization;
using System.Text;
using System.Text.Json;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The shared <c>specifications/test-fixtures/errors.json</c> bodies, each mapped to its exception class (contract
/// §4.2, §4.3): by the response classifier, and end to end on the blocking and the async form against the loopback
/// HTTP server (an invalid token and an expired session on a read, a rejected cancel, "no data" on a list read and a
/// search with no match). A later edit of the shared fixture is seen here.
/// </summary>
public sealed class NotOkMappingFixtureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, int, bool, Type> Classified() => new()
    {
        { "invalid_token", 200, false, typeof(AuthenticationException) },
        { "session_expired", 401, false, typeof(AuthenticationException) },
        { "order_reject", 200, true, typeof(OrderRejectedException) },
        { "order_reject", 200, false, typeof(ApiException) },
        { "search_no_data", 404, false, typeof(NotFoundException) },
    };

    [Theory]
    [MemberData(nameof(Classified))]
    public void EachErrorBodyMapsToItsExceptionClass(string name, int status, bool stateChanging, Type type)
    {
        Classified result = Classifier.Classify("X", status, Body(name), stateChanging, Expect.Object);

        var error = Assert.IsType<ApiException>(Assert.IsType<Classified.Failed>(result).Error, exactMatch: false);
        Assert.IsType(type, error);
        Assert.Equal(Emsg(name), error.Emsg);
        Assert.Equal(status, error.HttpStatus);
    }

    [Fact]
    public void TheRequestTimeIsKept()
    {
        Classified result = Classifier.Classify("X", 200, Body("invalid_token"), false, Expect.Object);

        var error = Assert.IsType<AuthenticationException>(Assert.IsType<Classified.Failed>(result).Error);
        Assert.Equal(Field("invalid_token", "request_time"), error.RequestTime);
    }

    [Fact]
    public void NoDataIsEmptyOnlyWhenAllowed()
    {
        Assert.IsType<Classified.Empty>(
            Classifier.Classify("OrderBook", 200, Body("no_data"), false, Expect.List, true, null));
        Classified refused = Classifier.Classify("OrderBook", 200, Body("no_data"), false, Expect.List, false, null);
        Assert.IsType<ApiException>(Assert.IsType<Classified.Failed>(refused).Error);
    }

    [Fact]
    public async Task AnInvalidTokenOnAReadIsAnAuthenticationErrorOnBothForms()
    {
        await ThrowsOnBoth<AuthenticationException>("invalid_token", "200 OK", c => c.Margins(Ct), c => c.MarginsAsync(Ct));
    }

    [Fact]
    public async Task AnExpiredSessionOnAReadIsAnAuthenticationErrorOnBothForms()
    {
        await ThrowsOnBoth<AuthenticationException>(
            "session_expired", "401 Unauthorized", c => c.Margins(Ct), c => c.MarginsAsync(Ct));
    }

    [Fact]
    public async Task ARejectedCancelIsAnOrderRejectionOnBothFormsAndIsNotResent()
    {
        int requests = await ThrowsOnBoth<OrderRejectedException>(
            "order_reject", "200 OK", c => c.CancelOrder("123", Ct), c => c.CancelOrderAsync("123", Ct));

        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task NoDataOnAListReadIsAnEmptyListOnBothForms()
    {
        await using LoopbackHttpServer server = Respond(Body("no_data"), "200 OK");
        using (TradeSmart client = Client(server))
        {
            Assert.Empty(client.Positions(Ct));
            Assert.Empty(await client.PositionsAsync(Ct));
        }

        await server.StopAsync();
    }

    [Fact]
    public async Task ASearchWithNoMatchIsAnEmptyListOnBothForms()
    {
        await using LoopbackHttpServer server = Respond(Body("search_no_data"), "404 Not Found");
        using (TradeSmart client = Client(server))
        {
            Assert.Empty(client.SearchInstruments("zzzz", Ct));
            Assert.Empty(await client.SearchInstrumentsAsync("zzzz", Ct));
        }

        await server.StopAsync();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Both forms throw exactly <typeparamref name="T"/> with the fixture's <c>emsg</c>; the requests seen.</summary>
    private static async Task<int> ThrowsOnBoth<T>(
        string name, string status, Action<TradeSmart> blocking, Func<TradeSmart, Task> async)
        where T : ApiException
    {
        await using LoopbackHttpServer server = Respond(Body(name), status);
        using (TradeSmart client = Client(server))
        {
            Assert.Equal(Emsg(name), Assert.Throws<T>(() => blocking(client)).Emsg);
            Assert.Equal(Emsg(name), (await Assert.ThrowsAsync<T>(() => async(client))).Emsg);
        }

        await server.StopAsync();
        return server.Requests.Count;
    }

    /// <summary>The named body of <c>errors.json</c>, as the server sends it.</summary>
    private static string Body(string name)
    {
        using var errors = JsonDocument.Parse(Fixtures.Text("errors.json"));
        return errors.RootElement.GetProperty(name).GetRawText();
    }

    private static string Field(string name, string field)
    {
        using var errors = JsonDocument.Parse(Fixtures.Text("errors.json"));
        return errors.RootElement.GetProperty(name).GetProperty(field).GetString()!;
    }

    private static string Emsg(string name) => Field(name, "emsg");

    private static LoopbackHttpServer Respond(string body, string status) =>
        new(_ => ServerAction.Respond, responder: _ => Reply(body, status));

    private static TradeSmart Client(LoopbackHttpServer server) => new(
        "TEST123",
        new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = ClientConfig.Default with { BaseUrl = server.BaseUri.AbsoluteUri },
        });

    private static string Reply(string body, string status)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        return "HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: "
            + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + Encoding.Latin1.GetString(bytes);
    }
}

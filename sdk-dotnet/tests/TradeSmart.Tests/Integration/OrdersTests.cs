using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The order, GTT and OCO writes (contract §2.4, §2.8, §2.9, §4.2.1, §5.2-5.6) against a loopback HTTP server answering
/// with the shared fixtures: the acknowledged ids, the success words and failure words, at most one request per call,
/// one outcome line per call, prices on the wire under another culture, and refusals with nothing sent.
/// </summary>
public sealed class OrdersTests
{
    private const string OrderId = "26111000000001";
    private const string GttAlertId = "26111200000010";
    private const string OcoAlertId = "26111800000001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly PlaceOrderParams Limit = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Price = 1500m,
        Tag = "synthetic-1",
    };

    private static readonly ModifyGttParams GttModify = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        AlertType = GttAlertType.LTP_BELOW,
        TriggerValue = "1500",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Tag = "synthetic-gtt",
        Price = "1500",
        Validity = Validity.DAY,
        AlertValidity = GttValidity.GTT,
    };

    private static readonly PlaceGttParams GttPlace = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "INFY-EQ",
        AlertType = GttAlertType.LTP_BELOW,
        TriggerValue = "1500",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Tag = "synthetic-gtt",
        Price = "1500",
    };

    private static readonly PlaceOcoParams OcoPlace = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "RELIANCE-EQ",
        TransactionType = TransactionType.BUY,
        Quantity = 1,
        Product = Product.CNC,
        StopLoss = new OcoLeg { TriggerValue = "1430", Price = "1440" },
        Target = new OcoLeg { TriggerValue = "1170", Price = "1160" },
    };

    private static readonly ModifyOcoParams OcoModify = new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "RELIANCE-EQ",
        TransactionType = TransactionType.BUY,
        Quantity = 1,
        Product = Product.CNC,
        StopLoss = new OcoLeg { TriggerValue = "1430", Price = "1440" },
        Target = new OcoLeg { TriggerValue = "1170", Price = "1160" },
        Validity = Validity.DAY,
        AlertValidity = GttValidity.GTT,
    };

    [Fact]
    public async Task APlacedOrderReturnsItsIdInBothForms()
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("place_order_success.json"));
        string blocking;
        string nonBlocking;
        using (TradeSmart client = Client(server))
        {
            blocking = client.PlaceOrder(Limit, Ct);
            nonBlocking = await client.PlaceOrderAsync(Limit, Ct);
        }

        await server.StopAsync();
        Assert.Equal("26110700000001", blocking);
        Assert.Equal("26110700000001", nonBlocking);
        Assert.Equal(2, server.CountRequests("/PlaceOrder"));
        Assert.Contains("\"ordersource\":\"API\"", server.Requests[0].Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APlaceOrderAnswered503IsAnUnknownOutcomeSentOnce(bool useAsync)
    {
        await using LoopbackHttpServer server = Respond("<html>503 Service Unavailable</html>", status: "503 Service Unavailable");
        Exception? error;
        using (TradeSmart client = Client(server, ClientConfig.Default with { MaxRetries = 3 }))
        {
            error = useAsync
                ? await Record.ExceptionAsync(() => client.PlaceOrderAsync(Limit, Ct))
                : Record.Exception(() => client.PlaceOrder(Limit, Ct));
        }

        await server.StopAsync();
        OrderStatusUnknownException unknown = Assert.IsType<OrderStatusUnknownException>(error);
        Assert.Contains("orders()", unknown.Message, StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task EachWriteLogsOneOutcomeLine()
    {
        var logs = new InMemoryLoggerProvider();
        using ILoggerFactory factory = logs.CreateFactory();
        await using LoopbackHttpServer server = Respond(Fixtures.Text("place_order_success.json"));
        using (TradeSmart client = Client(server, ClientConfig.Default with { LoggerFactory = factory }))
        {
            client.PlaceOrder(Limit, Ct);
            await client.PlaceOrderAsync(Limit, Ct);
            Assert.Throws<RequestValidationException>(() => client.PlaceOrder(Limit with { Quantity = 0 }, Ct));
        }

        await server.StopAsync();
        string[] lines = [.. logs.Lines
            .Where(line => line.Category == SdkLog.OrdersName && line.Level == LogLevel.Information)
            .Select(line => line.Message)];
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.StartsWith("PlaceOrder accepted order_id=26110700000001 in ", line, StringComparison.Ordinal));
        Assert.All(logs.Lines, line => Assert.DoesNotContain("INFY", line.Message, StringComparison.Ordinal));
        Assert.All(logs.Lines, line => Assert.DoesNotContain("synthetic-1", line.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("hi-IN")]
    [InlineData("ar-SA")]
    public async Task PricesAreInvariantTextUnderEveryCulture(string culture)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            await using LoopbackHttpServer server = Respond(Fixtures.Text("place_order_success.json"));
            using (TradeSmart client = Client(server))
            {
                client.PlaceOrder(Limit with { Price = 101.1 }, Ct);
                await client.PlaceOrderAsync(Limit with { Price = 2000 }, Ct);
                client.PlaceOrder(Limit with { Price = 101.10m }, Ct);
            }

            await server.StopAsync();
            Assert.Contains("\"prc\":\"101.1\"", server.Requests[0].Body, StringComparison.Ordinal);
            Assert.Contains("\"prc\":\"2000\"", server.Requests[1].Body, StringComparison.Ordinal);
            Assert.Contains("\"prc\":\"101.10\"", server.Requests[2].Body, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task AnOrderAcknowledgedWithoutANumberIsUnknown()
    {
        await using LoopbackHttpServer server = Respond("{\"stat\":\"Ok\",\"norenordno\":\"  \"}");
        using (TradeSmart client = Client(server))
        {
            Assert.Throws<OrderStatusUnknownException>(() => client.PlaceOrder(Limit, Ct));
        }

        await server.StopAsync();
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ModifyReturnsTheAcknowledgedNumberElseTheResultElseTheSentId()
    {
        var modify = new ModifyOrderParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = "INFY-EQ",
            Quantity = 1,
            Price = "1500",
            OrderType = OrderType.LIMIT,
            Product = Product.CNC,
        };
        string[] replies =
        [
            "{\"stat\":\"Ok\",\"norenordno\":\" 26111000000002 \"}",
            "{\"stat\":\"Ok\",\"result\":\"26111000000003\"}",
            "{\"stat\":\"Ok\",\"norenordno\":\"  \",\"result\":26111000000004}",
            "{\"stat\":\"Ok\",\"result\":1.5}",
            "{\"stat\":\"Ok\"}",
        ];
        int next = 0;
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond, responder: _ => Reply(replies[Interlocked.Increment(ref next) - 1]));
        string[] ids;
        using (TradeSmart client = Client(server))
        {
            ids = [.. replies.Select(_ => client.ModifyOrder(OrderId, modify, Ct))];
        }

        await server.StopAsync();
        // A blank number is skipped, an integer result is its digits, a fraction is not an order number.
        Assert.Equal(["26111000000002", "26111000000003", "26111000000004", OrderId, OrderId], ids);
    }

    [Fact]
    public async Task CancelAndExitReturnTheSentId()
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("cancel_order_success.json"));
        using (TradeSmart client = Client(server))
        {
            Assert.Equal(OrderId, client.CancelOrder(OrderId, Ct));
            Assert.Equal(OrderId, await client.ExitOrderAsync(OrderId, "BO", Ct));
        }

        await server.StopAsync();
        Assert.Equal(["/CancelOrder", "/ExitSNOOrder"], server.Requests.Select(request => request.Path));
        Assert.EndsWith("\"prd\":\"B\"}", server.Requests[1].Body, StringComparison.Ordinal);
    }

    /// <summary>
    /// The live server acknowledges a cancel with <c>stat</c> Ok and the order id in <c>result</c> (no
    /// <c>norenordno</c>): the shared <c>cancel_order_ack_live_shape.json</c>.
    /// </summary>
    [Fact]
    public async Task TheLiveCancelAckShapeReturnsTheOrderIdOnBothForms()
    {
        string ack = Fixtures.Text("cancel_order_ack_live_shape.json");
        using (var parsed = System.Text.Json.JsonDocument.Parse(ack))
        {
            Assert.False(parsed.RootElement.TryGetProperty("norenordno", out _));
            Assert.Equal(OrderId, parsed.RootElement.GetProperty("result").GetString());
        }

        await using LoopbackHttpServer server = Respond(ack);
        using (TradeSmart client = Client(server))
        {
            Assert.Equal(OrderId, client.CancelOrder(OrderId, Ct));
            Assert.Equal(OrderId, await client.CancelOrderAsync(OrderId, Ct));
        }

        await server.StopAsync();
        Assert.Equal(["/CancelOrder", "/CancelOrder"], server.Requests.Select(request => request.Path));
    }

    [Fact]
    public async Task TheConfiguredAlgoIdIsSentLastUnlessTheCallSetsOne()
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("place_order_success.json"));
        using (TradeSmart client = Client(server, ClientConfig.Default with { AlgoId = "111" }))
        {
            client.PlaceOrder(Limit, Ct);
            client.PlaceOrder(Limit with { AlgoId = "222" }, Ct);
        }

        await server.StopAsync();
        Assert.EndsWith("\"algo_id\":\"111\"}", server.Requests[0].Body, StringComparison.Ordinal);
        Assert.EndsWith("\"algo_id\":\"222\"}", server.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OrderMarginParsesItsFixture()
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("order_margin_success.json"));
        OrderMargin margin;
        using (TradeSmart client = Client(server))
        {
            margin = await client.OrderMarginAsync(
                new OrderMarginParams
                {
                    Exchange = Exchange.NSE,
                    Tradingsymbol = "INFY-EQ",
                    Quantity = 1,
                    Price = "1500",
                    Product = Product.CNC,
                    TransactionType = TransactionType.BUY,
                    OrderType = OrderType.LIMIT,
                },
                Ct);
        }

        await server.StopAsync();
        Assert.Equal("Ok", margin.Stat);
        Assert.Equal(["/GetOrderMargin"], server.Requests.Select(request => request.Path));
    }

    [Theory]
    [InlineData("{\"stat\":\"oi CREATED\",\"al_id\":\"26111200000010\"}", true)]
    [InlineData("{\"stat\":\"Oi created\",\"al_id\":\"26111200000010\"}", true)]
    [InlineData("{\"stat\":\"Oi created\",\"al_id\":\"  \"}", false)]
    [InlineData("{\"stat\":\"Oi created\"}", false)]
    [InlineData("{\"stat\":\"Ok\",\"al_id\":\"26111200000010\"}", false)]
    public async Task APlacedGttNeedsItsWordAndAnAlertId(string reply, bool accepted)
    {
        await using LoopbackHttpServer server = Respond(reply);
        Exception? error;
        string? id = null;
        using (TradeSmart client = Client(server))
        {
            error = Record.Exception(() => id = client.PlaceGtt(GttPlace, Ct));
        }

        await server.StopAsync();
        Assert.Single(server.Requests);
        if (accepted)
        {
            Assert.Null(error);
            Assert.Equal(GttAlertId, id);
        }
        else
        {
            OrderStatusUnknownException unknown = Assert.IsType<OrderStatusUnknownException>(error);
            Assert.Contains("pending_gtts()", unknown.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheGttWritesAcceptTheirFixtures()
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => Reply(Fixtures.Text(request.Path switch
            {
                "/PlaceGTTOrder" => "place_gtt_success.json",
                "/ModifyGTTOrder" => "modify_gtt_success.json",
                _ => "cancel_gtt_success.json",
            })));
        using (TradeSmart client = Client(server))
        {
            Assert.Equal(GttAlertId, client.PlaceGtt(GttPlace, Ct));
            Assert.False(string.IsNullOrWhiteSpace(client.ModifyGtt(GttAlertId, GttModify, Ct)));
            Assert.False(string.IsNullOrWhiteSpace(await client.CancelGttAsync(GttAlertId, Ct)));
        }

        await server.StopAsync();
        Assert.Equal(["/PlaceGTTOrder", "/ModifyGTTOrder", "/CancelGTTOrder"], server.Requests.Select(request => request.Path));
    }

    [Fact]
    public async Task TheOcoWritesAcceptTheirWords()
    {
        await using var server = new LoopbackHttpServer(
            _ => ServerAction.Respond,
            responder: request => Reply(Fixtures.Text(request.Path switch
            {
                "/PlaceOCOOrder" => "place_oco_success.json",
                "/ModifyOCOOrder" => "modify_oco_success.json",
                _ => "cancel_oco_success.json",
            })));
        using (TradeSmart client = Client(server))
        {
            Assert.Equal(OcoAlertId, client.PlaceOco(OcoPlace, Ct));
            Assert.Equal(OcoAlertId, await client.ModifyOcoAsync(OcoAlertId, OcoModify, Ct));
            Assert.Equal(OcoAlertId, client.CancelOco(OcoAlertId, Ct));
        }

        await server.StopAsync();
        Assert.Equal(["/PlaceOCOOrder", "/ModifyOCOOrder", "/CancelOCOOrder"], server.Requests.Select(request => request.Path));
        Assert.Contains("\"var_name\":\"x\",\"d\":\"1430\"", server.Requests[0].Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ModifyOco")]
    [InlineData("CancelOco")]
    [InlineData("ModifyGtt")]
    [InlineData("CancelGtt")]
    public async Task InvalidOiOnAModifyOrCancelIsARejection(string method)
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("modify_oco_invalid.json"));
        Exception? error;
        using (TradeSmart client = Client(server))
        {
            error = await Record.ExceptionAsync(() => method switch
            {
                "ModifyOco" => client.ModifyOcoAsync(OcoAlertId, OcoModify, Ct),
                "CancelOco" => client.CancelOcoAsync(OcoAlertId, Ct),
                "ModifyGtt" => client.ModifyGttAsync(GttAlertId, GttModify, Ct),
                _ => client.CancelGttAsync(GttAlertId, Ct),
            });
        }

        await server.StopAsync();
        OrderRejectedException rejected = Assert.IsType<OrderRejectedException>(error);
        Assert.Equal("Invalid Oi", rejected.Message);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheDocumentedCancelWordIsUnknown(bool oco)
    {
        await using LoopbackHttpServer server = Respond("{\"stat\":\"Oi delete success\",\"al_id\":\"26111200000010\"}");
        Exception? error;
        using (TradeSmart client = Client(server))
        {
            error = Record.Exception(() => oco ? client.CancelOco(OcoAlertId, Ct) : client.CancelGtt(GttAlertId, Ct));
        }

        await server.StopAsync();
        Assert.IsType<OrderStatusUnknownException>(error);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AModifyWithoutItsValiditiesIsRefusedWithNothingSent(bool alertValidity)
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("modify_oco_success.json"));
        Exception? ocoError;
        Exception? gttError;
        using (TradeSmart client = Client(server))
        {
            ocoError = await Record.ExceptionAsync(() => client.ModifyOcoAsync(
                OcoAlertId, alertValidity ? OcoModify with { AlertValidity = null } : OcoModify with { Validity = null }, Ct));
            gttError = Record.Exception(() => client.ModifyGtt(
                GttAlertId, alertValidity ? GttModify with { AlertValidity = null } : GttModify with { Validity = null }, Ct));
        }

        await server.StopAsync();
        string field = alertValidity ? "validity" : "ret";
        foreach (Exception? error in new[] { ocoError, gttError })
        {
            RequestValidationException refused = Assert.IsType<RequestValidationException>(error);
            FieldError entry = Assert.Single(refused.Errors);
            Assert.Equal([field], entry.Loc);
            Assert.Equal("missing", entry.Type);
        }

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ADifferentAcknowledgedAlertIdIsReturnedAsReceived()
    {
        var logs = new InMemoryLoggerProvider();
        using ILoggerFactory factory = logs.CreateFactory();
        await using LoopbackHttpServer server = Respond("{\"stat\":\"OI deleted\",\"al_id\":\"26111800000099\"}");
        string id;
        using (TradeSmart client = Client(server, ClientConfig.Default with { LoggerFactory = factory }))
        {
            id = client.CancelOco(OcoAlertId, Ct);
        }

        await server.StopAsync();
        Assert.Equal("26111800000099", id);
        LogLine debug = Assert.Single(logs.Lines, line => line.Category == SdkLog.RootName && line.Level == LogLevel.Debug);
        Assert.Equal("CancelOCOOrder: the acknowledged alert id differs from the one sent", debug.Message);
    }

    [Fact]
    public async Task NullParametersAreAnArgumentError()
    {
        await using LoopbackHttpServer server = Respond(Fixtures.Text("place_order_success.json"));
        using (TradeSmart client = Client(server))
        {
            Assert.Throws<ArgumentNullException>(() => client.PlaceOrder(null!, Ct));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.PlaceOcoAsync(null!, Ct));
            Assert.Throws<ArgumentNullException>(() => client.ModifyGtt(GttAlertId, null!, Ct));
        }

        await server.StopAsync();
        Assert.Empty(server.Requests);
    }

    private static LoopbackHttpServer Respond(string body, string status = "200 OK") =>
        new(_ => ServerAction.Respond, responder: _ => Reply(body, status));

    private static TradeSmart Client(LoopbackHttpServer server, ClientConfig? config = null) => new(
        "TEST123",
        new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = (config ?? ClientConfig.Default) with { BaseUrl = server.BaseUri.AbsoluteUri },
        });

    private static string Reply(string body, string status = "200 OK")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        return "HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: "
            + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + Encoding.Latin1.GetString(bytes);
    }
}

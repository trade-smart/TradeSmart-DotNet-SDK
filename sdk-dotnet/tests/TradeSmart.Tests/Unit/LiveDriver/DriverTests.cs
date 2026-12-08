using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.LiveDriver;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Testing;

namespace TradeSmartOnline.Sdk.Tests.Unit.LiveDriver;

/// <summary>
/// The live-order driver's protocol loop (specifications/live-driver.md, protocol 2), in process, on the offline broker
/// (its loopback server; nothing leaves the machine): the handshake, one reply per request, exactly one SDK call per
/// request (the broker's <see cref="OfflineBroker.Requests"/>), the wire body of every write, every error type and its
/// fields, the value encoding, protocol violations (no reply, no call), exit on end of file, and the driver's stdout
/// holding only protocol lines while its logs go masked to stderr.
/// </summary>
public sealed class DriverTests : IDisposable
{
    internal const string Nonce = "nonce-driver-test-0123456789abcdef";
    private const string Option = "NIFTY27NOV27C24000";
    private const string SyntheticToken = "synthetic-driver-token-7f3a9c2e5b1d";

    private static readonly string[] ContractErrors =
    [
        "APIError", "AuthenticationError", "RateLimitError", "NotFoundError", "ServerError", "OrderRejectedError",
        "ResponseParseError", "OrderStatusUnknownError", "NetworkError", "RequestTimeoutError", "RequestValidationError",
        "ConfigurationError", "ValueError",
    ];

    private readonly List<IDisposable> _open = [];

    public void Dispose()
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            _open[i].Dispose();
        }
    }

    // ------------------------------------------------------------------ the rig

    private OfflineBroker Broker()
    {
        var broker = new OfflineBroker();
        _open.Add(broker);
        broker.AddInstrument(new Instrument("NFO", "2003", Option)
        {
            LotSize = 75,
            InstrumentType = "OPTIDX",
            Expiry = new DateOnly(2027, 11, 25),
            Strike = 24000,
            OptionType = "CE",
            Underlying = "NIFTY",
            Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["frzqty"] = 1801 },
        });
        broker.AddInstrument(new Instrument("NSE", "3045", "ITC-EQ"));
        return broker;
    }

    /// <summary>A driver client on <paramref name="broker"/> (reads not retried, so one request is one call).</summary>
    private TradeSmart Client(OfflineBroker broker, ClientConfig? config = null, Func<ITransport, ITransport>? around = null)
    {
        TradeSmart client = Driver.Tapped(broker.Client(config ?? new ClientConfig { MaxRetries = 0 }), around);
        _open.Add(client);
        return client;
    }

    internal sealed record Outcome(int Status, string Stdout, string Stderr)
    {
        public IReadOnlyList<string> Lines => Stdout.Split('\n')[..^1];

        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Replies => [.. Lines.Skip(1).Select(Obj)];

        public IReadOnlyDictionary<string, object?> Reply => Assert.Single(Replies);
    }

    private static Outcome Serve(TradeSmart client, string input, DriverLog? log = null, StringWriter? stderr = null)
    {
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        stderr ??= new StringWriter(CultureInfo.InvariantCulture);
        log ??= new DriverLog(stderr, new Masker([SyntheticToken]));
        int status = Driver.Serve(
            new StringReader(input), stdout, client, DriverProtocol.Hello.Of("uat", client.ClientId, Nonce), log);
        return new Outcome(status, stdout.ToString(), stderr.ToString());
    }

    internal static string Line(long id, string method, string args = "{}") =>
        "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"" + method + "\",\"args\":" + args + "}\n";

    internal static IReadOnlyDictionary<string, object?> Obj(object? value) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(value is string text ? JsonReader.Parse(text) : value);

    private static IReadOnlyList<object?> List(object? value) => Assert.IsAssignableFrom<IReadOnlyList<object?>>(value);

    /// <summary>One request through the driver: its reply and how many REST requests reached the broker for it.</summary>
    private static (IReadOnlyDictionary<string, object?> Reply, IReadOnlyList<OfflineRequest> Sent) Call(
        OfflineBroker broker, TradeSmart client, string method, string args = "{}")
    {
        int before = broker.Requests.Count;
        Outcome outcome = Serve(client, Line(7, method, args));
        Assert.Equal(Driver.Ok, outcome.Status);
        IReadOnlyDictionary<string, object?> reply = outcome.Reply;
        Assert.Equal(new JsonNumber("7"), reply["id"]);
        Assert.True(reply.ContainsKey("result") ^ reply.ContainsKey("error"), "exactly one of result and error");
        return (reply, [.. broker.Requests.Skip(before)]);
    }

    private static string Result(IReadOnlyDictionary<string, object?> reply) =>
        Assert.IsType<string>(reply.ContainsKey("result") ? reply["result"] : throw new InvalidOperationException(
            "an error reply: " + JsonText(reply)));

    private static IReadOnlyDictionary<string, object?> Error(IReadOnlyDictionary<string, object?> reply)
    {
        Assert.False(reply.ContainsKey("result"));
        IReadOnlyDictionary<string, object?> error = Obj(reply["error"]);
        Assert.Contains(Assert.IsType<string>(error["type"]), ContractErrors);
        return error;
    }

    private static string JsonText(object? value) => DriverProtocol.Json(value);

    private const string Place =
        "{\"exchange\":\"NSE\",\"tradingsymbol\":\"ITC-EQ\",\"quantity\":1,\"transaction_type\":\"BUY\","
        + "\"product\":\"CNC\",\"order_type\":\"LIMIT\",\"price\":\"360.00\",\"validity\":\"DAY\",\"tag\":\"drv-1\"}";

    private const string GttArgs =
        "{\"exchange\":\"NSE\",\"tradingsymbol\":\"ITC-EQ\",\"alert_type\":\"LTP_B_O\",\"trigger_value\":\"300\","
        + "\"quantity\":1,\"transaction_type\":\"BUY\",\"product\":\"CNC\",\"order_type\":\"LIMIT\",\"tag\":\"drv-gtt\","
        + "\"price\":\"300\",\"validity\":\"DAY\",\"alert_validity\":\"GTT\"}";

    private static string OcoArgs(string stopTrigger) =>
        "{\"exchange\":\"NSE\",\"tradingsymbol\":\"ITC-EQ\",\"transaction_type\":\"SELL\",\"quantity\":1,"
        + "\"product\":\"CNC\",\"stop_loss\":{\"trigger_value\":\"" + stopTrigger + "\",\"price\":\"94.5\","
        + "\"order_type\":\"LMT\",\"trigger_price\":null},\"target\":{\"trigger_value\":\"105\",\"price\":\"105\","
        + "\"order_type\":\"LMT\"},\"validity\":\"DAY\",\"alert_validity\":\"GTT\",\"tag\":\"drv-oco\"}";

    /// <summary>A write's success: its id, its wire body (account ids removed) and its HTTP status, one request.</summary>
    private static string AssertWrite(
        (IReadOnlyDictionary<string, object?> Reply, IReadOnlyList<OfflineRequest> Sent) call, string endpoint)
    {
        string id = Result(call.Reply);
        Assert.False(string.IsNullOrWhiteSpace(id));
        OfflineRequest sent = Assert.Single(call.Sent);
        Assert.Equal(endpoint, sent.Endpoint);
        IReadOnlyDictionary<string, object?> raw = Obj(call.Reply["raw"]);
        Assert.Equal(new JsonNumber("200"), call.Reply["http_status"]);
        foreach (string key in new[] { "uid", "actid", "client_id", "user_id", "account_id" })
        {
            Assert.False(raw.ContainsKey(key), key);
        }

        return id;
    }

    // ------------------------------------------------------------------ handshake, end of file

    [Fact]
    public void TheHandshakeComesFirstAndEndOfInputEndsTheDriverWithStatusZero()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Outcome outcome = Serve(client, "");

        Assert.Equal(Driver.Ok, outcome.Status);
        string hello = Assert.Single(outcome.Lines);
        Assert.Equal(
            "{\"hello\":{\"sdk\":\"dotnet\",\"version\":\"2.2.0\",\"environment\":\"uat\",\"client_id\":\""
            + broker.ClientId + "\",\"run\":\"" + Nonce + "\",\"protocol\":2}}",
            hello);
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public void RequestsAreAnsweredOneByOneInOrderWithTheirIds()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Outcome outcome = Serve(client, Line(3, "profile") + Line(-9, "gtt_alert_types") + Line(12, "orders"));

        Assert.Equal(Driver.Ok, outcome.Status);
        Assert.Equal(
            [new JsonNumber("3"), new JsonNumber("-9"), new JsonNumber("12")],
            outcome.Replies.Select(reply => reply["id"]));
        Assert.Equal(["UserDetails", "GetEnabledGTTs", "OrderBook"], broker.Requests.Select(r => r.Endpoint));
    }

    // ------------------------------------------------------------------ the eleven writes

    [Fact]
    public void EveryOrderWriteAnswersItsIdWireBodyAndStatusAfterExactlyOneRequest()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        string id = AssertWrite(Call(broker, client, "place_order", Place), "PlaceOrder");
        Assert.Equal(id, Obj(List(Call(broker, client, "orders").Reply["result"])[0])["order_id"]);

        string modified = AssertWrite(
            Call(broker, client, "modify_order", "{\"order_id\":\"" + id + "\",\"exchange\":\"NSE\",\"tradingsymbol\":"
                + "\"ITC-EQ\",\"order_type\":\"LIMIT\",\"product\":\"CNC\",\"price\":\"361.00\",\"quantity\":1}"),
            "ModifyOrder");
        Assert.Equal(id, modified);
        Assert.Equal(id, AssertWrite(Call(broker, client, "cancel_order", "{\"order_id\":\"" + id + "\"}"), "CancelOrder"));

        string cover = AssertWrite(
            Call(broker, client, "place_order", Place.Replace("\"CNC\"", "\"CO\"", StringComparison.Ordinal)
                .Replace("}", ",\"book_loss_price\":\"350.00\"}", StringComparison.Ordinal)),
            "PlaceOrder");
        Assert.Equal(
            cover, AssertWrite(Call(broker, client, "exit_order", "{\"order_id\":\"" + cover + "\",\"product\":\"CO\"}"), "ExitSNOOrder"));
    }

    [Fact]
    public void EveryGttAndOcoWriteAnswersItsAlertIdWireBodyAndStatusAfterExactlyOneRequest()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        string alert = AssertWrite(Call(broker, client, "place_gtt", GttArgs), "PlaceGTTOrder");
        IReadOnlyDictionary<string, object?> pending = Obj(Assert.Single(List(Call(broker, client, "pending_gtts").Reply["result"])));
        Assert.Equal(alert, pending["alert_id"]);
        Assert.Equal("300.00", pending["trigger_value"]); // a Decimal as its exact text (the broker's two places)
        Assert.False(pending.ContainsKey("is_oco")); // a computed reader, not a model field
        Assert.Equal(alert, AssertWrite(
            Call(broker, client, "modify_gtt", GttArgs.Replace("{", "{\"alert_id\":\"" + alert + "\",", StringComparison.Ordinal)
                .Replace("\"300\"", "\"290\"", StringComparison.Ordinal)),
            "ModifyGTTOrder"));
        var cancelled = Call(broker, client, "cancel_gtt", "{\"alert_id\":\"" + alert + "\"}");
        Assert.Equal(alert, AssertWrite(cancelled, "CancelGTTOrder"));
        Assert.Equal("OI deleted", Obj(cancelled.Reply["raw"])["stat"]);

        var oco = Call(broker, client, "place_oco", OcoArgs("95"));
        string ocoId = AssertWrite(oco, "PlaceOCOOrder");
        Assert.Equal("OI created", Obj(oco.Reply["raw"])["stat"]);
        Assert.Equal(ocoId, AssertWrite(
            Call(broker, client, "modify_oco", OcoArgs("96").Replace("{\"exchange\"", "{\"alert_id\":\"" + ocoId + "\",\"exchange\"", StringComparison.Ordinal)),
            "ModifyOCOOrder"));
        Assert.Equal(ocoId, AssertWrite(Call(broker, client, "cancel_oco", "{\"alert_id\":\"" + ocoId + "\"}"), "CancelOCOOrder"));

        // The OCO is gone: a second cancel is the server's "Invalid Oi", a rejection decided by the stat alone.
        var invalid = Call(broker, client, "cancel_oco", "{\"alert_id\":\"" + ocoId + "\"}");
        OfflineRequest again = Assert.Single(invalid.Sent);
        Assert.Equal("CancelOCOOrder", again.Endpoint);
        IReadOnlyDictionary<string, object?> error = Error(invalid.Reply);
        Assert.Equal("OrderRejectedError", error["type"]);
        Assert.Equal("Invalid Oi", error["stat"]);
        Assert.Equal("Invalid Oi", error["emsg"]); // the error's own emsg (the SDK names the stat word)
        Assert.Equal(new JsonNumber("200"), error["http_status"]);
        Assert.Equal("Invalid Oi", Obj(error["raw"])["stat"]);
        Assert.Null(error["sliced_result"]);
        Assert.Empty(List(error["fields"]));
        Assert.False(error.ContainsKey("sent"));
    }

    [Fact]
    public void ASlicedOrderCarriesOneWireBodyPerPlacedSlice()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string args =
            "{\"exchange\":\"NFO\",\"tradingsymbol\":\"" + Option + "\",\"quantity\":3600,\"transaction_type\":\"BUY\","
            + "\"product\":\"NRML\",\"order_type\":\"LIMIT\",\"price\":\"100.00\",\"tag\":\"drv-sliced\","
            + "\"max_slices\":5,\"max_slice_quantity\":1800}";

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) = Call(broker, client, "place_sliced_order", args);

        IReadOnlyDictionary<string, object?> result = Obj(reply["result"]);
        Assert.Equal(new JsonNumber("3600"), result["requested_quantity"]);
        Assert.Equal([new JsonNumber("1800"), new JsonNumber("1800")], List(result["slice_quantities"]));
        IReadOnlyList<object?> ids = List(result["order_ids"]);
        Assert.Equal(2, ids.Count);
        Assert.Equal(new JsonNumber("3600"), result["placed_quantity"]);
        Assert.Equal(new JsonNumber("0"), result["unsent_quantity"]);
        Assert.Equal(true, result["complete"]);
        Assert.Null(result["error"]);
        IReadOnlyList<object?> slices = List(result["slices"]);
        Assert.Equal(2, slices.Count);
        for (int i = 0; i < 2; i++)
        {
            IReadOnlyDictionary<string, object?> slice = Obj(slices[i]);
            Assert.Equal(ids[i], slice["order_id"]);
            Assert.Equal(ids[i], Obj(slice["raw"])["norenordno"]);
            Assert.Equal(new JsonNumber("200"), slice["http_status"]);
        }

        Assert.Equal(2, sent.Count(request => request.Endpoint == "PlaceOrder"));
        Assert.False(reply.ContainsKey("raw"));
    }

    [Fact]
    public void ASlicedOrderWhoseFirstSliceIsAmbiguousCarriesItsEmptyPartialResult()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.TimeoutAfterSend());
        string args =
            "{\"exchange\":\"NFO\",\"tradingsymbol\":\"" + Option + "\",\"quantity\":3600,\"transaction_type\":\"BUY\","
            + "\"product\":\"NRML\",\"order_type\":\"LIMIT\",\"price\":\"100.00\",\"max_slice_quantity\":1800}";

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) = Call(broker, client, "place_sliced_order", args);

        IReadOnlyDictionary<string, object?> error = Error(reply);
        Assert.Equal("OrderStatusUnknownError", error["type"]);
        IReadOnlyDictionary<string, object?> partial = Obj(error["sliced_result"]);
        Assert.Equal(false, partial["complete"]);
        Assert.Empty(List(partial["order_ids"]));
        Assert.Empty(List(partial["slices"]));
        Assert.Single(sent, request => request.Endpoint == "PlaceOrder"); // never a second slice, never a resend
    }

    // ------------------------------------------------------------------ reads

    public static TheoryData<string, string, string?> EveryRead() => new()
    {
        { "profile", "{}", "UserDetails" },
        { "margins", "{}", "Limits" },
        { "positions", "{}", "PositionBook" },
        { "holdings", "{\"product\":\"CNC\"}", "Holdings" },
        { "orders", "{}", "OrderBook" },
        { "trades", "{}", "TradeBook" },
        { "order_margin", "{\"exchange\":\"NSE\",\"tradingsymbol\":\"ITC-EQ\",\"quantity\":1,\"price\":\"360\",\"product\":\"CNC\",\"transaction_type\":\"BUY\",\"order_type\":\"LIMIT\"}", "GetOrderMargin" },
        { "pending_gtts", "{}", "GetPendingGTTOrder" },
        { "triggered_gtts", "{}", "GetTrgOi" },
        { "gtt_alert_types", "{}", "GetEnabledGTTs" },
        { "search_instruments", "{\"text\":\"ITC\"}", "SearchScrip" },
        { "quote", "{\"exchange\":\"NSE\",\"token\":\"3045\"}", "GetQuotes" },
        { "security_info", "{\"exchange\":\"NSE\",\"token\":\"3045\"}", "GetSecurityInfo" },
        { "option_chain", "{\"exchange\":\"NFO\",\"tradingsymbol\":\"" + Option + "\",\"strike_price\":\"24000\",\"count\":2}", "GetOptionChain" },
        { "historical_data", "{\"exchange\":\"NSE\",\"token\":\"3045\",\"from_date\":\"2026-11-02\",\"to_date\":\"2026-11-26T15:30:00+05:30\",\"interval\":5}", "TPSeries" },
        { "daily_history", "{\"exchange\":\"NSE\",\"tradingsymbol\":\"ITC-EQ\",\"from_date\":\"2026-11-02\",\"to_date\":1795000000}", "EODChartData" },
        { "order_history", "{\"order_id\":\"nosuch\"}", "SingleOrdHist" },
        { "instruments", "{\"exchange\":\"NSE\"}", null },
        { "download_instruments", "{\"exchange\":\"NSE\",\"force\":true}", null },
        { "request", "{\"endpoint\":\"UserDetails\",\"payload\":{},\"state_changing\":false}", "UserDetails" },
    };

    [Theory]
    [MemberData(nameof(EveryRead))]
    public void EveryReadAnswersInTheProtocolShapeWithExactlyOneRequest(string method, string args, string? endpoint)
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) = Call(broker, client, method, args);

        Assert.Contains(method, Driver.Methods);
        Assert.DoesNotContain(method, Driver.Writes);
        if (endpoint is null)
        {
            Assert.Empty(sent); // the script master is a download, not a REST call
            Assert.True(reply.ContainsKey("result"), JsonText(reply));
        }
        else
        {
            Assert.Equal(endpoint, Assert.Single(sent).Endpoint);
        }

        if (!reply.ContainsKey("result"))
        {
            // The broker's documented empty answers (no data) are API errors: still the contract's shape.
            Assert.Equal("APIError", Error(reply)["type"]);
        }

        Assert.False(reply.ContainsKey("raw"));
        string text = JsonText(reply);
        Assert.DoesNotContain("\"uid\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"actid\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"user_id\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"account_id\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AModelResultUsesTheContractNamesDecimalsAsStringsAndInstantsInIst()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = Result(Call(broker, client, "place_order", Place).Reply);

        IReadOnlyDictionary<string, object?> order = Obj(Assert.Single(List(Call(broker, client, "orders").Reply["result"])));

        Assert.Equal(id, order["order_id"]);
        Assert.Equal("360.00", order["price"]); // a Decimal as its exact text
        Assert.Equal(new JsonNumber("1"), order["quantity"]);
        Assert.Equal("B", order["transaction_type"]); // an enum by its wire value
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?\+05:30$", Assert.IsType<string>(order["norentm"]));
        Assert.True(order.ContainsKey("raw") && order.ContainsKey("extra"));

        IReadOnlyDictionary<string, object?> profile = Obj(Call(broker, client, "profile").Reply["result"]);
        Assert.False(profile.ContainsKey("user_id"));
        Assert.False(profile.ContainsKey("account_id"));
        Assert.True(profile.ContainsKey("uname"));
        Assert.False(Obj(profile["raw"]).ContainsKey("uid"));
    }

    // ------------------------------------------------------------------ errors

    [Fact]
    public void ARejectionCarriesTheTypeStatEmsgHttpStatusAndRawAndTheDriverGoesOn()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.Reject("RMS:Margin Exceeds"));

        Outcome outcome = Serve(client, Line(1, "place_order", Place) + Line(2, "place_order", Place));

        Assert.Equal(Driver.Ok, outcome.Status);
        IReadOnlyDictionary<string, object?> error = Error(outcome.Replies[0]);
        Assert.Equal("OrderRejectedError", error["type"]);
        Assert.Equal("Not_Ok", error["stat"]);
        Assert.Equal("RMS:Margin Exceeds", error["emsg"]);
        Assert.Equal(new JsonNumber("200"), error["http_status"]);
        Assert.Equal("Not_Ok", Obj(error["raw"])["stat"]);
        Assert.False(string.IsNullOrEmpty(Assert.IsType<string>(error["message"])));
        Assert.IsType<string>(outcome.Replies[1]["result"]);
        Assert.Equal(2, broker.Requests.Count);
    }

    /// <summary>
    /// A price-band refusal is a <see cref="PriceBandException"/>, a subtype: the driver reports it as the protocol's
    /// <c>OrderRejectedError</c> (live-driver.md), with the same fields, and goes on.
    /// </summary>
    [Fact]
    public void APriceBandRefusalIsReportedAsAnOrderRejectedError()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.Reject("17070: The Price is out of the current LPP range."));

        Outcome outcome = Serve(client, Line(1, "place_order", Place) + Line(2, "place_order", Place));

        Assert.Equal(Driver.Ok, outcome.Status);
        IReadOnlyDictionary<string, object?> error = Error(outcome.Replies[0]);
        Assert.Equal("OrderRejectedError", error["type"]);
        Assert.Equal("Not_Ok", error["stat"]);
        Assert.Equal("17070: The Price is out of the current LPP range.", error["emsg"]);
        Assert.Equal(new JsonNumber("200"), error["http_status"]);
        Assert.IsType<string>(outcome.Replies[1]["result"]);
        Assert.Equal(2, broker.Requests.Count);
        Assert.Equal("OrderRejectedError", DriverProtocol.ContractErrorName(
            new PriceBandException("m", "PlaceOrder", 200, "e", null, null)));
    }

    [Fact]
    public void AnAmbiguousWriteIsOrderStatusUnknownNeverRetried()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.TimeoutAfterSend());

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) = Call(broker, client, "place_order", Place);

        Assert.Equal("OrderStatusUnknownError", Error(reply)["type"]);
        Assert.Single(sent);
        Assert.Single(broker.Orders); // it took effect; the driver never looks it up or sends it again
    }

    [Fact]
    public void AReadServerErrorIsServerErrorAndAServer429IsSent()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("UserDetails", Drills.ServerError(503, json: true));
        Assert.Equal("ServerError", Error(Call(broker, client, "profile").Reply)["type"]);

        broker.FailNext("OrderBook", Drills.RateLimit());
        IReadOnlyDictionary<string, object?> limited = Error(Call(broker, client, "orders").Reply);
        Assert.Equal("RateLimitError", limited["type"]);
        Assert.Equal(true, limited["sent"]);
        Assert.Equal(new JsonNumber("429"), limited["http_status"]);
    }

    [Fact]
    public void TheClientsOwnRateLimiterRefusalSaysNothingWasSent()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(
            broker, new ClientConfig { MaxRetries = 0, RateLimitMode = "raise", OrderRateLimitPerSecond = 1, OrderRateLimitPerMinute = 10 });

        Outcome outcome = Serve(client, Line(1, "place_order", Place) + Line(2, "place_order", Place));

        Assert.IsType<string>(outcome.Replies[0]["result"]);
        IReadOnlyDictionary<string, object?> error = Error(outcome.Replies[1]);
        Assert.Equal("RateLimitError", error["type"]);
        Assert.Equal(false, error["sent"]);
        Assert.Null(error["http_status"]);
        Assert.Single(broker.Requests);
    }

    [Fact]
    public void AnInvalidParameterIsRequestValidationErrorWithItsSortedFieldsAndNothingIsSent()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) =
            Call(broker, client, "place_order", "{\"exchange\":\"NSE\",\"tradingsymbol\":\"ITC-EQ\"}");

        IReadOnlyDictionary<string, object?> error = Error(reply);
        Assert.Equal("RequestValidationError", error["type"]);
        IReadOnlyList<object?> fields = List(error["fields"]);
        Assert.NotEmpty(fields);
        Assert.Equal(fields.Cast<string>().Order(StringComparer.Ordinal), fields.Cast<string>());
        Assert.Empty(sent);
    }

    public static TheoryData<string, string> RefusedArguments() => new()
    {
        { "place_order", Place.Replace("\"360.00\"", "\"abc\"", StringComparison.Ordinal) },
        { "place_order", Place.Replace("\"360.00\"", "360.5", StringComparison.Ordinal) }, // a binary fraction, never used
        { "place_order", Place.Replace("\"quantity\":1", "\"quantity\":\"1\"", StringComparison.Ordinal) },
        { "place_order", Place.Replace("\"quantity\":1", "\"quantity\":1.5", StringComparison.Ordinal) },
        { "place_order", Place.Replace("}", ",\"surprise\":\"x\"}", StringComparison.Ordinal) },
        { "cancel_order", "{}" },
        { "cancel_order", "{\"order_id\":\"\"}" },
        { "cancel_order", "{\"order_id\":7}" },
        { "cancel_gtt", "{\"alert_id\":\"1\",\"extra\":true}" },
        { "place_oco", OcoArgs("95").Replace("\"order_type\":\"LMT\",\"trigger_price\":null", "\"order_type\":\"LMT\",\"bad\":1", StringComparison.Ordinal) },
        { "place_oco", OcoArgs("95").Replace("{\"trigger_value\":\"95\"", "[{\"trigger_value\":\"95\"", StringComparison.Ordinal).Replace("\"price\":\"94.5\",\"order_type\":\"LMT\",\"trigger_price\":null}", "\"price\":\"94.5\"}]", StringComparison.Ordinal) },
        { "historical_data", "{\"exchange\":\"NSE\",\"token\":\"3045\",\"from_date\":\"yesterday\"}" },
        { "profile", "{\"anything\":1}" },
        { "request", "{\"endpoint\":\"UserDetails\",\"payload\":{}}" },
        { "request", "{\"endpoint\":\"UserDetails\",\"payload\":[],\"state_changing\":false}" },
    };

    [Theory]
    [MemberData(nameof(RefusedArguments))]
    public void AnArgumentTheDriverCannotConvertIsValueErrorAndNothingIsCalled(string method, string args)
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) = Call(broker, client, method, args);

        Assert.Equal("ValueError", Error(reply)["type"]);
        Assert.Empty(sent);
    }

    // ------------------------------------------------------------------ an unexpected exception after sending

    /// <summary>A transport that hands the request over (the broker receives it), then throws a non-SDK exception.</summary>
    private sealed class ThrowsAfterSending(ITransport inner) : ITransport
    {
        public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
        {
            inner.Send(request, options, cancellationToken);
            throw new InvalidOperationException("boom after sending; token " + SyntheticToken);
        }

        public Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void AnUnexpectedExceptionAfterSendingIsUnknownForAWriteNetworkErrorForAReadAndTheDriverGoesOn()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, around: inner => new ThrowsAfterSending(inner));

        Outcome outcome = Serve(client, Line(1, "place_order", Place) + Line(2, "profile") + Line(3, "cancel_oco", "{\"alert_id\":\"5\"}"));

        Assert.Equal(Driver.Ok, outcome.Status);
        Assert.Equal(4, outcome.Lines.Count); // the handshake and one reply per request: nothing else on stdout
        IReadOnlyDictionary<string, object?> write = Error(outcome.Replies[0]);
        Assert.Equal("OrderStatusUnknownError", write["type"]);
        Assert.Null(write["raw"]);
        Assert.Equal("NetworkError", Error(outcome.Replies[1])["type"]);
        Assert.Equal("OrderStatusUnknownError", Error(outcome.Replies[2])["type"]);
        Assert.Equal(["PlaceOrder", "UserDetails", "CancelOCOOrder"], broker.Requests.Select(r => r.Endpoint));
        Assert.Single(broker.Orders); // the order is live, and nothing was sent again
        Assert.DoesNotContain(SyntheticToken, outcome.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticToken, outcome.Stderr, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", outcome.Stderr, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ a failure after the hand-over (Java's mapping)

    /// <summary>
    /// <paramref name="inner"/>, except that the <paramref name="nth"/> request to <paramref name="endpoint"/> is handed
    /// over (its <see cref="SendOptions.OnSent"/> runs) and then lost: <paramref name="failure"/> is thrown and the
    /// broker never receives it.
    /// </summary>
    private sealed class FailingAfterSend(ITransport inner, string endpoint, int nth, Func<Exception> failure) : ITransport
    {
        private int _seen;

        public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
        {
            if (request.Uri.AbsolutePath.EndsWith("/" + endpoint, StringComparison.Ordinal) && ++_seen == nth)
            {
                options.OnSent();
                throw failure();
            }

            return inner.Send(request, options, cancellationToken);
        }

        public Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() => inner.Dispose();
    }

    /// <summary>The failures a transport could throw after handing a request over (Java's <c>unexpected()</c> set).</summary>
    public static TheoryData<string> AfterTheHandOver() =>
    [
        "InvalidOperationException", "ArgumentException", "ArgumentOutOfRangeException", "FormatException",
        "ConfigurationException", "RequestValidationException",
    ];

    private static Exception Failure(string name) => name switch
    {
        "InvalidOperationException" => new InvalidOperationException("synthetic failure"),
        "ArgumentException" => new ArgumentException("synthetic failure"),
        "ArgumentOutOfRangeException" => new ArgumentOutOfRangeException(nameof(name), "synthetic failure"),
        "FormatException" => new FormatException("synthetic failure"),
        "ConfigurationException" => new ConfigurationException("synthetic failure"),
        "RequestValidationException" => RequestValidationException.Of("quantity", "value_error", "synthetic failure"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory]
    [MemberData(nameof(AfterTheHandOver))]
    public void AnyFailureAfterAWriteWasHandedOverIsAnUnknownOutcomeNeverAValueErrorAndTheDriverGoesOn(string failure)
    {
        // ArgumentException, ConfigurationException and RequestValidationException say "nothing was sent"; once the
        // write was handed over that cannot be believed: the harness must never read it as not sent.
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, around: inner => new FailingAfterSend(inner, "PlaceOrder", 1, () => Failure(failure)));

        Outcome outcome = Serve(client, Line(1, "place_order", Place) + Line(2, "orders"));

        Assert.Equal(Driver.Ok, outcome.Status);
        Assert.Equal(3, outcome.Lines.Count); // the handshake and one reply per request: nothing else on stdout
        IReadOnlyDictionary<string, object?> error = Error(outcome.Replies[0]);
        Assert.Equal("OrderStatusUnknownError", error["type"]);
        Assert.Null(error["http_status"]);
        Assert.Empty(List(error["fields"]));
        Assert.IsAssignableFrom<IReadOnlyList<object?>>(outcome.Replies[1]["result"]); // the driver continues
        Assert.Equal(["OrderBook"], broker.Requests.Select(r => r.Endpoint)); // handed over, then lost; never resent
    }

    [Theory]
    [MemberData(nameof(AfterTheHandOver))]
    public void AFailureDuringAReadIsANetworkErrorUnlessItIsAContractError(string failure)
    {
        // A contract error keeps its own name on a read (only a write's "nothing was sent" errors after the hand-over
        // are not believed); anything else, an ArgumentException after the request went out included, is a NetworkError.
        string expected = failure switch
        {
            "ConfigurationException" => "ConfigurationError",
            "RequestValidationException" => "RequestValidationError",
            _ => "NetworkError",
        };
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, around: inner => new FailingAfterSend(inner, "OrderBook", 1, () => Failure(failure)));

        Outcome outcome = Serve(client, Line(1, "orders") + Line(2, "orders"));

        Assert.Equal(Driver.Ok, outcome.Status);
        Assert.Equal(expected, Error(outcome.Replies[0])["type"]);
        Assert.IsAssignableFrom<IReadOnlyList<object?>>(outcome.Replies[1]["result"]);
    }

    private const string Sliced =
        "{\"exchange\":\"NFO\",\"tradingsymbol\":\"" + Option + "\",\"quantity\":3600,\"transaction_type\":\"BUY\","
        + "\"product\":\"NRML\",\"order_type\":\"LIMIT\",\"price\":\"100.00\",\"tag\":\"drv-sliced\","
        + "\"max_slices\":5,\"max_slice_quantity\":1800}";

    [Fact]
    public void AnArgumentExceptionAfterASliceWasHandedOverIsAnUnknownOutcome()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(
            broker, around: inner => new FailingAfterSend(inner, "PlaceOrder", 1, () => new ArgumentException("synthetic failure")));

        (IReadOnlyDictionary<string, object?> reply, IReadOnlyList<OfflineRequest> sent) = Call(broker, client, "place_sliced_order", Sliced);

        Assert.Equal("OrderStatusUnknownError", Error(reply)["type"]);
        Assert.DoesNotContain(sent, request => request.Endpoint == "PlaceOrder"); // handed over, then lost
        Assert.Empty(broker.Orders);
    }

    [Fact]
    public void ASlicedOrderTheSdkRefusesBeforeAnySliceIsAValueErrorAndNothingIsPlaced()
    {
        // The plan needs two slices but only one is allowed: refused before any order goes out, so "nothing was sent"
        // is true for the orders (a read the SDK makes first does not change that).
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Outcome outcome = Serve(
            client, Line(1, "place_sliced_order", Sliced.Replace("\"max_slices\":5", "\"max_slices\":1", StringComparison.Ordinal)) + Line(2, "orders"));

        IReadOnlyDictionary<string, object?> error = Error(outcome.Replies[0]);
        Assert.Equal("ValueError", error["type"]);
        Assert.Null(error["http_status"]);
        Assert.Null(error["raw"]);
        Assert.Null(error["sliced_result"]);
        Assert.IsAssignableFrom<IReadOnlyList<object?>>(outcome.Replies[1]["result"]);
        Assert.DoesNotContain(broker.Requests, request => request.Endpoint == "PlaceOrder");
        Assert.Empty(broker.Orders);
    }

    // ------------------------------------------------------------------ the write-success guard

    /// <summary>Runs <paramref name="during"/> once, on the first request to PlaceOrder, then passes it on.</summary>
    private sealed class OnPlaceOrder(ITransport inner, Action during) : ITransport
    {
        private bool _done;

        public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
        {
            if (!_done && request.Uri.AbsolutePath.EndsWith("/PlaceOrder", StringComparison.Ordinal))
            {
                _done = true;
                during();
            }

            return inner.Send(request, options, cancellationToken);
        }

        public Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() => inner.Dispose();
    }

    /// <summary>
    /// A driver client whose writes succeed in the SDK while the driver watches <em>another</em> client's wire tap
    /// (registered in place of its own, as Java's bypass test does): what that tap records during the call is what
    /// <paramref name="onTheWatchedTap"/> does with the watched client, so the guard can be shown seeing a wire body
    /// 0 or 2 times, for another endpoint, or not as JSON, while the SDK returns an order id.
    /// </summary>
    private TradeSmart WatchingAnotherTap(OfflineBroker broker, Action<TradeSmart> onTheWatchedTap)
    {
        TradeSmart watched = Client(broker);
        TradeSmart served = Client(broker, around: inner => new OnPlaceOrder(inner, () => onTheWatchedTap(watched)));
        var lookup = (System.Runtime.CompilerServices.ConditionalWeakTable<TradeSmart, Driver.WireTap>)typeof(Driver)
            .GetField("Taps", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        Assert.True(lookup.TryGetValue(watched, out Driver.WireTap? tap));
        lookup.AddOrUpdate(served, tap);
        return served;
    }

    public static TheoryData<string> GuardCases() => ["seen 0 times", "seen 2 times", "another endpoint", "not JSON"];

    [Theory]
    [MemberData(nameof(GuardCases))]
    public void AnOrderIdWithoutExactlyOneJsonWireBodyForItsEndpointIsAnUnknownOutcome(string guardCase)
    {
        OfflineBroker broker = Broker();
        CancellationToken token = TestContext.Current.CancellationToken;

        void OnTheWatchedTap(TradeSmart watched)
        {
            switch (guardCase)
            {
                case "seen 0 times":
                    break;
                case "seen 2 times": // two bodies, one write: only the count is wrong
                    _ = watched.PlaceOrder(PlaceParams(), token);
                    _ = watched.Profile(token);
                    break;
                case "another endpoint": // one write, one body, for another endpoint
                    _ = Assert.Throws<OrderRejectedException>(() => watched.CancelOrder("nosuch-order", token));
                    break;
                case "not JSON": // one write, one body, for PlaceOrder, that is not JSON
                    broker.FailNext("PlaceOrder", Drills.BadBody());
                    _ = Assert.Throws<OrderStatusUnknownException>(() => watched.PlaceOrder(PlaceParams(), token));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(guardCase));
            }
        }

        TradeSmart client = WatchingAnotherTap(broker, OnTheWatchedTap);

        IReadOnlyDictionary<string, object?> reply = Serve(client, Line(7, "place_order", Place)).Reply;

        IReadOnlyDictionary<string, object?> error = Error(reply);
        Assert.Equal("OrderStatusUnknownError", error["type"]);
        Assert.False(reply.ContainsKey("result"));
        Assert.False(reply.ContainsKey("raw"));
        // The SDK did place the order: the outcome is unknown, never a guessed success.
        Assert.Contains(broker.Orders, order => order.Payload.Values.Any(value => Equals(value, "drv-1")));
    }

    private static PlaceOrderParams PlaceParams() => new()
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "ITC-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Price = 360.00m,
        Tag = "watched",
    };

    // ------------------------------------------------------------------ protocol violations

    public static TheoryData<string, string> Violations() => new()
    {
        { "not JSON", "{not json}\n" },
        { "not an object", "[1,2]\n" },
        { "no id", "{\"method\":\"profile\",\"args\":{}}\n" },
        { "a string id", "{\"id\":\"7\",\"method\":\"profile\",\"args\":{}}\n" },
        { "a fraction id", "{\"id\":7.5,\"method\":\"profile\",\"args\":{}}\n" },
        { "no method", "{\"id\":7,\"args\":{}}\n" },
        { "an empty method", "{\"id\":7,\"method\":\"\",\"args\":{}}\n" },
        { "an unknown method", "{\"id\":7,\"method\":\"place_iceberg_order\",\"args\":{}}\n" },
        { "args not an object", "{\"id\":7,\"method\":\"profile\",\"args\":[]}\n" },
        { "no newline at the end", "{\"id\":7,\"method\":\"profile\",\"args\":{}}" },
        { "an empty line", "\n" },
    };

    [Theory]
    [MemberData(nameof(Violations))]
    public void AProtocolViolationEndsTheDriverWithStatusOneNoReplyAndNoCall(string name, string line)
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Outcome outcome = Serve(client, Line(1, "gtt_alert_types") + line + Line(2, "profile"));

        Assert.Equal(Driver.Violation, outcome.Status);
        Assert.Single(outcome.Replies); // the request before it only
        Assert.Equal(["GetEnabledGTTs"], broker.Requests.Select(r => r.Endpoint));
        Assert.Contains("protocol violation", outcome.Stderr, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    public void AnOverlongLineIsAViolation()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Outcome outcome = Serve(client, new string(' ', Driver.MaxLine + 1) + "\n");

        Assert.Equal(Driver.Violation, outcome.Status);
        Assert.Empty(outcome.Replies);
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public void AnUnknownMethodNameIsCutInTheLog()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Outcome outcome = Serve(client, Line(1, new string('x', 200)));

        Assert.Equal(Driver.Violation, outcome.Status);
        Assert.DoesNotContain(new string('x', 41), outcome.Stderr, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ stdout is the protocol; logs are masked

    [Fact]
    public void StdoutHoldsOnlyProtocolLinesAndEveryLogGoesMaskedToStderr()
    {
        OfflineBroker broker = Broker();
        var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var log = new DriverLog(stderr, new Masker([SyntheticToken]));
        TradeSmart client = Client(broker, new ClientConfig { MaxRetries = 0, LoggerFactory = log.LoggerFactory });
        ILogger logger = log.LoggerFactory.CreateLogger("tradesmart");
        logger.Log(LogLevel.Warning, new EventId(1), "a test line with the token " + SyntheticToken + " and Authorization: Bearer abc.def", null, (state, _) => state);

        Outcome outcome = Serve(client, Line(1, "place_order", Place) + Line(2, "profile"), log, stderr);

        Assert.Equal(Driver.Ok, outcome.Status);
        foreach (string line in outcome.Lines)
        {
            IReadOnlyDictionary<string, object?> message = Obj(line);
            Assert.True(message.ContainsKey("hello") || message.ContainsKey("id"), line);
            Assert.All(line, c => Assert.InRange(c, ' ', '~')); // ASCII only
        }

        Assert.DoesNotContain(SyntheticToken, outcome.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticToken, outcome.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("abc.def", outcome.Stderr, StringComparison.Ordinal);
        Assert.Contains("a test line with the token ***", outcome.Stderr, StringComparison.Ordinal);
        Assert.Contains("PlaceOrder", outcome.Stderr, StringComparison.Ordinal); // the SDK's own outcome line, on stderr
        Assert.DoesNotContain(broker.ClientId, outcome.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMaskingWriterMasksEachLineEvenWhenASecretIsWrittenInPieces()
    {
        var target = new StringWriter(CultureInfo.InvariantCulture);
        var masker = new Masker([SyntheticToken]);
        using (var writer = new MaskingWriter(target, masker))
        {
            writer.Write("first " + SyntheticToken[..10]);
            writer.Write(SyntheticToken[10..] + " end\nsecond Bearer xyz.abc\n");
            writer.Write("partial " + SyntheticToken);
        }

        string text = target.ToString();
        Assert.DoesNotContain(SyntheticToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain("xyz.abc", text, StringComparison.Ordinal);
        Assert.Equal("first *** end\nsecond Bearer ***\npartial ***", text);
    }

    [Fact]
    public void TheMaskerMasksKnownValuesIgnoringCaseButNotShortOnes()
    {
        var masker = new Masker(["abc", "LongSecretValue"]);
        masker.Add("nonce-1234");

        Assert.Equal("x *** y abc *** password=***", masker.Mask("x longsecretVALUE y abc NONCE-1234 password=hunter2"));
        Assert.Equal(
            ["secret-of-the-key", "a-saved-token", "TEST-ACCOUNT"],
            Masker.EnvSecrets(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TRADESMART_SECRET_KEY"] = "secret-of-the-key",
                ["TRADESMART_ACCESS_TOKEN"] = "a-saved-token",
                ["TRADESMART_LIVE_ORDER_ACCOUNT"] = "TEST-ACCOUNT",
                ["PATH"] = "/usr/bin",
            }));
    }

    [Fact]
    public void RepliesAreAsciiOnlyJson()
    {
        string json = DriverProtocol.Json(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["text"] = "₹ 100 \"q\" \\ \n\u0001\ud800",
            ["number"] = new JsonNumber("-1.5e3"),
            ["decimal"] = 101.10m,
            ["long"] = 9007199254740993L,
            ["list"] = new object?[] { true, false, null },
        });

        Assert.Equal(
            "{\"text\":\"\\u20b9 100 \\\"q\\\" \\\\ \\n\\u0001\\ud800\",\"number\":-1.5e3,\"decimal\":101.10,"
            + "\"long\":9007199254740993,\"list\":[true,false,null]}",
            json);
    }

    [Fact]
    public void TheCallTableHoldsTheElevenWritesAndTheProtocolsReads()
    {
        Assert.Equal(
            ["place_order", "place_sliced_order", "modify_order", "cancel_order", "exit_order", "place_gtt", "modify_gtt",
             "cancel_gtt", "place_oco", "modify_oco", "cancel_oco"],
            Driver.Writes);
        Assert.Equal(
            ["profile", "margins", "positions", "holdings", "orders", "order_history", "trades", "order_margin",
             "pending_gtts", "triggered_gtts", "gtt_alert_types", "search_instruments", "quote", "security_info",
             "option_chain", "historical_data", "daily_history", "instruments", "download_instruments", "request"],
            Driver.Methods.Except(Driver.Writes));
    }

    /// <summary>
    /// Every generated model's properties take their contract names (<c>specifications/models.json</c>) in a result, so
    /// a read's result is what the other SDKs' drivers write.
    /// </summary>
    [Fact]
    public void EveryModelPropertyTakesItsContractName()
    {
        string path = Path.Combine(Support.RepoPaths.SdkRoot, "..", "specifications", "models.json");
        IReadOnlyDictionary<string, object?> models = Obj(JsonReader.Parse(File.ReadAllText(path)));
        var byName = List(models["models"])
            .Select(Obj)
            .ToDictionary(model => Assert.IsType<string>(model["name"]), StringComparer.Ordinal);

        // A model's fields: those of the model it extends, then its own.
        IEnumerable<string> FieldsOf(IReadOnlyDictionary<string, object?> model) =>
            (model["extends"] is string parent ? FieldsOf(byName[parent]) : [])
                .Concat(List(model["fields"]).Select(field => Assert.IsType<string>(Obj(field)["name"])));

        int checkedModels = 0;
        foreach ((string name, IReadOnlyDictionary<string, object?> model) in byName)
        {
            Type? type = typeof(TradeSmart).Assembly.GetType("TradeSmartOnline.Sdk.Models." + name);
            if (type is null)
            {
                continue; // a model generated into another namespace (Greeks, analytics): not a driver result
            }

            IEnumerable<string> fields = FieldsOf(model).Distinct(StringComparer.Ordinal);
            IEnumerable<string> properties = type
                .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(property => property.SetMethod is not null) // as the encoder reads them: init properties only
                .Select(property => DriverProtocol.ContractName(property.Name))
                .Where(contract => contract is not ("raw" or "extra"));
            Assert.Equal(fields.Order(StringComparer.Ordinal), properties.Order(StringComparer.Ordinal));
            checkedModels++;
        }

        Assert.True(checkedModels > 20, "models checked: " + checkedModels);
    }

    [Fact]
    public void TheFallbackReplyIsNeverASuccess()
    {
        Assert.Equal(
            "OrderStatusUnknownError", Obj(Obj(DriverProtocol.FallbackReply(4, write: true))["error"])["type"]);
        Assert.Equal("NetworkError", Obj(Obj(DriverProtocol.FallbackReply(4, write: false))["error"])["type"]);
        Assert.Equal(Encoding.ASCII.GetByteCount(DriverProtocol.FallbackReply(4, true)), DriverProtocol.FallbackReply(4, true).Length);
    }

    /// <summary>Answers UserDetails with a body the SDK reads but that is one level too deep once put in a reply.</summary>
    private sealed class TooDeepToReply(ITransport inner) : ITransport
    {
        public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
        {
            RawResponse real = inner.Send(request, options, cancellationToken);
            if (!request.Uri.AbsolutePath.EndsWith("/UserDetails", StringComparison.Ordinal))
            {
                return real;
            }

            // The top object and 511 arrays: 512 levels, as deep as the SDK's reader goes; the reply adds one.
            string body = "{\"stat\":\"Ok\",\"deep\":" + new string('[', DriverProtocol.MaxDepth - 1) + "0"
                + new string(']', DriverProtocol.MaxDepth - 1) + "}";
            return new RawResponse(200, new Dictionary<string, IReadOnlyList<string>>(), body);
        }

        public Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void AReplyThatCannotBeWrittenIsTheFallbackWithOneMaskedLogLineAndTheDriverGoesOn()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, around: inner => new TooDeepToReply(inner));

        Outcome outcome = Serve(
            client, Line(5, "request", "{\"endpoint\":\"UserDetails\",\"payload\":{},\"state_changing\":false}") + Line(6, "orders"));

        Assert.Equal(Driver.Ok, outcome.Status);
        Assert.Equal(DriverProtocol.FallbackReply(5, write: false), outcome.Lines[1]);
        Assert.IsAssignableFrom<IReadOnlyList<object?>>(outcome.Replies[1]["result"]);
        Assert.Contains("driver: request: the reply could not be written: ArgumentException", outcome.Stderr, StringComparison.Ordinal);
    }
}

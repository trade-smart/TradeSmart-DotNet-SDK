using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Testing;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Testing;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The offline broker's REST half (contract §16, every row except the stream rows): real clients talk to
/// <see cref="OfflineBroker"/> over its loopback HTTP server (127.0.0.1, a free port). Nothing leaves the machine.
/// </summary>
public sealed class OfflineBrokerRestTests : IDisposable
{
    private const string Option = "NIFTY27NOV26C24000";
    private static readonly TimeSpan Ist = new(5, 30, 0);

    private readonly List<IDisposable> _open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            _open[i].Dispose();
        }
    }

    private OfflineBroker Broker(string? clientId = null)
    {
        OfflineBroker broker = clientId is null ? new OfflineBroker() : new OfflineBroker(clientId);
        _open.Add(broker);
        return broker;
    }

    private TradeSmart Client(OfflineBroker broker, ClientConfig? config = null)
    {
        TradeSmart client = broker.Client(config);
        _open.Add(client);
        return client;
    }

    private static ClientConfig NoRetries => new() { MaxRetries = 0 };

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string key, object? value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static void AddNifty(OfflineBroker broker)
    {
        broker.AddInstrument(new Instrument("NFO", "2003", Option)
        {
            LotSize = 75,
            TickSize = "0.05",
            InstrumentType = "OPTIDX",
            Expiry = new DateOnly(2026, 11, 27),
            Strike = 24000,
            OptionType = "CE",
            Underlying = "NIFTY",
            Extra = Map(("frzqty", 1801)),
        });
        broker.AddInstrument(new Instrument("NFO", "2004", "NIFTY27NOV26C23900")
        {
            LotSize = 75,
            InstrumentType = "OPTIDX",
            Expiry = new DateOnly(2026, 11, 27),
            Strike = "23900",
            OptionType = "CE",
            Underlying = "NIFTY",
        });
        broker.AddInstrument(new Instrument("NFO", "2005", "NIFTY27NOV26P24000")
        {
            LotSize = 75,
            InstrumentType = "OPTIDX",
            Expiry = new DateOnly(2026, 11, 27),
            Strike = 24000m,
            OptionType = "PE",
            Underlying = "NIFTY",
        });
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
    }

    private static PlaceOrderParams LimitBuy => new()
    {
        Exchange = "NFO",
        Tradingsymbol = Option,
        Quantity = 75,
        TransactionType = "B",
        Product = "M",
        OrderType = "LMT",
        Price = "101.50",
    };

    private static ModifyOrderParams Modify => new()
    {
        Exchange = "NFO",
        Tradingsymbol = Option,
        Quantity = 150,
        Price = "102.00",
        OrderType = "LMT",
        Product = "M",
    };

    private static PlaceGttParams Gtt => new()
    {
        Exchange = "NSE",
        Tradingsymbol = "SBIN-EQ",
        AlertType = "LTP_B_O",
        TriggerValue = "800",
        AlertValidity = "GTT",
        Tag = "Buy SBIN below 800",
        TransactionType = "B",
        OrderType = "LMT",
        Product = "C",
        Validity = "DAY",
        Quantity = 1,
        Price = "800",
    };

    private static ModifyGttParams ModifyGtt => new()
    {
        Exchange = "NSE",
        Tradingsymbol = "SBIN-EQ",
        AlertType = "LTP_B_O",
        TriggerValue = "790",
        AlertValidity = "GTT",
        Tag = "Buy SBIN below 800",
        TransactionType = "B",
        OrderType = "LMT",
        Product = "C",
        Validity = "DAY",
        Quantity = 1,
        Price = "790",
    };

    private static OcoLeg Leg(string trigger, string price) => new() { TriggerValue = trigger, Price = price };

    private static PlaceOcoParams Oco => new()
    {
        Exchange = "NSE",
        Tradingsymbol = "SBIN-EQ",
        TransactionType = "B",
        Product = "C",
        Quantity = 1,
        StopLoss = Leg("820", "822"),
        Target = Leg("760", "758"),
    };

    private static ModifyOcoParams ModifyOco(string stopTrigger, string targetTrigger) => new()
    {
        Exchange = "NSE",
        Tradingsymbol = "SBIN-EQ",
        TransactionType = "B",
        Product = "C",
        Quantity = 1,
        Validity = "DAY",
        AlertValidity = "GTT",
        StopLoss = Leg(stopTrigger, "832"),
        Target = Leg(targetTrigger, "748"),
    };

    private static RequestParams Read(Expect expect = Expect.Object) => new() { StateChanging = false, Expect = expect };

    private static RequestParams Write => new() { StateChanging = true };

    /// <summary>The <c>emsg</c> of the <see cref="ApiException"/> the call throws.</summary>
    private static string? Emsg(Action call) => Assert.ThrowsAny<ApiException>(call).Emsg;

    private static string[] Endpoints(OfflineBroker broker) => [.. broker.Requests.Select(r => r.Endpoint)];

    /// <summary>The raw reply of <paramref name="endpoint"/>, whatever its <c>stat</c>.</summary>
    private static IReadOnlyDictionary<string, object?> Wire(
        TradeSmart client, string endpoint, IReadOnlyDictionary<string, object?> payload, RequestParams parameters)
    {
        try
        {
            return Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(client.Request(endpoint, payload, parameters, cancellationToken: Ct));
        }
        catch (ApiException e)
        {
            return Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(e.Raw);
        }
    }

    private static string Plain(decimal? value) =>
        value is null ? "" : (value.Value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ login

    [Fact]
    public void TheClientIsLoggedInForTwentyFourHoursNotTheSixAmExpiry()
    {
        TradeSmart client = Client(Broker());

        AccessToken token = Assert.IsType<AccessToken>(client.AccessToken);
        double hours = (token.ExpiresAt - DateTimeOffset.UtcNow).TotalHours;
        Assert.InRange(hours, 23.9, 24.0);
        Assert.StartsWith("http://127.0.0.1:", client.Config.BaseUrl, StringComparison.Ordinal);
        Assert.Equal("Ok", client.Profile(cancellationToken: Ct).Stat);
    }

    [Fact]
    public void GenerateSessionAnswersASyntheticTokenWithTheSixAmIstExpiry()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        Assert.StartsWith(client.Config.AuthorizeUrl + "?", client.LoginUrl(), StringComparison.Ordinal);
        AccessToken token = client.GenerateSession("offline-auth-code", cancellationToken: Ct);

        Assert.StartsWith("offline-token-", token.Value.Reveal(), StringComparison.Ordinal);
        Assert.Equal("OFFLINE01", token.UserId);
        DateTimeOffset expires = token.ExpiresAt.ToOffset(Ist);
        Assert.Equal(6, expires.Hour);
        Assert.Equal(0, expires.Minute);
        Assert.True(expires > DateTimeOffset.UtcNow);
        Assert.True(expires - DateTimeOffset.UtcNow <= TimeSpan.FromHours(24));
        OfflineRequest recorded = broker.Requests[^1];
        Assert.Equal("GenAcsTok", recorded.Endpoint);
        Assert.Equal("***", recorded.Payload["checksum"]);
        Assert.DoesNotContain(recorded.Payload.Values, v => v is string s && s.Contains("offline-auth-code", StringComparison.Ordinal));
    }

    [Fact]
    public void TheClientIdIsConfigurable()
    {
        OfflineBroker broker = Broker("ASHA01");

        Assert.Equal("ASHA01", broker.ClientId);
        Assert.Equal("ASHA01", Client(broker).ClientId);
        Assert.Equal("OfflineBroker(clientId=ASHA01)", broker.ToString());
        Assert.Throws<ArgumentException>(() => new OfflineBroker(""));
    }

    [Fact]
    public async Task TheAsyncMethodsReachTheSameBroker()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        string id = await client.PlaceOrderAsync(LimitBuy, Ct);

        Assert.Equal(id, Assert.Single(broker.Orders).Id);
        Assert.Single(await client.OrdersAsync(Ct));
        broker.FailNext("PlaceOrder", Drills.TimeoutAfterSend());
        await Assert.ThrowsAsync<OrderStatusUnknownException>(
            () => client.PlaceOrderAsync(LimitBuy, Ct));
        Assert.Equal(2, broker.Orders.Count);
    }

    // ------------------------------------------------------------------ account

    [Fact]
    public void ProfileMarginsHoldingsAndPositionsReturnWhatTheTestSet()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.SetUser(Map(("uname", "Asha")));
        broker.SetFunds(Map(("cash", "100000.00"), ("payin", 5)));
        broker.SetHoldings([
            Map(("exch_tsym", new List<object?> { Map(("exch", "NSE"), ("tsym", "SBIN-EQ"), ("token", "3045")) }),
                ("holdqty", "10"), ("btst", true), ("custom", new Dictionary<string, string> { ["k"] = "v" }), ("big", new System.Numerics.BigInteger(7))),
        ]);
        broker.SetPositions([Map(("exch", "NSE"), ("tsym", "SBIN-EQ"), ("prd", "C"), ("netqty", "10"), ("netavgprc", "800"))]);

        Assert.Equal("OFFLINE01", client.Profile(cancellationToken: Ct).UserId);
        Assert.Equal("Asha", client.Profile(cancellationToken: Ct).Uname);
        Assert.Equal(100000m, client.Margins(cancellationToken: Ct).Cash);
        Assert.Equal(10L, Assert.Single(client.Holdings(cancellationToken: Ct)).Holdqty);
        Position position = Assert.Single(client.Positions(cancellationToken: Ct));
        Assert.Equal(10L, position.NetQuantity);
        Assert.Equal(800m, position.Netavgprc);
    }

    [Fact]
    public void EmptyBooksAreEmptyLists()
    {
        TradeSmart client = Client(Broker());

        Assert.Empty(client.Orders(cancellationToken: Ct));
        Assert.Empty(client.Trades(cancellationToken: Ct));
        Assert.Empty(client.Positions(cancellationToken: Ct));
        Assert.Empty(client.Holdings(cancellationToken: Ct));
        Assert.Empty(client.OrderHistory("999", cancellationToken: Ct));
        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
        Assert.Empty(client.TriggeredGtts(cancellationToken: Ct));
    }

    [Fact]
    public void SetPositionsAcceptsProductNamesAndRefusesAnUnknownOne()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        broker.SetPositions([Map(("exch", "NSE"), ("tsym", "SBIN-EQ"), ("prd", "MIS"), ("netqty", -5), ("netavgprc", 790.5))]);

        Position row = Assert.Single(client.Positions(cancellationToken: Ct));
        Assert.Equal("I", row.Product?.Wire);
        Assert.Equal(-5L, row.NetQuantity);
        Assert.Equal(790.5m, row.Netavgprc);
        Assert.Contains("unknown product", Assert.Throws<ArgumentException>(
            () => broker.SetPositions([Map(("exch", "NSE"), ("tsym", "X"), ("prd", "NO"))])).Message, StringComparison.Ordinal);
        Assert.Contains("whole number", Assert.Throws<ArgumentException>(
            () => broker.SetPositions([Map(("exch", "NSE"), ("tsym", "X"), ("prd", "C"), ("netqty", "1.5"))])).Message,
            StringComparison.Ordinal);
        Assert.Contains("must be a number", Assert.Throws<ArgumentException>(
            () => broker.SetPositions([Map(("exch", "NSE"), ("tsym", "X"), ("prd", "C"), ("daybuyamt", "x"))])).Message,
            StringComparison.Ordinal);
        Assert.Single(client.Positions(cancellationToken: Ct));
    }

    [Fact]
    public void ACarriedPositionAddsTodaysFills()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        broker.SetPositions([
            Map(("exch", "NFO"), ("tsym", Option), ("prd", "NRML"), ("cfbuyqty", "75"), ("cfbuyamt", "7500")),
        ]);

        string id = client.PlaceOrder(LimitBuy with { TransactionType = "S" }, cancellationToken: Ct);
        broker.Fill(id, "110");

        Position row = Assert.Single(client.Positions(cancellationToken: Ct));
        Assert.Equal(0L, row.NetQuantity);
        Assert.Equal(750m, decimal.Parse(Assert.IsType<string>(row.Raw["rpnl"]), CultureInfo.InvariantCulture));
    }

    // ------------------------------------------------------------------ orders

    [Fact]
    public void ANewOrderIsOpenAndReadBackFromTheBookHistoryTradesAndPositions()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);

        string id = client.PlaceOrder(LimitBuy with { Tag = "my-tag", DisclosedQuantity = 0 }, cancellationToken: Ct);

        OfflineOrder order = Assert.Single(broker.Orders);
        Assert.Equal(id, order.Id);
        Assert.Matches(@"^\d{6}00000001$", id);
        Assert.Equal("OPEN", order.Status);
        Assert.Equal(101.5m, order.Price);
        Assert.Equal(Option, order.Payload["tsym"]);
        Assert.Equal("NFO", order.Exchange);
        Assert.Equal(Option, order.Symbol);
        Assert.Equal("B", order.Side);
        Assert.Equal(75L, order.Quantity);
        Assert.Equal("LMT", order.OrderType);
        Assert.Equal("M", order.Product);
        Assert.Null(order.TriggerPrice);
        Assert.Null(order.AveragePrice);
        Assert.Null(order.RejectReason);
        Assert.Equal(0L, order.FilledQuantity);
        Assert.Equal("OfflineOrder(id=" + id + ", status=OPEN)", order.ToString());
        Order row = Assert.Single(client.Orders(cancellationToken: Ct));
        Assert.Equal(id, row.OrderId);
        Assert.Equal("OPEN", row.Status?.Wire);
        Assert.Equal("my-tag", row.Tag);
        Assert.Equal(["OPEN", "PENDING"], client.OrderHistory(id, cancellationToken: Ct).Select(h => h.Status?.Wire));

        broker.Fill(id, "101.50");

        Trade trade = Assert.Single(client.Trades(cancellationToken: Ct));
        Assert.Equal(75L, trade.Flqty);
        Assert.Equal(101.5m, trade.Flprc);
        Assert.Equal(75L, Assert.Single(client.Positions(cancellationToken: Ct)).NetQuantity);
        Assert.Equal("COMPLETE", Assert.Single(client.Orders(cancellationToken: Ct)).Status?.Wire);
        Assert.Equal("COMPLETE", order.Status); // the order is live
        Assert.Equal("COMPLETE", order.History[0]["status"]);
    }

    [Fact]
    public void PartialFillsAccumulateToCompleteWithARunningAverage()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);

        broker.Fill(id, "100", 25);
        OfflineOrder order = broker.Orders[0];
        Assert.Equal("OPEN", order.Status);
        Assert.Equal(25L, order.FilledQuantity);
        broker.Fill(id, 102m, 50);

        Assert.Equal("COMPLETE", order.Status);
        Assert.Equal(101.33m, decimal.Round(order.AveragePrice!.Value, 2, MidpointRounding.AwayFromZero));
        Assert.Equal(["COMPLETE", "OPEN", "OPEN", "PENDING"], client.OrderHistory(id, cancellationToken: Ct).Select(h => h.Status?.Wire));
        Assert.Equal(2, client.Trades(cancellationToken: Ct).Count);
        Assert.Equal(75L, Assert.Single(client.Positions(cancellationToken: Ct)).NetQuantity);
        Assert.Equal(101.33m, Assert.Single(client.Orders(cancellationToken: Ct)).AveragePrice);
    }

    [Fact]
    public void ALiveOrderNeverShowsAStateNewerThanItsHistory()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        OfflineOrder order = broker.Orders[0];
        int placedRows = order.History.Count;
        var filler = new Thread(() =>
        {
            for (int i = 0; i < 75; i++)
            {
                broker.Fill(id, "100", 1);
            }
        })
        { IsBackground = true, Name = "test-filler" };

        filler.Start();
        while (filler.IsAlive)
        {
            long filled = order.FilledQuantity;
            IReadOnlyList<IReadOnlyDictionary<string, object?>> history = order.History;
            Assert.True(history.Count >= placedRows + (int)filled);
            Assert.Contains(history[0]["status"], new object?[] { "OPEN", "PENDING", "COMPLETE" });
        }

        Assert.True(filler.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal("COMPLETE", order.Status);
        Assert.Equal(placedRows + 75, order.History.Count);
    }

    [Fact]
    public void FillAcceptTriggerCancelAndRejectRefuseAWrongStateOrAmountAtOnce()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);

        Assert.Contains("fill quantity must be 1 to 75", Assert.Throws<ArgumentException>(() => broker.Fill(id, "100", 76)).Message,
            StringComparison.Ordinal);
        Assert.Contains("price must be a number", Assert.Throws<ArgumentException>(() => broker.Fill(id, "abc")).Message,
            StringComparison.Ordinal);
        Assert.Contains("price must be a number", Assert.Throws<ArgumentException>(() => broker.Fill(id, default)).Message,
            StringComparison.Ordinal);
        Assert.Contains("cannot accept order", Assert.Throws<InvalidOperationException>(() => broker.Accept(id)).Message,
            StringComparison.Ordinal);
        Assert.Contains("cannot trigger order", Assert.Throws<InvalidOperationException>(() => broker.Trigger(id)).Message,
            StringComparison.Ordinal);
        Assert.Contains("no order with id", Assert.Throws<ArgumentException>(() => broker.Cancel("nosuch")).Message,
            StringComparison.Ordinal);
        broker.Cancel(id);
        Assert.Contains("cannot reject order", Assert.Throws<InvalidOperationException>(() => broker.Reject(id, "late")).Message,
            StringComparison.Ordinal);
        Assert.Equal("CANCELED", broker.Orders[0].Status);
    }

    [Fact]
    public void PendingWaitsForAcceptAndAStopOrderWaitsForTrigger()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.DefaultPlace = "pending";

        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        Assert.Equal("PENDING", broker.Orders[0].Status);
        broker.Accept(id);
        Assert.Equal("OPEN", broker.Orders[0].Status);

        broker.DefaultPlace = "open";
        string stop = client.PlaceOrder(LimitBuy with { OrderType = "SL-LMT", TriggerPrice = "100" }, cancellationToken: Ct);
        Assert.Equal("TRIGGER_PENDING", broker.Orders[1].Status);
        Assert.Equal(100m, client.Orders(cancellationToken: Ct)[0].TriggerPrice);
        broker.Trigger(stop);
        Assert.Equal("OPEN", broker.Orders[1].Status);

        broker.DefaultPlace = "pending";
        string pendingStop = client.PlaceOrder(LimitBuy with { OrderType = "SL-MKT", TriggerPrice = "99", Price = null }, cancellationToken: Ct);
        broker.Accept(pendingStop);
        Assert.Equal("TRIGGER_PENDING", broker.Orders[2].Status);
        Assert.Null(broker.Orders[2].Price);
        Assert.Equal(99m, broker.Orders[2].TriggerPrice);
    }

    [Fact]
    public void DefaultPlaceRejectBooksRejectedWithTheRejectMessage()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        Assert.Equal("open", broker.DefaultPlace);
        Assert.Equal("RMS:Rejected by OfflineBroker", broker.DefaultRejectMessage);
        broker.DefaultPlace = "reject";
        broker.DefaultRejectMessage = "RMS:Margin Exceeds";

        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);

        Assert.Equal("REJECTED", broker.Orders[0].Status);
        Assert.Equal("RMS:Margin Exceeds", broker.Orders[0].RejectReason);
        Order row = Assert.Single(client.Orders(cancellationToken: Ct));
        Assert.Equal("REJECTED", row.Status?.Wire);
        Assert.Equal("RMS:Margin Exceeds", row.RejectReason);
        Assert.Equal(id, row.OrderId);
        Assert.Contains("'open', 'pending' or 'reject'",
            Assert.Throws<ArgumentException>(() => broker.DefaultPlace = "nosuch").Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => broker.DefaultRejectMessage = null!);
        Assert.Equal("reject", broker.DefaultPlace);
    }

    [Fact]
    public void TheTestCanRejectAnOpenOrder()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);

        broker.Reject(id, "Exchange said no");

        Assert.Equal("Exchange said no", client.Orders(cancellationToken: Ct)[0].RejectReason);
    }

    [Fact]
    public void ModifyChangesTheBookAndAClosedOrUnknownOrderIsRefused()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);

        Assert.Equal(id, client.ModifyOrder(id, Modify, cancellationToken: Ct));
        OfflineOrder order = broker.Orders[0];
        Assert.Equal(102m, order.Price);
        Assert.Equal(150L, order.Quantity);

        Assert.Equal(id, client.ModifyOrder(id, Modify with { OrderType = "SL-LMT", TriggerPrice = "101" }, cancellationToken: Ct));
        Assert.Equal("TRIGGER_PENDING", order.Status);
        Assert.Equal(101m, order.TriggerPrice);
        Assert.Equal(id, client.ModifyOrder(id, Modify with { OrderType = "MKT", Price = null }, cancellationToken: Ct));
        Assert.Equal("OPEN", order.Status);
        Assert.Null(order.Price);
        Assert.Null(order.TriggerPrice);

        broker.Cancel(id);
        OrderRejectedException closed = Assert.Throws<OrderRejectedException>(() => client.ModifyOrder(id, Modify, cancellationToken: Ct));
        Assert.Equal("order is not open to modify", closed.Emsg);
        Assert.Equal("Order not found to Modify", Emsg(() => client.ModifyOrder("nosuch", Modify, cancellationToken: Ct)));
    }

    [Fact]
    public void ModifyBelowTheFilledQuantityIsRefused()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        broker.Fill(id, "100", 50);

        Assert.Equal("quantity must be more than the filled quantity 50",
            Emsg(() => client.ModifyOrder(id, Modify with { Quantity = 50 }, cancellationToken: Ct)));
    }

    [Fact]
    public void CancelCancelsOnceAndTheSecondCancelAndAnUnknownOrderAreRefused()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);

        Assert.Equal(id, client.CancelOrder(id, cancellationToken: Ct));

        Assert.Equal("CANCELED", broker.Orders[0].Status);
        Assert.Equal("order is not open to cancel", Emsg(() => client.CancelOrder(id, cancellationToken: Ct)));
        Assert.Equal("Order not found to Cancel", Emsg(() => client.CancelOrder("nosuch", cancellationToken: Ct)));
        Assert.Equal(75L, client.Orders(cancellationToken: Ct)[0].Cancelqty);
    }

    [Fact]
    public void ExitCancelsACoverOrderAndRefusesTheOthersWithTheExactTexts()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string cover = client.PlaceOrder(LimitBuy with { Product = "H", BookLossPrice = "95.00" }, cancellationToken: Ct);

        Assert.Equal(cover, client.ExitOrder(cover, "H", cancellationToken: Ct));

        Assert.Equal("CANCELED", broker.Orders[0].Status);
        Assert.Equal(95m, client.Orders(cancellationToken: Ct)[0].BookLossPrice);
        Assert.Equal("order is not open to exit", Emsg(() => client.ExitOrder(cover, "H", cancellationToken: Ct)));
        string intraday = client.PlaceOrder(LimitBuy with { Product = "I" }, cancellationToken: Ct);
        Assert.Equal("order is not a cover or bracket order", Emsg(() => client.ExitOrder(intraday, "H", cancellationToken: Ct)));
        Assert.Equal("OPEN", broker.Orders[1].Status);
        Assert.Equal("Order not found to Exit", Emsg(() => client.ExitOrder("nosuch", "B", cancellationToken: Ct)));
    }

    [Fact]
    public void OrdersAndRequestsAreSnapshotListsOfLiveOrders()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        IReadOnlyList<OfflineOrder> first = broker.Orders;
        IReadOnlyList<OfflineRequest> requests = broker.Requests;

        client.PlaceOrder(LimitBuy with { Exchange = "NSE", Tradingsymbol = "NOSUCH-EQ" }, cancellationToken: Ct);

        Assert.Single(first);
        Assert.Single(requests);
        Assert.Equal(2, broker.Orders.Count);
        broker.Cancel(first[0].Id);
        Assert.Equal("CANCELED", first[0].Status);
        Assert.Throws<NotSupportedException>(() => ((IList<OfflineOrder>)first).Clear());
    }

    [Fact]
    public void ABadNumberInAnOrderIsAnInvalidInputRefusal()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        IReadOnlyDictionary<string, object?> reply = Wire(client, "PlaceOrder",
            Map(("exch", "NSE"), ("tsym", "SBIN-EQ"), ("qty", "1.5"), ("prctyp", "LMT"), ("prc", "1")), Write);

        Assert.Equal("Not_Ok", reply["stat"]);
        Assert.Equal("Invalid Input : qty must be a whole number", reply["emsg"]);
        Assert.Equal("Invalid Input : prc must be a number", Wire(client, "PlaceOrder",
            Map(("exch", "NSE"), ("tsym", "SBIN-EQ"), ("qty", "1"), ("prctyp", "LMT"), ("prc", "x")), Write)["emsg"]);
        Assert.Empty(broker.Orders);
    }

    [Fact]
    public void EveryChangeQueuesAnOrderUpdateAndAFillAPositionUpdateThatParse()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        var seen = new List<IReadOnlyDictionary<string, object?>>();
        broker.State.AddListener(seen.Add);
        broker.State.AddListener(_ => throw new InvalidOperationException("a failing listener never stops the others"));

        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        broker.Fill(id, "101.50", 25);
        broker.Cancel(id);

        Assert.Equal(["om", "om", "om", "pm", "om"], seen.Select(m => m["t"]));
        OrderUpdate om = Assert.IsType<OrderUpdate>(Reparse(seen[2]));
        Assert.Equal(id, om.OrderId);
        Assert.Equal(25L, om.FilledQuantity);
        PositionUpdate pm = Assert.IsType<PositionUpdate>(Reparse(seen[3]));
        Assert.Equal(25L, pm.NetQuantity);
        Assert.Equal("CANCELED", Assert.IsType<OrderUpdate>(Reparse(seen[4])).Status?.Wire);
    }

    /// <summary>A stream message as the stream would receive it: written as JSON, read back, parsed.</summary>
    private static StreamMessage Reparse(IReadOnlyDictionary<string, object?> message)
    {
        var parsed = (IReadOnlyDictionary<string, object?>)JsonReader.Parse(Replies.Json(message))!;
        return StreamMessages.Parse(parsed);
    }

    // ------------------------------------------------------------------ GTT

    [Fact]
    public void GttPlaceModifyAndCancelAnswerTheDocumentedWordsAndApplyToTheLists()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));

        Assert.Equal(["ATP", "LTP"], client.GttAlertTypes(cancellationToken: Ct));
        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
        string id = client.PlaceGtt(Gtt with { OrderType = "SL-LMT", TriggerPrice = "799" }, cancellationToken: Ct);
        Assert.Matches(@"^\d{6}00000001$", id);
        Gtt pending = Assert.Single(client.PendingGtts(cancellationToken: Ct));
        Assert.Equal(id, pending.AlertId);
        Assert.Equal(1L, pending.Quantity);
        Assert.Equal("Buy SBIN below 800", pending.Tag);
        Assert.Equal(799m, pending.TriggerPrice);
        Assert.Equal("3045", pending.Token);
        Assert.False(pending.IsOco);

        Assert.Equal(id, client.ModifyGtt(id, ModifyGtt, cancellationToken: Ct));
        Assert.Equal(790m, Assert.Single(client.PendingGtts(cancellationToken: Ct)).TriggerValue);
        Assert.Equal(id, client.CancelGtt(id, cancellationToken: Ct));
        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
        Assert.Equal("Not_Ok", Wire(client, "CancelGTTOrder", Map(("al_id", "nosuch")), Write)["stat"]);
    }

    [Fact]
    public void AnUnknownAlertIdAndAnAiTChangeAreRefusedWithTheExactTexts()
    {
        TradeSmart client = Client(Broker());

        Assert.Equal("GTT not found to Cancel", Emsg(() => client.CancelGtt("nosuch", cancellationToken: Ct)));
        Assert.Equal("GTT not found to Modify", Emsg(() => client.ModifyGtt("nosuch", ModifyGtt, cancellationToken: Ct)));
        string id = client.PlaceGtt(Gtt, cancellationToken: Ct);
        Assert.Equal("ai_t cannot be modified", Emsg(() => client.ModifyGtt(id, ModifyGtt with { AlertType = "LTP_A_O" }, cancellationToken: Ct)));
    }

    [Fact]
    public void TheGttCancelWordIsTheTestEnvironmentsOiDeleted()
    {
        TradeSmart client = Client(Broker());
        string id = client.PlaceGtt(Gtt, cancellationToken: Ct);

        IReadOnlyDictionary<string, object?> reply = Wire(client, "CancelGTTOrder", Map(("al_id", id)), Write);

        Assert.Equal("OI deleted", reply["stat"]);
        Assert.Equal(id, reply["al_id"]);
        Assert.True(reply.ContainsKey("request_time"));
    }

    [Fact]
    public void TriggerGttPlacesAnOrderWithAddOrdIdAndListsTheGttAsTriggered()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceGtt(Gtt, cancellationToken: Ct);

        string orderId = broker.TriggerGtt(id);

        OfflineOrder order = Assert.Single(broker.Orders);
        Assert.Equal(orderId, order.Id);
        Assert.Equal(id, order.Payload["add_ord_id"]);
        Assert.Equal(id, client.Orders(cancellationToken: Ct)[0].Raw["add_ord_id"]);
        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
        TriggeredGtt triggered = Assert.Single(client.TriggeredGtts(cancellationToken: Ct));
        Assert.Equal(id, triggered.AlertId);
        Assert.NotNull(triggered.Norentm);
        Assert.Equal("0", triggered.SmsFlag);
        Assert.False(triggered.IsOco);
        Assert.Null(triggered.StopLoss);
        Assert.Null(triggered.Target);
        Assert.Equal("GTT not found to Cancel", Emsg(() => client.CancelGtt(id, cancellationToken: Ct)));
        Assert.Contains("no pending GTT", Assert.Throws<ArgumentException>(() => broker.TriggerGtt(id)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void MissingOrNonNumericGttFieldsAreAnInvalidInputRefusal()
    {
        TradeSmart client = Client(Broker());

        string? missing = Wire(client, "ModifyGTTOrder", Map(("al_id", "1")), Write)["emsg"] as string;
        IReadOnlyDictionary<string, object?> body = GttBody("LTP_B_O");
        ((Dictionary<string, object?>)body)["d"] = "high";

        Assert.StartsWith("Invalid Input : exch, tsym, ai_t", missing, StringComparison.Ordinal);
        Assert.Equal("Invalid Input : d must be a number", Wire(client, "PlaceGTTOrder", body, Write)["emsg"]);
    }

    private static Dictionary<string, object?> GttBody(string alertType) => Map(
        ("exch", "NSE"), ("tsym", "SBIN-EQ"), ("ai_t", alertType), ("d", "800"), ("validity", "GTT"), ("remarks", "x"),
        ("trantype", "B"), ("prctyp", "LMT"), ("prd", "C"), ("ret", "DAY"), ("qty", "1"), ("prc", "800"));

    [Fact]
    public void AnOcoAlertTypeOnTheGttPathIsAnInvalidInputRefusal()
    {
        TradeSmart client = Client(Broker());
        const string Refusal = "Invalid Input : ai_t must not be an OCO alert type; use PlaceOCOOrder";

        foreach (string type in (string[])["LMT_BOS_O", "LMT_SOB_O"])
        {
            IReadOnlyDictionary<string, object?> reply = Wire(client, "PlaceGTTOrder", GttBody(type), Write);
            Assert.Equal("Not_Ok", reply["stat"]);
            Assert.Equal(Refusal, reply["emsg"]);
        }

        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
        string id = client.PlaceGtt(Gtt, cancellationToken: Ct);
        Dictionary<string, object?> body = GttBody("LMT_BOS_O");
        body["al_id"] = id;
        Assert.Equal(Refusal, Wire(client, "ModifyGTTOrder", body, Write)["emsg"]);
        Assert.False(Assert.Single(client.PendingGtts(cancellationToken: Ct)).IsOco);
    }

    // ------------------------------------------------------------------ OCO

    [Fact]
    public void PlaceListsOneOcoRowReadBackThroughItsSidesAndModifyMovesTheTriggers()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));

        string id = client.PlaceOco(Oco, cancellationToken: Ct);

        Assert.Matches(@"^\d{6}00000001$", id);
        Gtt row = Assert.Single(client.PendingGtts(cancellationToken: Ct));
        Assert.True(row.IsOco);
        OcoSide stop = Assert.IsType<OcoSide>(row.StopLoss);
        OcoSide target = Assert.IsType<OcoSide>(row.Target);
        Assert.Equal(820m, stop.TriggerValue);
        Assert.Equal(822m, stop.Leg.Price);
        Assert.Equal(760m, target.TriggerValue);
        Assert.Equal(758m, target.Leg.Price);

        Assert.Equal(id, client.ModifyOco(id, ModifyOco("830", "750"), cancellationToken: Ct));

        Gtt moved = Assert.Single(client.PendingGtts(cancellationToken: Ct));
        Assert.Equal(830m, moved.StopLoss?.TriggerValue);
        Assert.Equal(750m, moved.Target?.TriggerValue);
        Assert.Equal(row.Raw["norentm"], moved.Raw["norentm"]);
    }

    [Fact]
    public void TheOcoWordsAreOiCreatedOiReplacedAndOiDeleted()
    {
        TradeSmart client = Client(Broker());

        IReadOnlyDictionary<string, object?> placed = Wire(client, "PlaceOCOOrder", OcoBody("LMT_BOS_O"), Write);
        Assert.Equal("OI created", placed["stat"]);
        Assert.True(placed.ContainsKey("request_time"));
        object? id = placed["al_id"];
        Dictionary<string, object?> body = OcoBody("LMT_BOS_O");
        body["al_id"] = id;

        Assert.Equal("OI replaced", Wire(client, "ModifyOCOOrder", body, Write)["stat"]);
        IReadOnlyDictionary<string, object?> cancelled = Wire(client, "CancelOCOOrder", Map(("al_id", id)), Write);
        Assert.Equal("OI deleted", cancelled["stat"]);
        Assert.Equal(id, cancelled["al_id"]);
    }

    [Fact]
    public void ACancelledOcoLeavesThePendingListAndIsCancelledInTheTriggeredList()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
        string id = client.PlaceOco(Oco, cancellationToken: Ct);

        Assert.Equal(id, client.CancelOco(id, cancellationToken: Ct));

        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
        TriggeredGtt gone = Assert.Single(client.TriggeredGtts(cancellationToken: Ct));
        Assert.Equal(id, gone.AlertId);
        Assert.Equal("CANCELLED", gone.Stat);
        Assert.True(gone.IsOco);
        Assert.Equal(820m, gone.StopLoss?.TriggerValue);
        Assert.Equal(760m, gone.Target?.TriggerValue);
        Assert.Equal(758m, gone.Target?.Leg.Price);
        Assert.Throws<OrderRejectedException>(() => client.ModifyOco(id, ModifyOco("830", "750"), cancellationToken: Ct));
        Assert.Throws<OrderRejectedException>(() => client.CancelOco(id, cancellationToken: Ct));
        Assert.Throws<OrderRejectedException>(() => client.CancelOco("nosuch", cancellationToken: Ct));
        IReadOnlyDictionary<string, object?> invalid = Wire(client, "CancelOCOOrder", Map(("al_id", "nosuch")), Write);
        Assert.Equal("Invalid Oi", invalid["stat"]);
        Assert.Equal("nosuch", invalid["al_id"]);
        Assert.False(invalid.ContainsKey("emsg"));
    }

    [Fact]
    public void TriggerGttOnAnOcoAlertSaysOcoAlertsAreNeverTriggered()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOco(Oco, cancellationToken: Ct);

        string message = Assert.Throws<InvalidOperationException>(() => broker.TriggerGtt(id)).Message;

        Assert.Contains("OCO", message, StringComparison.Ordinal);
        Assert.Contains("never triggered", message, StringComparison.Ordinal);
        Assert.Single(client.PendingGtts(cancellationToken: Ct));
        Assert.Empty(broker.Orders);
    }

    [Fact]
    public void AGttCallOnAnOcoIdIsNotFoundAndAnOcoModifyOfAGttIdIsInvalidOi()
    {
        TradeSmart client = Client(Broker());
        string ocoId = client.PlaceOco(Oco, cancellationToken: Ct);

        Assert.Equal("GTT not found to Cancel", Emsg(() => client.CancelGtt(ocoId, cancellationToken: Ct)));
        Assert.Equal("GTT not found to Modify", Emsg(() => client.ModifyGtt(ocoId, ModifyGtt, cancellationToken: Ct)));
        string gttId = client.PlaceGtt(Gtt, cancellationToken: Ct);
        Dictionary<string, object?> body = OcoBody("LMT_BOS_O");
        body["al_id"] = gttId;
        Assert.Equal("Invalid Oi", Wire(client, "ModifyOCOOrder", body, Write)["stat"]);
        Assert.Equal("Invalid Oi", Wire(client, "CancelOCOOrder", Map(("al_id", gttId)), Write)["stat"]);
        Assert.Equal([ocoId, gttId], client.PendingGtts(cancellationToken: Ct).Select(g => g.AlertId));
    }

    [Fact]
    public void AnOcoRefusalNamesTheProblemAsTheReferenceBrokerDoes()
    {
        TradeSmart client = Client(Broker());

        Assert.Equal("Invalid Input : ai_t must be one of LMT_BOS_O, LMT_SOB_O",
            Wire(client, "PlaceOCOOrder", OcoBody("LTP_B_O"), Write)["emsg"]);
        Dictionary<string, object?> blank = OcoBody("LMT_BOS_O");
        blank["tsym"] = "";
        blank["exch"] = "";
        Assert.Equal("Invalid Input : exch, tsym required", Wire(client, "PlaceOCOOrder", blank, Write)["emsg"]);
        const string NoTriggers = "Invalid Input : oivariable required: one trigger each for x and y";
        foreach (object? triggers in (object?[])[
            new List<object?> { Map(("var_name", "x"), ("d", "820")) },
            "x",
            new List<object?> { "x", "y" },
            new List<object?> { Map(("var_name", "x"), ("d", "820")), Map(("var_name", "x"), ("d", "760")) },
            new List<object?> { Map(("var_name", "x"), ("d", "820")), Map(("var_name", "y"), ("d", "")) },
        ])
        {
            Dictionary<string, object?> body = OcoBody("LMT_BOS_O");
            body["oivariable"] = triggers;
            Assert.Equal(NoTriggers, Wire(client, "PlaceOCOOrder", body, Write)["emsg"]);
        }

        Dictionary<string, object?> noLeg = OcoBody("LMT_BOS_O");
        noLeg["place_order_params"] = "x";
        Assert.Equal("Invalid Input : place_order_params required", Wire(client, "PlaceOCOOrder", noLeg, Write)["emsg"]);
        Dictionary<string, object?> legGap = OcoBody("LMT_BOS_O");
        Dictionary<string, object?> second = OcoLegBody("758");
        second["ret"] = "";
        second["qty"] = "";
        legGap["place_order_params_leg2"] = second;
        Assert.Equal("Invalid Input : place_order_params_leg2: ret, qty required",
            Wire(client, "PlaceOCOOrder", legGap, Write)["emsg"]);
        Dictionary<string, object?> badPrice = OcoBody("LMT_BOS_O");
        Dictionary<string, object?> first = OcoLegBody("cheap");
        badPrice["place_order_params"] = first;
        Assert.Equal("Invalid Input : prc must be a number", Wire(client, "PlaceOCOOrder", badPrice, Write)["emsg"]);
        Assert.Empty(client.PendingGtts(cancellationToken: Ct));
    }

    [Fact]
    public void TheOcoRowsCarryTheObservedShape()
    {
        TradeSmart client = Client(Broker());
        Dictionary<string, object?> body = OcoBody("LMT_BOS_O");
        Dictionary<string, object?> second = OcoLegBody("758");
        second["prctyp"] = "SL-LMT";
        second["trgprc"] = "759";
        body["place_order_params_leg2"] = second;
        Wire(client, "PlaceOCOOrder", body, Write);

        var rows = (IReadOnlyList<object?>)client.Request("GetPendingGTTOrder", Map(), Read(Expect.List), cancellationToken: Ct)!;

        var row = (IReadOnlyDictionary<string, object?>)rows[0]!;
        Assert.Matches(@"^\d\d:\d\d:\d\d \d\d-\d\d-\d{4}$", (string)row["norentm"]!);
        Assert.Equal(row["norentm"], row["upd_tm"]);
        Assert.False(((IReadOnlyDictionary<string, object?>)row["place_order_params"]!).ContainsKey("trgprc"));
        Assert.Equal("759.00", ((IReadOnlyDictionary<string, object?>)row["place_order_params_leg2"]!)["trgprc"]);
        Assert.Equal("", row["remarks"]);
        Assert.Equal("820.00", row["d"]);
        Assert.Equal("1", row["qty"]?.ToString());
        string json = Replies.Json(Replies.OcoRow(new Dictionary<string, object?> { ["ai_t"] = "LMT_BOS_O", ["place_order_params"] = Map(("qty", "2")) }, "X", null));
        Assert.Contains("\"qty\":2", json, StringComparison.Ordinal);
    }

    private static Dictionary<string, object?> OcoLegBody(string price) => Map(
        ("tsym", "SBIN-EQ"), ("exch", "NSE"), ("trantype", "B"), ("prctyp", "LMT"), ("prd", "C"), ("ret", "DAY"),
        ("actid", "OFFLINE01"), ("qty", "1"), ("prc", price), ("ordersource", "API"));

    private static Dictionary<string, object?> OcoBody(string alertType) => Map(
        ("tsym", "SBIN-EQ"), ("exch", "NSE"), ("validity", "GTT"), ("ai_t", alertType),
        ("oivariable", new List<object?> { Map(("var_name", "x"), ("d", "820")), Map(("var_name", "y"), ("d", "760")) }),
        ("place_order_params", OcoLegBody("822")), ("place_order_params_leg2", OcoLegBody("758")));

    // ------------------------------------------------------------------ market data

    [Fact]
    public void QuoteSearchSecurityInfoAndTheOptionChainComeFromTheAddedInstruments()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        broker.SetQuote("NFO", "2003", Map(("lastPrice", "101.50"), ("volume", 1000)));

        Quote quote = client.Quote("NFO", "2003", cancellationToken: Ct);
        Assert.Equal(101.5m, quote.LastPrice);
        Assert.Equal(1000m, quote.Volume);
        Assert.Equal(0m, quote.Open); // unset fields are 0
        Assert.Equal(Option, quote.Tradingsymbol);
        Assert.ThrowsAny<ApiException>(() => client.Quote("NSE", "424242", cancellationToken: Ct));

        Assert.Equal(["SBIN-EQ"], client.SearchInstruments("sbin", cancellationToken: Ct).Select(m => m.Tradingsymbol));
        Assert.Empty(client.SearchInstruments("NOSUCH", cancellationToken: Ct));

        SecurityInfo info = client.SecurityInfo("NFO", "2003", cancellationToken: Ct);
        Assert.Equal(Option, info.Tradingsymbol);
        Assert.Equal(1801L, info.Frzqty);
        Assert.Equal(400, Assert.ThrowsAny<ApiException>(() => client.SecurityInfo("NSE", "424242", cancellationToken: Ct)).HttpStatus);

        IReadOnlyList<OptionContract> chain = client.OptionChain("NFO", Option, 24000m, 1, cancellationToken: Ct);
        Assert.Equal(["23900CE", "24000CE", "24000PE"], chain.Select(c => Plain(c.StrikePrice) + c.OptionType));
        Assert.Empty(client.OptionChain("NFO", "NOSUCH", 24000m, 1, cancellationToken: Ct));
        Assert.DoesNotContain(client.OptionChain("NFO", Option, 99999m, 1, cancellationToken: Ct), c => c.StrikePrice > 24000m);
        Assert.Equal("Invalid Input : strprc and cnt must be numbers", Wire(client, "GetOptionChain",
            Map(("exch", "NFO"), ("tsym", Option), ("strprc", "x"), ("cnt", "1")), Read())["emsg"]);
    }

    [Fact]
    public void AnInstrumentAddedLaterReachesTheScriptMaster()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);

        IReadOnlyList<IReadOnlyDictionary<string, string>> rows = client.Instruments("NFO", cancellationToken: Ct);
        Assert.Contains(rows, r => r["TradingSymbol"] == Option);
        Assert.Equal("27-NOV-2026", rows.Single(r => r["TradingSymbol"] == Option)["Expiry"]);

        broker.AddInstrument(new Instrument("NFO", "9001", "BANKNIFTY-FUT") { InstrumentType = "FUTIDX", LotSize = 30 });
        Assert.Contains(client.Instruments("NFO", cancellationToken: Ct), r => r["TradingSymbol"] == "BANKNIFTY-FUT");
        broker.AddInstrument(new Instrument("BFO", "7001", "SENSEX27NOV26C80000")
        {
            Strike = 80000,
            OptionType = "CE",
            InstrumentType = "OPTIDX",
        });
        Assert.Equal("80000.00", client.Instruments("BFO", cancellationToken: Ct)[0]["Strike"]);
        Assert.Contains("tradesmart-offline-", client.Config.InstrumentsDir, StringComparison.Ordinal);
        broker.AddInstrument(new Instrument("XYZ", "1", "ODD, \"QUOTED\""));
        Assert.Contains("must be a number", Assert.Throws<ArgumentException>(
            () => broker.AddInstrument(new Instrument("NSE", "1", "X") { TickSize = "tick" })).Message, StringComparison.Ordinal);
        Assert.Contains("must be a number", Assert.Throws<ArgumentException>(
            () => broker.AddInstrument(new Instrument("NSE", "1", "X") { Strike = "high" })).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheScriptMasterServesOnlyKnownExchangesAndOtherPathsAreNotFound()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.AddInstrument(new Instrument("NSE", "1", "A,B \"C\""));

        Assert.Equal("A,B \"C\"", Assert.Single(await client.InstrumentsAsync("NSE", Ct))["TradingSymbol"]);
        using var http = new HttpClient();
        string root = client.Config.ScriptMasterBaseUrl;
        Assert.Equal(404, (int)(await http.GetAsync(root + "/XYZ_symbols.txt.zip", Ct)).StatusCode);
        Assert.Equal(404, (int)(await http.GetAsync(root + "/elsewhere", Ct)).StatusCode);
        Assert.Equal(404, (int)(await http.PostAsync(root + "/elsewhere", new StringContent("x"), Ct)).StatusCode);
        Assert.Equal(404, (int)(await http.GetAsync(root + "/_symbols.txt.zip", Ct)).StatusCode);
    }

    [Fact]
    public async Task TheServerAnswersAMalformedRequestWithAClientError()
    {
        OfflineBroker broker = Broker();
        int port = new Uri(Client(broker).Config.BaseUrl).Port;

        Assert.StartsWith("HTTP/1.1 400 ", await Raw(port, "GARBAGE\r\n\r\n"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 400 ", await Raw(port, "POST /x HTTP/1.1\r\nNoColon\r\n\r\n"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 400 ", await Raw(port, "POST /x HTTP/1.1\r\nContent-Length: x\r\n\r\n"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 411 ", await Raw(port, "POST /x HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n"),
            StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 413 ", await Raw(port, "POST /x HTTP/1.1\r\nContent-Length: 999999999\r\n\r\n"),
            StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 400 ", await Raw(port, "GET / HTTP/1.1\r\nX: " + new string('a', HttpServer.MaxHead) + "\r\n\r\n"),
            StringComparison.Ordinal);
        Assert.Equal("", await Raw(port, "GET / HTTP/1.1\r\n")); // the client stops mid-head: no answer
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public async Task AHandlerFailureIsHttp500AndTheServerKeepsServing()
    {
        int calls = 0;
        using var server = new HttpServer(
            request => Interlocked.Increment(ref calls) == 1
                ? throw new InvalidOperationException("a handler bug")
                : HttpReply.Of(200, "text/plain", "ok"u8.ToArray(), new KeyValuePair<string, string>("X-Test", "1")),
            "test-http");
        using var http = new HttpClient();

        Assert.Equal(500, (int)(await http.GetAsync(server.Origin + "/a", Ct)).StatusCode);
        HttpResponseMessage second = await http.GetAsync(server.Origin + "/b?q=1", Ct);
        Assert.Equal(200, (int)second.StatusCode);
        Assert.Equal("1", second.Headers.GetValues("X-Test").Single());
        server.Dispose();
        server.Dispose();
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(server.Origin + "/c", Ct));
    }

    /// <summary>Sends <paramref name="text"/> on a new connection and returns everything the server answers.</summary>
    private static async Task<string> Raw(int port, string text)
    {
        using var socket = new System.Net.Sockets.TcpClient();
        await socket.ConnectAsync(System.Net.IPAddress.Loopback, port, Ct);
        System.Net.Sockets.NetworkStream stream = socket.GetStream();
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(text), Ct);
        socket.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send);
        using var reader = new StreamReader(stream);
        try
        {
            return await reader.ReadToEndAsync(Ct);
        }
        catch (IOException)
        {
            return ""; // the server reset the connection
        }
    }

    [Fact]
    public void CandlesComeNewestFirstAndRangeFiltered()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        DateTimeOffset[] times =
        [
            new(2026, 11, 10, 3, 15, 0, TimeSpan.Zero),
            new(2026, 11, 10, 3, 16, 0, TimeSpan.Zero),
            new(2026, 11, 10, 3, 17, 0, TimeSpan.Zero),
        ];
        broker.SetCandles("NSE", "3045",
            [.. times.Select((t, i) => Map(("time", t), ("close", 100 + i), ("open", 99), ("high", 103), ("low", 98)))]);

        Assert.Equal(["102", "101", "100"], Closes(client, null, null));
        Assert.Equal(["102", "101"], Closes(client, times[1], times[2]));
        Assert.Empty(Closes(client, times[2].AddDays(10), null));
        Assert.Empty(client.HistoricalData("NSE", "999", cancellationToken: Ct));

        broker.SetCandles("NSE", "3045",
            [.. Enumerable.Range(0, 3).Select(i => Map(("time", new DateOnly(2026, 11, 3 + i)), ("close", 800 + i)))]);
        Assert.Equal(["802", "801", "800"], Daily(client, new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 5)));
        Assert.Equal(["802", "801"], Daily(client, new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 5)));
        Assert.Empty(Daily(client, new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 20)));
        Assert.Empty(client.DailyHistory("NSE", "NOSUCH-EQ", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 11), cancellationToken: Ct));
        broker.SetCandles("NSE", "3045", [Map(("time", new DateTime(2026, 11, 4, 4, 0, 0, DateTimeKind.Utc)), ("close", 5))]);
        Assert.Equal(["5"], Daily(client, new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 4)));
    }

    [Fact]
    public void CandlesWithoutATimeAreKeptLastAndBadBoundsAreRefused()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.SetCandles("NSE", "3045",
        [
            Map(("time", "no time"), ("close", "1")),
            Map(("time", "blank epoch"), ("ssboe", ""), ("close", "2")),
            Map(("time", new DateTimeOffset(2026, 11, 10, 3, 15, 0, TimeSpan.Zero)), ("close", "3")),
            Map(("close", "4")),
        ]);

        Assert.Equal(["3", "1", "2", "4"], TpCloses(client, Map()));
        Assert.Equal(["1", "2", "4"], TpCloses(client, Map(("st", "1"), ("et", "1"))));
        string? st = Emsg(() => client.Request("TPSeries", Map(("exch", "NSE"), ("token", "3045"), ("st", "today")), Read(), cancellationToken: Ct));
        Assert.StartsWith("Invalid Input : ", st, StringComparison.Ordinal);
        Assert.Contains("st and et", st, StringComparison.Ordinal);
        string? from = Emsg(() => client.Request("EODChartData", Map(("sym", "NSE:SBIN-EQ"), ("from", "x"), ("to", "1")), Read(), cancellationToken: Ct));
        Assert.StartsWith("Invalid Input : ", from, StringComparison.Ordinal);
        Assert.Contains("from and to", from, StringComparison.Ordinal);
        Assert.Empty((IReadOnlyList<object?>)client.Request("EODChartData", Map(("sym", "NSE")), Read(Expect.List), cancellationToken: Ct)!);
    }

    [Fact]
    public void QuoteAndCandleSettersRejectUnknownFieldsAndNonNumericValuesAtOnce()
    {
        OfflineBroker broker = Broker();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Assert.Contains("unknown quote field 'lastPrize'", Assert.Throws<ArgumentException>(
            () => broker.SetQuote("NSE", "3045", Map(("lastPrize", "1")))).Message, StringComparison.Ordinal);
        Assert.Contains("lastPrice must be a number", Assert.Throws<ArgumentException>(
            () => broker.SetQuote("NSE", "3045", Map(("lastPrice", "abc")))).Message, StringComparison.Ordinal);
        Assert.Contains("lastPrice must be a number", Assert.Throws<ArgumentException>(
            () => broker.SetQuote("NSE", "3045", Map(("lastPrice", double.NaN)))).Message, StringComparison.Ordinal);
        Assert.Contains("v must be a number", Assert.Throws<ArgumentException>(
            () => broker.SetQuote("NSE", "3045", Map(("v", "1e3x")))).Message, StringComparison.Ordinal);
        broker.SetQuote("NSE", "3045", Map(("lp", "1"), ("lut", 1700000000), ("bid", 99.5), ("ask", (PriceInput)"100"),
            ("bidQty", 10L), ("askQty", (short)5), ("open", 1.5f)));
        Assert.Contains("unknown candle field 'colse'", Assert.Throws<ArgumentException>(
            () => broker.SetCandles("NSE", "3045", [Map(("time", now), ("colse", 1))])).Message, StringComparison.Ordinal);
        Assert.Contains("close must be a number", Assert.Throws<ArgumentException>(
            () => broker.SetCandles("NSE", "3045", [Map(("time", now), ("close", "x"))])).Message, StringComparison.Ordinal);
        Assert.Contains("candle time must be", Assert.Throws<ArgumentException>(
            () => broker.SetCandles("NSE", "3045", [Map(("time", 12))])).Message, StringComparison.Ordinal);
        Assert.Contains("candle time must be", Assert.Throws<ArgumentException>(
            () => broker.SetCandles("NSE", "3045", [Map(("time", DateTime.Now))])).Message, StringComparison.Ordinal);

        TradeSmart client = Client(broker);
        Quote quote = client.Quote("NSE", "3045", cancellationToken: Ct);
        Assert.Equal("99.5", quote.Raw["bp1"]);
        Assert.Equal("1.5", quote.Raw["o"]);
        Assert.Equal("5", quote.Raw["sq1"]);
    }

    private static string[] Closes(TradeSmart client, DateTimeOffset? from, DateTimeOffset? to) =>
        [.. client.HistoricalData("NSE", "3045", new HistoricalDataParams
        {
            From = from is null ? null : (TimeInput)from.Value,
            To = to is null ? null : (TimeInput)to.Value,
        }, cancellationToken: Ct).Select(c => Plain(c.Intc))];

    private static string[] Daily(TradeSmart client, DateOnly from, DateOnly to) =>
        [.. client.DailyHistory("NSE", "SBIN-EQ", from, to, cancellationToken: Ct).Select(c => Plain(c.Intc))];

    private static string?[] TpCloses(TradeSmart client, Dictionary<string, object?> extra)
    {
        Dictionary<string, object?> payload = Map(("exch", "NSE"), ("token", "3045"));
        foreach ((string key, object? value) in extra)
        {
            payload[key] = value;
        }

        var rows = (IReadOnlyList<object?>)client.Request("TPSeries", payload, Read(Expect.List), cancellationToken: Ct)!;
        return [.. rows.Select(r => ((IReadOnlyDictionary<string, object?>)r!)["intc"] as string)];
    }

    // ------------------------------------------------------------------ not modelled

    [Fact]
    public void AnEndpointWithoutARouteAnswersNotOkWithAHintAndSetReplyWins()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        var margin = new OrderMarginParams
        {
            Exchange = "NFO",
            Tradingsymbol = Option,
            Quantity = 75,
            Price = "101.50",
            Product = "M",
            TransactionType = "B",
            OrderType = "LMT",
        };

        Assert.Equal("OfflineBroker does not model GetOrderMargin; set a reply with broker.SetReply(...)",
            Emsg(() => client.OrderMargin(margin, cancellationToken: Ct)));
        Assert.Contains("does not model PlaceMultiOrder", Assert.Throws<OrderRejectedException>(
            () => client.Request("PlaceMultiOrder", Map(("exch", "NSE")), Write, cancellationToken: Ct)).Emsg, StringComparison.Ordinal);
        Assert.Contains("does not model PlaceIceBergOrder", Emsg(() => client.Request("PlaceIceBergOrder", Map(), Write, cancellationToken: Ct)),
            StringComparison.Ordinal);

        broker.SetReply("PlaceMultiOrder", Map(("stat", "Ok"), ("values", new List<object?>()), ("n", 3), ("f", 1.5),
            ("d", 2.25m), ("b", true), ("z", null)));
        var reply = (IReadOnlyDictionary<string, object?>)client.Request("PlaceMultiOrder", Map(("exch", "NSE")), Write, cancellationToken: Ct)!;
        Assert.Equal("Ok", reply["stat"]);
        Assert.Empty((IReadOnlyList<object?>)reply["values"]!);
        Assert.Equal("3", reply["n"]?.ToString());
        Assert.Equal("1.5", reply["f"]?.ToString());
        Assert.Equal("2.25", reply["d"]?.ToString());
        Assert.Equal(true, reply["b"]);
        Assert.Null(reply["z"]);
        broker.SetReply("GetOrderMargin", JsonReader.Parse("{\"stat\":\"Ok\",\"cash\":\"1\",\"n\":1.25,\"l\":[true]}")!);
        Assert.Equal("Ok", client.OrderMargin(margin, cancellationToken: Ct).Stat);
        broker.SetReply("Limits", Map(("stat", "Ok"), ("cash", "7.00")));
        Assert.Equal(7m, client.Margins(cancellationToken: Ct).Cash);
        broker.SetReply("PositionBook", new List<object?> { Map(("stat", "Ok"), ("netqty", "3")) });
        Assert.Equal(3L, Assert.Single(client.Positions(cancellationToken: Ct)).NetQuantity);
        Assert.Throws<ArgumentException>(() => broker.SetReply("Limits", "text"));
        Assert.Throws<ArgumentException>(() => broker.SetReply("Limits", Map(("x", double.PositiveInfinity))));
        Assert.Throws<ArgumentException>(() => broker.SetReply("Limits", Map(("x", new object()))));
        Assert.Throws<ArgumentException>(() => broker.SetReply("Limits", new Dictionary<int, object> { [1] = "x" }));
    }

    [Fact]
    public async Task AFormBodyWithoutJDataIsAnInvalidInputRefusal()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        using var http = new HttpClient();

        foreach (string body in (string[])["x=1", "jData=%zz", "jData=[1]", "jData=%7B", "jData=%FF", "jData=%4", "ÿ"])
        {
            HttpResponseMessage response = await http.PostAsync(client.Config.BaseUrl + "/Limits",
                new ByteArrayContent(System.Text.Encoding.Latin1.GetBytes(body)), Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);
            Assert.Contains("Invalid Input : jData is not a JSON object", text, StringComparison.Ordinal);
        }

        Assert.All(broker.Requests, r => Assert.Empty(r.Payload));
        HttpResponseMessage placed = await http.PostAsync(client.Config.BaseUrl + "/PlaceOrder", new StringContent(
            "jData=" + Uri.EscapeDataString("{\"exch\":\"NSE\",\"tsym\":\"SBIN-EQ\",\"qty\":2,\"prctyp\":\"MKT\",\"trantype\":\"B\",\"prd\":\"C\"}")), Ct);
        Assert.Contains("\"stat\":\"Ok\"", await placed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(2L, Assert.Single(broker.Orders).Quantity);
        Assert.Equal("2", broker.Requests[^1].Payload["qty"]);
    }

    // ------------------------------------------------------------------ drills

    [Fact]
    public void RejectAnswersNotOkWithTheMessageOncePlacingNothing()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.Reject("RMS:Margin Exceeds"));

        Assert.Equal("RMS:Margin Exceeds", Assert.Throws<OrderRejectedException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct)).Emsg);

        Assert.Empty(broker.Orders);
        Assert.Equal(["PlaceOrder"], Endpoints(broker));
        client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        Assert.Single(broker.Orders);
        broker.FailNext("Limits", Drills.Reject(""));
        Assert.Equal("Rejected by OfflineBroker", Emsg(() => client.Margins(cancellationToken: Ct)));
    }

    [Fact]
    public void TimeoutAfterSendPlacesTheOrderButTheOutcomeIsUnknown()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.TimeoutAfterSend());

        Assert.Throws<OrderStatusUnknownException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct));

        OfflineOrder order = Assert.Single(broker.Orders);
        Assert.Equal("OPEN", order.Status);
        client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        Assert.Equal(["PlaceOrder", "PlaceOrder"], Endpoints(broker));
    }

    [Fact]
    public void ConnectErrorSendsNoReplyAndNothingIsRecordedOrApplied()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, NoRetries);
        broker.FailNext("Limits", Drills.ConnectError());
        broker.FailNext("PlaceOrder", Drills.ConnectError());

        Assert.Throws<NetworkException>(() => client.Margins(cancellationToken: Ct));
        Assert.Throws<OrderStatusUnknownException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct));

        Assert.Empty(broker.Orders);
        Assert.Empty(broker.Requests);
        client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        Assert.Single(broker.Orders);
    }

    [Fact]
    public void RateLimitIsHttp429WithRetryAfter()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.RateLimit(TimeSpan.FromSeconds(1.5)));

        RateLimitException limited = Assert.Throws<RateLimitException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct));

        Assert.Equal(429, limited.HttpStatus);
        Assert.Equal(TimeSpan.FromSeconds(2), limited.RetryAfter);
        Assert.Empty(broker.Orders);
        broker.FailNext("PlaceOrder", Drills.RateLimit());
        Assert.Null(Assert.Throws<RateLimitException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct)).RetryAfter);
    }

    [Fact]
    public void ServerErrorOnAReadIsAServerExceptionWithEitherBody()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, NoRetries);

        foreach (bool json in (bool[])[false, true])
        {
            broker.FailNext("Limits", Drills.ServerError(502, json));
            Assert.Equal(502, Assert.Throws<ServerException>(() => client.Margins(cancellationToken: Ct)).HttpStatus);
            Assert.Equal("Ok", client.Margins(cancellationToken: Ct).Stat);
        }
    }

    [Fact]
    public void ServerErrorOnAnOrderIsUnknownForAPageAndARejectionForAJsonBody()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("PlaceOrder", Drills.ServerError());

        Assert.Equal(503, Assert.Throws<OrderStatusUnknownException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct)).HttpStatus);
        broker.FailNext("PlaceOrder", Drills.ServerError(503, json: true));
        Assert.Throws<OrderRejectedException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct));

        Assert.Empty(broker.Orders);
        Assert.Equal(["PlaceOrder", "PlaceOrder"], Endpoints(broker));
    }

    [Fact]
    public void BadBodyIsAParseErrorOnAReadAndUnknownOnAnOrder()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, NoRetries);
        broker.FailNext("Limits", Drills.BadBody());
        Assert.Throws<ResponseParseException>(() => client.Margins(cancellationToken: Ct));
        broker.FailNext("PlaceOrder", Drills.BadBody());

        Assert.Throws<OrderStatusUnknownException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct));

        client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        Assert.Single(broker.Orders);
    }

    [Fact]
    public void SessionExpiredIsAnAuthenticationExceptionWithTheDocumentedText()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.FailNext("OrderBook", Drills.SessionExpired());

        Assert.Equal("Session Expired :  Invalid Session Key", Assert.Throws<AuthenticationException>(() => client.Orders(cancellationToken: Ct)).Emsg);
        Assert.Empty(client.Orders(cancellationToken: Ct));
    }

    [Fact]
    public void AReadDrillIsRetriedWithTheProductionCountAndNoRealWait()
    {
        foreach ((Drill drill, int calls) in ((Drill, int)[])[
            (Drills.RateLimit(TimeSpan.FromSeconds(5)), 2), (Drills.ServerError(), 2), (Drills.ConnectError(), 1),
            (Drills.TimeoutAfterSend(), 2)])
        {
            OfflineBroker broker = Broker();
            TradeSmart client = Client(broker);
            broker.FailNext("Limits", drill);
            var watch = System.Diagnostics.Stopwatch.StartNew();

            Assert.Equal("Ok", client.Margins(cancellationToken: Ct).Stat);

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), drill + " took " + watch.Elapsed);
            Assert.Equal(calls, Endpoints(broker).Count(e => e == "Limits"));
        }
    }

    [Fact]
    public void MaxRetriesZeroSurfacesTheReadDrill()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, NoRetries);
        broker.FailNext("Limits", Drills.RateLimit(TimeSpan.FromSeconds(5)));

        Assert.Throws<RateLimitException>(() => client.Margins(cancellationToken: Ct));

        Assert.Equal(["Limits"], Endpoints(broker));
    }

    /// <summary>
    /// A lost reply on a read that is not retried is a <see cref="NetworkException"/> (the connection is reset), not a
    /// <see cref="RequestTimeoutException"/>: the documented deviation of <see cref="Drills.TimeoutAfterSend"/>.
    /// </summary>
    [Fact]
    public void ATimeoutAfterSendReadWithoutRetriesIsANetworkError()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, NoRetries);
        broker.FailNext("Limits", Drills.TimeoutAfterSend());

        NetworkException error = Assert.Throws<NetworkException>(() => client.Margins(cancellationToken: Ct));

        Assert.IsNotType<RequestTimeoutException>(error, exactMatch: false);
        Assert.Equal(["Limits"], Endpoints(broker));
        Assert.Equal("Ok", client.Margins(cancellationToken: Ct).Stat);
    }

    [Fact]
    public void DrillsQueueUpPerEndpointAndFireInOrder()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker, NoRetries);
        broker.FailNext("Limits", Drills.Reject("one"));
        broker.FailNext("Limits", Drills.Reject("two"));

        Assert.Equal("one", Emsg(() => client.Margins(cancellationToken: Ct)));
        Assert.Equal("two", Emsg(() => client.Margins(cancellationToken: Ct)));
        Assert.Equal("Ok", client.Margins(cancellationToken: Ct).Stat);
    }

    [Fact]
    public void DrillsShowTheirKindAndRefuseBadValues()
    {
        Assert.Equal(DrillKind.ServerError, Drills.ServerError().Kind);
        Assert.Equal(503, Drills.ServerError().Status);
        Assert.False(Drills.ServerError().Json);
        Assert.Equal("x", Drills.Reject("x").Message);
        Assert.Null(Drills.RateLimit().RetryAfter);
        Assert.Equal(TimeSpan.FromSeconds(3), Drills.RateLimit(TimeSpan.FromSeconds(3)).RetryAfter);
        Assert.Equal(DrillKind.TimeoutAfterSend, Drills.TimeoutAfterSend().Kind);
        Assert.Equal(DrillKind.ConnectError, Drills.ConnectError().Kind);
        Assert.Equal(DrillKind.BadBody, Drills.BadBody().Kind);
        Assert.Equal(DrillKind.SessionExpired, Drills.SessionExpired().Kind);
        Assert.Equal("Drill(ServerError)", Drills.ServerError().ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => Drills.ServerError(200));
        Assert.Throws<ArgumentOutOfRangeException>(() => Drills.RateLimit(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentNullException>(() => Drills.Reject(null!));
        Assert.Throws<ArgumentNullException>(() => Broker().FailNext("Limits", null!));
    }

    // ------------------------------------------------------------------ requests, config, limits

    [Fact]
    public void RequestsAreRecordedInOrderWithSecretsMasked()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        client.Margins(cancellationToken: Ct);
        client.PlaceOrder(LimitBuy with { Tag = "my-tag" }, cancellationToken: Ct);
        client.GenerateSession("auth-code-xyz", cancellationToken: Ct);

        Assert.Equal(["Limits", "PlaceOrder", "GenAcsTok"], Endpoints(broker));
        IReadOnlyDictionary<string, object?> place = broker.Requests[1].Payload;
        Assert.Equal(Option, place["tsym"]);
        Assert.Equal("my-tag", place["remarks"]);
        string dump = string.Join("|", broker.Requests.SelectMany(r => r.Payload.Values).Select(v => v?.ToString()))
            + string.Join("|", broker.Orders.SelectMany(o => o.Payload.Values).Select(v => v?.ToString()));
        Assert.DoesNotContain("auth-code-xyz", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("offline-token-", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("offline-secret-key", dump, StringComparison.Ordinal);
        Assert.Contains("***", dump, StringComparison.Ordinal);
        Assert.False(place is IDictionary<string, object?>);
    }

    [Fact]
    public void TheBrokerRefusesTheUrlSettingsItOwnsAndBuildsNoClientOnceDisposed()
    {
        var broker = new OfflineBroker();
        ClientConfig[] configs =
        [
            new() { BaseUrl = "https://elsewhere.invalid" },
            new() { WsUrl = "wss://elsewhere.invalid" },
            new() { AuthorizeUrl = "https://elsewhere.invalid" },
            new() { ScriptMasterBaseUrl = "https://elsewhere.invalid" },
        ];
        foreach (ClientConfig config in configs)
        {
            Assert.Throws<ConfigurationException>(() => broker.Client(config));
        }

        broker.Dispose();
        broker.Dispose(); // idempotent
        Assert.Contains("disposed", Assert.Throws<ObjectDisposedException>(() => broker.Client()).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposeStopsTheServerAndRemovesThePrivateScriptMasterFolder()
    {
        var broker = new OfflineBroker();
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
        string folder;
        string baseUrl;
        using (TradeSmart client = broker.Client())
        {
            folder = client.Config.InstrumentsDir!;
            baseUrl = client.Config.BaseUrl;
            Assert.Single(client.Instruments("NSE", cancellationToken: Ct));
            Assert.True(Directory.Exists(folder));
        }

        await broker.DisposeAsync();
        await broker.DisposeAsync();

        Assert.False(Directory.Exists(folder));
        using var http = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(
            () => http.PostAsync(baseUrl + "/Limits", new StringContent("jData={}"), Ct));
    }

    [Fact]
    public void KeepsTheProductionRetryCountWithAOneMillisecondBackoff()
    {
        ClientConfig config = Client(Broker()).Config;

        Assert.Equal(2, config.MaxRetries);
        Assert.Equal(0.001, config.BackoffBase);
        Assert.Equal(0.001, config.BackoffCap);
        Assert.Equal(0.001, config.ReconnectBackoffBase);
        Assert.Equal(0.001, config.ReconnectBackoffCap);
        Assert.Equal(0.5, config.HeartbeatInterval);
        Assert.EndsWith("/NorenWClientAPIv2", config.BaseUrl, StringComparison.Ordinal);
        Assert.StartsWith("ws://127.0.0.1:", config.WsUrl, StringComparison.Ordinal);
        Assert.Equal(600, config.OrderRateLimitPerMinute);
        Assert.Equal(10, config.OrderRateLimitPerSecond);
        Assert.Equal(1.0, config.OrderRateLimitMaxWait);
        ClientConfig mine = Client(Broker(), new ClientConfig { MaxRetries = 5, OrderRateLimitMaxWait = 60, BackoffBase = 0.2 }).Config;
        Assert.Equal(5, mine.MaxRetries);
        Assert.Equal(60.0, mine.OrderRateLimitMaxWait);
        Assert.Equal(0.2, mine.BackoffBase);
        Assert.Equal(0.001, mine.BackoffCap);
    }

    /// <summary>
    /// The client order rate limit still applies (contract §16 "Waits"): the broker's client, on a clock that moves
    /// only by the limiter's own waits, places 600 orders inside one minute; the 601st is refused at once with the
    /// default 1 s wait cap, and goes through once the wait setting is raised (the limiter waits for the minute).
    /// </summary>
    [Fact]
    public void The601stOrderInAMinuteIsRefusedUnlessTheWaitSettingIsRaised()
    {
        OfflineBroker broker = Broker();
        using var harness = new ClientHarness();
        using TradeSmart client = harness.CreateWithRealTransport(
            broker.Options(new ClientConfig { AlgoId = "111111", OrderRateLimitPerSecond = 30 }), broker.ClientId);
        DateTimeOffset first = harness.Clock.GetUtcNow();

        for (int i = 0; i < 600; i++)
        {
            client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        }

        Assert.True(harness.Clock.GetUtcNow() - first < TimeSpan.FromSeconds(60));
        Assert.Throws<RateLimitException>(() => client.PlaceOrder(LimitBuy, cancellationToken: Ct));
        Assert.Equal(600, broker.Orders.Count);

        using TradeSmart patient = harness.CreateWithRealTransport(
            broker.Options(new ClientConfig { AlgoId = "111111", OrderRateLimitPerSecond = 30, OrderRateLimitMaxWait = 60 }), broker.ClientId);
        for (int i = 0; i < 600; i++)
        {
            patient.PlaceOrder(LimitBuy, cancellationToken: Ct);
        }

        patient.PlaceOrder(LimitBuy, cancellationToken: Ct); // waits on the clock for the oldest order to leave the minute
        Assert.Equal(1201, broker.Orders.Count);
    }

    [Fact]
    public void TheWireHelpersWriteEveryValueKind()
    {
        Assert.Equal("1.5", Replies.Text(1.5m));
        Assert.Equal("7", Replies.Text(new JsonNumber("7")));
        Assert.Equal("3", Replies.Text(3));
        Assert.Equal("true", Replies.Text(true));
        Assert.Equal("x", Replies.Text(new object(), "x"));
        var at = new DateTimeOffset(2026, 11, 10, 3, 15, 0, TimeSpan.Zero);
        Assert.Equal("[\"08:45:00 10-11-2026\",\"" + Guid.Empty + "\"]", Replies.Json(new object[] { at, Guid.Empty }));
        Assert.Equal("10-NOV-2026", Replies.EodRecord(Map(("time", new DateOnly(2026, 11, 10))))["time"]);
        Assert.Equal("0", Replies.EodRecord(Map(("time", null)))["ssboe"]);
        Assert.Equal("10-11-2026 00:00:00", Replies.CandleRow(Map(("time", new DateOnly(2026, 11, 10))))["time"]);
    }

    [Fact]
    public void ANestedDrainReturnsAndTheStateNamesOnlyItsAccount()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        var seen = new List<object?>();
        broker.State.AddListener(message =>
        {
            seen.Add(message["status"]);
            broker.State.Drain(); // a listener's own drain returns at once
        });

        broker.Cancel(id);

        Assert.Equal(["CANCELED"], seen);
        Assert.Equal("BrokerState(clientId=OFFLINE01)", broker.State.ToString());
        broker.Dispose();
        broker.AddInstrument(new Instrument("NSE", "1", "LATE")); // the folder is gone: nothing to forget
    }

    // ------------------------------------------------------------------ shapes

    /// <summary>
    /// The quote and candle key tables the setters check against are the SDK models' fields (as Python derives them):
    /// <c>Quote</c> and <c>DepthFeed</c>, without the message identity, plus <c>lut</c>, <c>ft</c> and the friendly
    /// names' keys; <c>Candle</c> and <c>DailyCandle</c> without <c>time</c>. A key is numeric when its type is one.
    /// </summary>
    [Fact]
    public void TheQuoteAndCandleKeyTablesAreTheModelsFields()
    {
        var spec = (IReadOnlyDictionary<string, object?>)JsonReader.Parse(
            File.ReadAllText(Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "models.json")))!;
        var models = ((IReadOnlyList<object?>)spec["models"]!).Cast<IReadOnlyDictionary<string, object?>>()
            .ToDictionary(m => (string)m["name"]!, StringComparer.Ordinal);
        string[] numericTypes = ["Price", "StreamPrice", "Volume", "Quantity", "EpochTime"];
        Dictionary<string, bool> Fields(params string[] names)
        {
            var keys = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (IReadOnlyDictionary<string, object?> field in names.SelectMany(
                name => ((IReadOnlyList<object?>)models[name]["fields"]!).Cast<IReadOnlyDictionary<string, object?>>()))
            {
                string wire = (string)field["wire"]!;
                keys[wire] = keys.GetValueOrDefault(wire) || numericTypes.Contains((string)field["type"]!);
            }

            return keys;
        }

        Dictionary<string, bool> quote = Fields("Quote", "DepthFeed");
        foreach (string identity in (string[])["t", "e", "tk", "ssboe"])
        {
            quote.Remove(identity);
        }

        foreach (string key in ((string[])["lut", "ft"]).Concat(Replies.QuoteFields.Values))
        {
            quote[key] = true;
        }

        Dictionary<string, bool> candle = Fields("Candle", "DailyCandle");
        candle.Remove("time");
        candle["ssboe"] = true;
        Assert.Equal(quote.OrderBy(e => e.Key, StringComparer.Ordinal), Replies.QuoteWire.OrderBy(e => e.Key, StringComparer.Ordinal));
        Assert.Equal(candle.OrderBy(e => e.Key, StringComparer.Ordinal), Replies.CandleWire.OrderBy(e => e.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryReplyHasTheKeysOfTheSharedFixtures()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        AddNifty(broker);
        broker.SetQuote("NFO", "2003", Map(("lastPrice", "1")));
        string id = client.PlaceOrder(LimitBuy, cancellationToken: Ct);
        broker.Fill(id, "100");
        client.PlaceGtt(Gtt, cancellationToken: Ct);
        string[] sentOnly = ["trgprc", "blprc", "bpprc", "trailprc", "algo_id"];
        (string File, string Endpoint, Dictionary<string, object?> Payload)[] cases =
        [
            ("order_book_success.json", "OrderBook", Map()),
            ("trade_book_success.json", "TradeBook", Map()),
            ("position_book_success.json", "PositionBook", Map()),
            ("limits_success.json", "Limits", Map()),
            ("user_details_success.json", "UserDetails", Map()),
            ("pending_gtts_success.json", "GetPendingGTTOrder", Map()),
            ("get_quotes_success.json", "GetQuotes", Map(("exch", "NFO"), ("token", "2003"))),
            ("single_ord_hist_success.json", "SingleOrdHist", Map(("norenordno", id))),
        ];
        foreach ((string file, string endpoint, Dictionary<string, object?> payload) in cases)
        {
            bool isObject = endpoint is "Limits" or "UserDetails" or "GetQuotes";
            object? reply = client.Request(endpoint, payload, Read(isObject ? Expect.Object : Expect.List), cancellationToken: Ct);
            var row = (IReadOnlyDictionary<string, object?>)(reply is IReadOnlyList<object?> list ? list[0] : reply)!;
            object? fixture = JsonReader.Parse(File.ReadAllText(
                Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "test-fixtures", file)));
            var expected = (IReadOnlyDictionary<string, object?>)(fixture is IReadOnlyList<object?> rows ? rows[0] : fixture)!;
            string[] missing = [.. expected.Keys.Where(key => !row.ContainsKey(key) && !sentOnly.Contains(key))];
            Assert.True(missing.Length == 0, file + " lacks " + string.Join(", ", missing));
        }
    }

    // ------------------------------------------------------------------ review findings on the REST half

    /// <summary>
    /// A cached script master that cannot be deleted (on Windows: a client is reading it; here: a folder in its place)
    /// makes <c>AddInstrument</c> throw before anything is stored.
    /// </summary>
    [Fact]
    public void AnInstrumentWhoseCachedScriptMasterCannotBeDeletedIsNotStored()
    {
        OfflineBroker broker = Broker();
        Directory.CreateDirectory(Path.Join(broker.InstrumentsDir, "NSE_symbols.txt"));

        Assert.Throws<IOException>(() => broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ")));

        Assert.Null(broker.State.Instrument("NSE", "3045"));
        Directory.Delete(Path.Join(broker.InstrumentsDir, "NSE_symbols.txt"));
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
        Assert.NotNull(broker.State.Instrument("NSE", "3045"));
    }

    /// <summary><c>GetTrgOi</c> keeps fired GTTs and cancelled OCOs in one list, in the order they left pending.</summary>
    [Fact]
    public void TheTriggeredListKeepsFiredGttsAndCancelledOcosInTimeOrder()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);
        broker.AddInstrument(new Instrument("NSE", "3045", "SBIN-EQ"));
        string first = client.PlaceGtt(Gtt, cancellationToken: Ct);
        string oco = client.PlaceOco(Oco, cancellationToken: Ct);
        string last = client.PlaceGtt(Gtt, cancellationToken: Ct);

        broker.TriggerGtt(first);
        client.CancelOco(oco, cancellationToken: Ct);
        broker.TriggerGtt(last);

        Assert.Equal([first, oco, last], client.TriggeredGtts(cancellationToken: Ct).Select(g => g.AlertId));
        Assert.Equal([false, true, false], client.TriggeredGtts(cancellationToken: Ct).Select(g => g.IsOco));
    }

    /// <summary>A <c>Content-Length</c> above <see cref="int.MaxValue"/> is too large (413), not malformed.</summary>
    [Fact]
    public async Task AContentLengthAboveTheIntRangeIsTooLarge()
    {
        OfflineBroker broker = Broker();
        int port = new Uri(Client(broker).Config.BaseUrl).Port;

        Assert.StartsWith("HTTP/1.1 413 ", await Raw(port, "POST /x HTTP/1.1\r\nContent-Length: 99999999999\r\n\r\n"),
            StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 413 ", await Raw(port, "POST /x HTTP/1.1\r\nContent-Length: 999999999999999999999999\r\n\r\n"),
            StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 400 ", await Raw(port, "POST /x HTTP/1.1\r\nContent-Length: -1\r\n\r\n"),
            StringComparison.Ordinal);
        Assert.Empty(broker.Requests);
    }

    /// <summary><c>SetReply</c> takes every integer type, unsigned and big ones included.</summary>
    [Fact]
    public void SetReplyTakesEveryIntegerType()
    {
        OfflineBroker broker = Broker();
        TradeSmart client = Client(broker);

        broker.SetReply("GetOrderMargin", Map(
            ("stat", "Ok"), ("sb", (sbyte)-3), ("us", (ushort)7), ("ui", uint.MaxValue), ("ul", ulong.MaxValue),
            ("big", System.Numerics.BigInteger.Pow(10, 30)), ("i128", Int128.MinValue), ("u128", UInt128.MaxValue)));

        var reply = (IReadOnlyDictionary<string, object?>)client.Request("GetOrderMargin", Map(), Read(), cancellationToken: Ct)!;
        Assert.Equal("-3", reply["sb"]?.ToString());
        Assert.Equal("7", reply["us"]?.ToString());
        Assert.Equal("4294967295", reply["ui"]?.ToString());
        Assert.Equal("18446744073709551615", reply["ul"]?.ToString());
        Assert.Equal("1000000000000000000000000000000", reply["big"]?.ToString());
        Assert.Equal(Int128.MinValue.ToString(CultureInfo.InvariantCulture), reply["i128"]?.ToString());
        Assert.Equal(UInt128.MaxValue.ToString(CultureInfo.InvariantCulture), reply["u128"]?.ToString());
    }
}

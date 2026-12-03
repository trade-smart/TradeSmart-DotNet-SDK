// Tests of a small strategy against the offline broker: a local TradeSmart inside the test (REST and stream on
// 127.0.0.1). No account, keys, network or open market; the test decides every price and fill.
//
//   dotnet run --project examples/OfflineBroker      (or dotnet test in your own copy: see OfflineBroker.csproj)
//
// The symbols and tokens are synthetic: the broker serves whatever instruments the test adds.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Testing;

namespace OfflineBrokerExample;

/// <summary>The code under test: buys 10 at 100 when the last price is at or below 100.</summary>
public static class DipBuyer
{
    /// <summary>Places one limit buy when the quote is at or below 100; returns its order id, or null.</summary>
    /// <param name="client">The client (a broker's client in tests, <c>TradeSmart.FromEnv()</c> for real).</param>
    /// <param name="tag">The order's tag, to find it again after an unclear outcome.</param>
    /// <param name="cancellationToken">Cancels the quote and the order call.</param>
    /// <returns>The order id, or <see langword="null"/> when the price is above 100.</returns>
    public static string? BuyTheDip(TradeSmart client, string tag, CancellationToken cancellationToken = default)
    {
        Quote quote = client.Quote(Exchange.NSE, "22", cancellationToken);
        if (quote.LastPrice is not { } last || last > 100m)
        {
            return null;
        }

        return client.PlaceOrder(new PlaceOrderParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = "ACC-EQ",
            Quantity = 10,
            TransactionType = TransactionType.BUY,
            Product = Product.MIS,
            OrderType = OrderType.LIMIT,
            Price = 100m,
            Tag = tag,
        }, cancellationToken);
    }
}

/// <summary>The strategy's tests: an order, a failure drill and a stream tick, all offline.</summary>
public sealed class StrategyTests
{
    private static Dictionary<string, object?> Fields(string key, object? value) =>
        new(StringComparer.Ordinal) { [key] = value };

    /// <summary>Set the market, run the strategy, check what it sent, fill it, read the order book.</summary>
    [Fact]
    public void BuysOnTheDipAndTheFillShowsInTheOrderBook()
    {
        using var broker = new OfflineBroker();
        using TradeSmart client = broker.Client(); // a real client, already logged in
        broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
        broker.SetQuote("NSE", "22", Fields("lastPrice", "99.50"));

        string? orderId = DipBuyer.BuyTheDip(client, "dip-0001", TestContext.Current.CancellationToken);

        OfflineOrder order = Assert.Single(broker.Orders);
        Assert.Equal(orderId, order.Id);
        Assert.Equal("B", order.Side);
        Assert.Equal(10, order.Quantity);
        Assert.Equal(100m, order.Price);
        broker.Fill(order.Id, "100");
        Assert.Equal(OrderStatus.COMPLETE, client.Orders(TestContext.Current.CancellationToken)[0].Status);
    }

    /// <summary>Above 100 the strategy sends nothing.</summary>
    [Fact]
    public void SendsNothingAboveTheLimit()
    {
        using var broker = new OfflineBroker();
        using TradeSmart client = broker.Client();
        broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
        broker.SetQuote("NSE", "22", Fields("lastPrice", "101"));

        Assert.Null(DipBuyer.BuyTheDip(client, "dip-0002", TestContext.Current.CancellationToken));
        Assert.Empty(broker.Orders);
    }

    /// <summary>
    /// The reply to the order is lost: the order IS booked and the SDK reports an unknown outcome. The strategy must look
    /// the tag up, never send the order again.
    /// </summary>
    [Fact]
    public void AnUnknownOutcomeIsResolvedByTheTagNotByResending()
    {
        using var broker = new OfflineBroker();
        using TradeSmart client = broker.Client(new ClientConfig { MaxRetries = 0 });
        broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
        broker.SetQuote("NSE", "22", Fields("lastPrice", "99"));
        broker.FailNext("PlaceOrder", Drills.TimeoutAfterSend());

        Assert.Throws<OrderStatusUnknownException>(() => DipBuyer.BuyTheDip(client, "dip-0003", TestContext.Current.CancellationToken));

        Order booked = Assert.Single(client.Orders(TestContext.Current.CancellationToken), o => o.Tag == "dip-0003");
        Assert.Equal(OrderStatus.OPEN, booked.Status);
        Assert.Single(broker.Orders);
    }

    /// <summary>
    /// Options and their future added with their contract details feed the broker's script master and option chain, so
    /// the Greeks and the chain snapshot run offline too (a far expiry keeps the test independent of the date).
    /// </summary>
    [Fact]
    public void GreeksAndAChainSnapshotRunOffline()
    {
        using var broker = new OfflineBroker();
        using TradeSmart client = broker.Client();
        var expiry = new DateOnly(2099, 12, 31);
        broker.AddInstrument(new Instrument("NFO", "9001", "NIFTY99DECFUT")
        {
            InstrumentType = "FUTIDX",
            Expiry = expiry,
            Underlying = "NIFTY",
            LotSize = 75,
        });
        broker.AddInstrument(new Instrument("NFO", "9002", "NIFTY99DEC24000CE")
        {
            InstrumentType = "OPTIDX",
            Expiry = expiry,
            Strike = 24000,
            OptionType = "CE",
            Underlying = "NIFTY",
            LotSize = 75,
        });
        broker.AddInstrument(new Instrument("NFO", "9003", "NIFTY99DEC24000PE")
        {
            InstrumentType = "OPTIDX",
            Expiry = expiry,
            Strike = 24000,
            OptionType = "PE",
            Underlying = "NIFTY",
            LotSize = 75,
        });
        broker.SetQuote("NFO", "9001", Fields("lastPrice", "24100"));
        broker.SetQuote("NFO", "9002", new Dictionary<string, object?> { ["lastPrice"] = "100", ["oi"] = 1000 });
        broker.SetQuote("NFO", "9003", new Dictionary<string, object?> { ["lastPrice"] = "95", ["oi"] = 1500 });
        CancellationToken ct = TestContext.Current.CancellationToken;

        OptionGreeks greeks = client.OptionGreeks(Exchange.NFO, "NIFTY99DEC24000CE", cancellationToken: ct);
        Assert.Equal("ok", greeks.Status);
        Assert.Equal("black76", greeks.Model);
        Assert.Equal(24100, greeks.Forward);
        Assert.True(greeks.SameExpiryFuture);
        Assert.NotNull(greeks.Iv);

        OptionChainSnapshot snapshot = client.OptionChainSnapshot(Exchange.NFO, "NIFTY99DEC24000CE", 24000, count: 1, ct);
        Assert.Equal(2, snapshot.Rows.Count);
        Assert.Equal(1.5m, snapshot.Pcr());
        Assert.Equal(24000m, snapshot.MaxPain()?.Strike);
    }

    /// <summary>A tick the test pushes reaches the real stream's touchline event.</summary>
    [Fact]
    public void ATickReachesTheStream()
    {
        using var broker = new OfflineBroker();
        broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
        broker.SetQuote("NSE", "22", Fields("lastPrice", "99.50"));
        // A 60 s heartbeat: a loaded machine never makes the stream reconnect (and miss the tick) mid-test.
        using TradeSmartStream stream = broker.Stream(new TradeSmartStreamOptions
        {
            Config = new ClientConfig { HeartbeatInterval = 60 },
        });
        using var acked = new ManualResetEventSlim();
        using var ticked = new ManualResetEventSlim();
        decimal? lastPrice = null;
        stream.Touchline += (_, message) =>
        {
            if (message is TouchlineAck)
            {
                acked.Set(); // the subscription's reply
            }
            else if (message is TouchlineFeed feed)
            {
                lastPrice = feed.LastPrice;
                ticked.Set();
            }
        };
        stream.Start();
        stream.SubscribeTouchline("NSE|22");
        Assert.True(acked.Wait(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken), "no subscription reply");

        broker.Tick("NSE", "22", Fields("lastPrice", "99.90"));

        Assert.True(ticked.Wait(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken), "no tick");
        Assert.Equal(99.90m, lastPrice);
    }
}

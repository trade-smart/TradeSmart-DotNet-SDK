using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The culture run: a representative set (one order, one GTT, one OCO, one historical read, a read
/// reply and a stream price) run under <c>hi-IN</c>, <c>de-DE</c> and <c>ar-SA</c> gives the same wire bytes and the
/// same parsed values as the invariant run (<c>101.10</c>, never <c>101,10</c> or Arabic-Indic digits).
/// </summary>
public sealed class CultureRunTests
{
    public static TheoryData<string> Cultures() => ["hi-IN", "de-DE", "ar-SA"];

    /// <summary>The request bodies and parsed values of the representative set, in order.</summary>
    private static async Task<List<string>> RunSetAsync()
    {
        var seen = new List<string>();
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text("place_order_success.json")));
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text("place_order_success.json")));
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text("place_gtt_success.json")));
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text("place_oco_success.json")));
        harness.Transport.Reply(ScriptedReply.Ok("[]"));
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text("order_book_success.json")));
        using TradeSmart client = harness.Create();

        client.PlaceOrder(new PlaceOrderParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = "SYNTH-EQ",
            Quantity = 1500,
            TransactionType = TransactionType.BUY,
            Product = Product.CNC,
            OrderType = OrderType.SL,
            Price = 101.10m,
            TriggerPrice = "1234.05",
            DisclosedQuantity = 1000,
            Tag = "culture",
        });
        await client.PlaceOrderAsync(new PlaceOrderParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = "SYNTH-EQ",
            Quantity = 2,
            TransactionType = TransactionType.SELL,
            Product = Product.MIS,
            OrderType = OrderType.LIMIT,
            Price = 1584.45 * 1.001,
        });
        client.PlaceGtt(new PlaceGttParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = "SYNTH-EQ",
            AlertType = GttAlertType.LTP_BELOW,
            TriggerValue = 1499.95m,
            Quantity = 10,
            TransactionType = TransactionType.BUY,
            Product = Product.CNC,
            OrderType = OrderType.LIMIT,
            Price = 1500.5,
            Tag = "culture gtt",
        });
        client.PlaceOco(new PlaceOcoParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = "SYNTH-EQ",
            TransactionType = TransactionType.SELL,
            Quantity = 10,
            Product = Product.CNC,
            StopLoss = new OcoLeg { TriggerValue = 95.05m, Price = 95m },
            Target = new OcoLeg { TriggerValue = "120.40", Price = 120.4 },
        });
        await client.HistoricalDataAsync("NSE", "2885", new HistoricalDataParams
        {
            From = new DateTimeOffset(2026, 11, 2, 9, 15, 0, TimeSpan.FromHours(5.5)),
            To = new DateOnly(2026, 11, 3),
            Interval = "5",
        });
        IReadOnlyList<Order> orders = client.Orders();

        seen.AddRange(harness.Transport.Requests.Select(request => Encoding.UTF8.GetString(request.Body!)));
        Order first = orders[0];
        seen.Add(Invariant(first.Price) + " " + Invariant(first.Quantity));

        var feed = (TouchlineFeed)StreamMessages.Parse(
            (OrderedMap)JsonReader.Parse("{\"t\":\"tf\",\"e\":\"NSE\",\"tk\":\"2885\",\"lp\":\"101.10\",\"c\":99.95,\"v\":\"1234567\"}")!);
        seen.Add(Invariant(feed.LastPrice) + " " + Invariant(feed.Close) + " " + Invariant(feed.Volume));
        seen.Add(Invariant(Prices.RoundToTick("1586.03445", "0.05")));
        return seen;
    }

    private static string Invariant(IFormattable? value) => value?.ToString(null, CultureInfo.InvariantCulture) ?? "null";

    private static async Task<List<string>> UnderAsync(CultureInfo culture)
    {
        CultureInfo savedCulture = CultureInfo.CurrentCulture;
        CultureInfo savedUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return await RunSetAsync();
        }
        finally
        {
            CultureInfo.CurrentCulture = savedCulture;
            CultureInfo.CurrentUICulture = savedUi;
        }
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public async Task TheWireBytesAndParsedValuesMatchTheInvariantRun(string name)
    {
        List<string> invariant = await UnderAsync(CultureInfo.InvariantCulture);

        List<string> local = await UnderAsync(CultureInfo.GetCultureInfo(name));

        Assert.Equal(invariant, local);
    }

    [Fact]
    public async Task TheInvariantRunSendsDotDecimalsAndAsciiDigits()
    {
        List<string> invariant = await UnderAsync(CultureInfo.InvariantCulture);

        Assert.Equal(9, invariant.Count);
        string bodies = string.Join("\n", invariant.Take(6));
        Assert.Contains("101.10", bodies, StringComparison.Ordinal);
        Assert.Contains("1586.03", bodies, StringComparison.Ordinal);
        Assert.Contains("1499.95", bodies, StringComparison.Ordinal);
        Assert.Contains("120.40", bodies, StringComparison.Ordinal);
        Assert.Equal("101.10 99.95 1234567", invariant[7]);
        Assert.Equal("1586.05", invariant[8]);
        Assert.All(invariant, text => Assert.DoesNotContain(text, c => c is >= '٠' and <= '٩'));
    }

    [Fact]
    public void TheCulturesReallyDiffer()
    {
        // The run would prove nothing if the container had no culture data (invariant globalization mode).
        Assert.Equal("101,1", 101.1m.ToString(CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("12,34,567.0", 1234567m.ToString("N1", CultureInfo.GetCultureInfo("hi-IN")));
    }
}

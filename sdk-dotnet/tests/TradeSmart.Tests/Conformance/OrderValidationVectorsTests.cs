using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// <c>order_validation.json</c> (contract §2.4, §2.8): each order, margin and GTT call to its endpoint and exact body
/// bytes, or the <see cref="RequestValidationException"/> naming the vector's wire keys with nothing sent and no
/// outcome line, in the blocking and the async form, through the in-memory transport. An argument C# cannot write goes
/// is skipped through <see cref="Skips"/>.
/// </summary>
public sealed class OrderValidationVectorsTests
{
    private const string ClientId = "TEST123";

    private const string FileName = "order_validation.json";

    private static readonly VectorFile File = VectorFiles.Load(FileName);

    /// <summary>A success reply per endpoint, from the shared fixtures, so every accepted case returns.</summary>
    private static readonly Dictionary<string, string> Replies = new(StringComparer.Ordinal)
    {
        ["PlaceOrder"] = "place_order_success.json",
        ["ModifyOrder"] = "place_order_success.json",
        ["CancelOrder"] = "cancel_order_success.json",
        ["ExitSNOOrder"] = "cancel_order_success.json",
        ["GetOrderMargin"] = "order_margin_success.json",
        ["PlaceGTTOrder"] = "place_gtt_success.json",
        ["ModifyGTTOrder"] = "modify_gtt_success.json",
        ["CancelGTTOrder"] = "cancel_gtt_success.json",
    };

    /// <summary>Each vector call: the blocking and the async form, from the case's arguments.</summary>
    private static readonly Dictionary<string, (Func<TradeSmart, VectorArguments, object?> Sync, Func<TradeSmart, VectorArguments, Task> Async)>
        Calls = new(StringComparer.Ordinal)
        {
            ["place_order"] = ((c, a) => c.PlaceOrder(PlaceOrder(a)), (c, a) => c.PlaceOrderAsync(PlaceOrder(a))),
            ["modify_order"] = (
                (c, a) => c.ModifyOrder(a.Text("order_id")!, ModifyOrder(a)),
                (c, a) => c.ModifyOrderAsync(a.Text("order_id")!, ModifyOrder(a))),
            ["cancel_order"] = ((c, a) => c.CancelOrder(a.Text("order_id")!), (c, a) => c.CancelOrderAsync(a.Text("order_id")!)),
            ["exit_order"] = (
                (c, a) => c.ExitOrder(a.Text("order_id")!, a.Text("product")!),
                (c, a) => c.ExitOrderAsync(a.Text("order_id")!, a.Text("product")!)),
            ["order_margin"] = ((c, a) => c.OrderMargin(OrderMargin(a)), (c, a) => c.OrderMarginAsync(OrderMargin(a))),
            ["place_gtt"] = ((c, a) => c.PlaceGtt(PlaceGtt(a)), (c, a) => c.PlaceGttAsync(PlaceGtt(a))),
            ["modify_gtt"] = (
                (c, a) => c.ModifyGtt(a.Text("alert_id")!, ModifyGtt(a)),
                (c, a) => c.ModifyGttAsync(a.Text("alert_id")!, ModifyGtt(a))),
            ["cancel_gtt"] = ((c, a) => c.CancelGtt(a.Text("alert_id")!), (c, a) => c.CancelGttAsync(a.Text("alert_id")!)),
        };

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (VectorCase c in File.Cases)
        {
            data.Add(c.Name, false);
            data.Add(c.Name, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Vector(string name, bool useAsync)
    {
        VectorCase c = File.Cases.Single(item => item.Name == name);
        var input = (OrderedMap)c.Input!;
        var expected = (OrderedMap)c.Expected!;
        string call = (string)input["call"]!;
        var arguments = new VectorArguments((OrderedMap)input["arguments"]!);
        Assert.True(Calls.ContainsKey(call), "a mapping for " + call);

        using var harness = new ClientHarness();
        string? endpoint = expected.TryGetValue("endpoint", out object? e) ? (string?)e : null;
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text(Replies[endpoint ?? "PlaceOrder"])));
        using TradeSmart client = harness.Create(clientId: ClientId);
        Exception? error = useAsync
            ? await Record.ExceptionAsync(() => Calls[call].Async(client, arguments))
            : Record.Exception(() => Calls[call].Sync(client, arguments));
        if (error is InexpressibleArgumentException)
        {
            Skips.Skip(FileName, name);
        }

        Skips.Ran(FileName, name);
        if (expected.TryGetValue("error", out object? errorValue) && errorValue is string errorName)
        {
            Assert.Equal("RequestValidationError", errorName);
            RequestValidationException refused = Assert.IsType<RequestValidationException>(error);
            List<string> fields = [.. refused.Errors.SelectMany(entry => entry.Loc).Select(part => part.ToString()!)];
            fields.Sort(StringComparer.Ordinal);
            Assert.Equal(((IReadOnlyList<object?>)expected["fields"]!).Cast<string>(), fields);
            Assert.Equal(0, harness.Transport.Count);
            Assert.Empty(harness.OutcomeLines);
            return;
        }

        Assert.Null(error);
        Assert.Equal(1, harness.Transport.Count);
        string path = harness.Transport.Requests[0].Uri.AbsolutePath;
        Assert.Equal("/" + endpoint, path[path.LastIndexOf('/')..]);
        Assert.Equal((string)expected["body"]!, Encoding.UTF8.GetString(harness.Transport.Requests[0].Body!));
    }


    [Fact]
    public void EveryCallOfTheFileHasAMapping() =>
        Assert.All(File.Cases, c => Assert.True(Calls.ContainsKey((string)((OrderedMap)c.Input!)["call"]!), c.Name));

    private static T? Enum<T>(string? text, Func<string, T> of)
        where T : struct => text is null ? null : of(text);

    private static PlaceOrderParams PlaceOrder(VectorArguments a)
    {
        var p = new PlaceOrderParams
        {
            Exchange = Enum(a.Text("exchange"), Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            Quantity = a.Integer("quantity"),
            TransactionType = Enum(a.Text("transaction_type"), TransactionType.Of),
            Product = Enum(a.Text("product"), Product.Of),
            OrderType = Enum(a.Text("order_type"), OrderType.Of),
            Price = a.Price("price"),
            TriggerPrice = a.Price("trigger_price"),
            DisclosedQuantity = a.Integer("disclosed_quantity"),
            Amo = a.Flag("amo"),
            Tag = a.Text("tag"),
            BookLossPrice = a.Price("book_loss_price"),
            BookProfitPrice = a.Price("book_profit_price"),
            TrailPrice = a.Price("trail_price"),
            MarketProtection = a.Price("market_protection"),
            AlgoId = a.Text("algo_id"),
        };
        return a.Has("validity") ? p with { Validity = a.Text("validity")! } : p;
    }

    private static ModifyOrderParams ModifyOrder(VectorArguments a) => new()
    {
        Exchange = Enum(a.Text("exchange"), Exchange.Of),
        Tradingsymbol = a.Text("tradingsymbol"),
        Quantity = a.Integer("quantity"),
        Price = a.Price("price"),
        OrderType = Enum(a.Text("order_type"), OrderType.Of),
        Product = Enum(a.Text("product"), Product.Of),
        TriggerPrice = a.Price("trigger_price"),
        Validity = Enum(a.Text("validity"), Validity.Of),
        Tag = a.Text("tag"),
        BookLossPrice = a.Price("book_loss_price"),
        BookProfitPrice = a.Price("book_profit_price"),
        TrailPrice = a.Price("trail_price"),
        AlgoId = a.Text("algo_id"),
    };

    private static OrderMarginParams OrderMargin(VectorArguments a) => new()
    {
        Exchange = Enum(a.Text("exchange"), Exchange.Of),
        Tradingsymbol = a.Text("tradingsymbol"),
        Quantity = a.Integer("quantity"),
        Price = a.Price("price"),
        Product = Enum(a.Text("product"), Product.Of),
        TransactionType = Enum(a.Text("transaction_type"), TransactionType.Of),
        OrderType = Enum(a.Text("order_type"), OrderType.Of),
        TriggerPrice = a.Price("trigger_price"),
        BookLossPrice = a.Price("book_loss_price"),
        OrderId = a.Text("order_id"),
        SnoNumber = a.Text("sno_number"),
    };

    private static PlaceGttParams PlaceGtt(VectorArguments a)
    {
        var p = new PlaceGttParams
        {
            Exchange = Enum(a.Text("exchange"), Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            AlertType = Enum(a.Text("alert_type"), GttAlertType.Of),
            TriggerValue = a.Price("trigger_value"),
            Quantity = a.Integer("quantity"),
            TransactionType = Enum(a.Text("transaction_type"), TransactionType.Of),
            Product = Enum(a.Text("product"), Product.Of),
            OrderType = Enum(a.Text("order_type"), OrderType.Of),
            Tag = a.Text("tag"),
            Price = a.Price("price"),
            TriggerPrice = a.Price("trigger_price"),
            DisclosedQuantity = a.Integer("disclosed_quantity"),
        };
        p = a.Has("validity") ? p with { Validity = a.Text("validity")! } : p;
        return a.Has("alert_validity") ? p with { AlertValidity = a.Text("alert_validity")! } : p;
    }

    private static ModifyGttParams ModifyGtt(VectorArguments a) => new()
    {
        Exchange = Enum(a.Text("exchange"), Exchange.Of),
        Tradingsymbol = a.Text("tradingsymbol"),
        AlertType = Enum(a.Text("alert_type"), GttAlertType.Of),
        TriggerValue = a.Price("trigger_value"),
        Quantity = a.Integer("quantity"),
        TransactionType = Enum(a.Text("transaction_type"), TransactionType.Of),
        Product = Enum(a.Text("product"), Product.Of),
        OrderType = Enum(a.Text("order_type"), OrderType.Of),
        Tag = a.Text("tag"),
        Price = a.Price("price"),
        TriggerPrice = a.Price("trigger_price"),
        Validity = Enum(a.Text("validity"), Validity.Of),
        AlertValidity = Enum(a.Text("alert_validity"), GttValidity.Of),
        DisclosedQuantity = a.Integer("disclosed_quantity"),
    };
}

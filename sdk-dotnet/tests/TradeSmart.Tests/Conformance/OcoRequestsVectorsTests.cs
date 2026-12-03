using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// <c>oco_requests.json</c> (contract §2.9): each OCO call to its endpoint and the exact nested body (the request bytes
/// equal the <c>jData</c> encoding of the expected object in the file's key order, so a different key order fails), or
/// the one <see cref="RequestValidationException"/> entry with the vector's wire <c>loc</c>, nothing sent and no outcome
/// line; blocking and async, through the in-memory transport. An argument C# cannot write goes through
/// <see cref="Skips"/>.
/// </summary>
public sealed class OcoRequestsVectorsTests
{
    private const string FileName = "oco_requests.json";

    private static readonly VectorFile File = VectorFiles.Load(FileName);

    private static readonly Dictionary<string, string> Endpoints = new(StringComparer.Ordinal)
    {
        ["place_oco"] = "PlaceOCOOrder",
        ["modify_oco"] = "ModifyOCOOrder",
        ["cancel_oco"] = "CancelOCOOrder",
    };

    private static readonly Dictionary<string, string> Replies = new(StringComparer.Ordinal)
    {
        ["place_oco"] = "place_oco_success.json",
        ["modify_oco"] = "modify_oco_success.json",
        ["cancel_oco"] = "cancel_oco_success.json",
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
        string method = (string)input["method"]!;
        Assert.True(Endpoints.ContainsKey(method), "a mapping for " + method);

        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(Fixtures.Text(Replies[method])));
        using TradeSmart client = harness.Create(clientId: (string)input["uid"]!);
        Exception? error = useAsync
            ? await Record.ExceptionAsync(() => RunAsync(client, method, input))
            : Record.Exception(() => Run(client, method, input));
        if (error is InexpressibleArgumentException)
        {
            Skips.Skip(FileName, name);
        }

        Skips.Ran(FileName, name);
        if (expected.TryGetValue("error", out object? errorValue) && errorValue is string errorName)
        {
            Assert.Equal("RequestValidationError", errorName);
            RequestValidationException refused = Assert.IsType<RequestValidationException>(error);
            FieldError entry = Assert.Single(refused.Errors);
            object[] loc = [.. ((IReadOnlyList<object?>)expected["loc"]!).Select(part => part is JsonNumber index
                ? int.Parse(index.Text, NumberStyles.None, CultureInfo.InvariantCulture)
                : (object)(string)part!)];
            Assert.Equal(loc, entry.Loc);
            Assert.Equal(0, harness.Transport.Count);
            Assert.Empty(harness.OutcomeLines);
            return;
        }

        Assert.Null(error);
        Assert.Equal(1, harness.Transport.Count);
        string path = harness.Transport.Requests[0].Uri.AbsolutePath;
        Assert.Equal("/" + Endpoints[method], path[path.LastIndexOf('/')..]);
        string want = Encoding.UTF8.GetString(JData.Encode((OrderedMap)expected["payload"]!));
        Assert.Equal(want, Encoding.UTF8.GetString(harness.Transport.Requests[0].Body!));
    }

    [Fact]
    public void TheExpectedKeyOrderIsTheFilesOrder()
    {
        // The comparison is only as strict as the expected text: the file is written unsorted (uid before tsym).
        var payload = (OrderedMap)((OrderedMap)File.Cases.Single(c => c.Name == "place_buy_limit_limit").Expected!)["payload"]!;
        Assert.Equal(
            ["uid", "tsym", "exch", "validity", "ai_t", "oivariable", "place_order_params", "place_order_params_leg2"],
            payload.Keys);
    }

    private static string Run(TradeSmart client, string method, OrderedMap input)
    {
        var p = new VectorArguments((OrderedMap)input["params"]!);
        return method switch
        {
            "place_oco" => client.PlaceOco(Place(p)),
            "modify_oco" => client.ModifyOco(AlertId(input)!, Modify(p)),
            "cancel_oco" => client.CancelOco(AlertId(input)!),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
    }

    private static Task<string> RunAsync(TradeSmart client, string method, OrderedMap input)
    {
        var p = new VectorArguments((OrderedMap)input["params"]!);
        return method switch
        {
            "place_oco" => client.PlaceOcoAsync(Place(p)),
            "modify_oco" => client.ModifyOcoAsync(AlertId(input)!, Modify(p)),
            "cancel_oco" => client.CancelOcoAsync(AlertId(input)!),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
    }

    private static string? AlertId(OrderedMap input) =>
        new VectorArguments(input).Text("alert_id");

    private static T? Enum<T>(string? text, Func<string, T> of)
        where T : struct => text is null ? null : of(text);

    private static OcoLeg? Leg(VectorArguments? leg)
    {
        if (leg is null)
        {
            return null;
        }

        var built = new OcoLeg
        {
            TriggerValue = leg.Price("trigger_value"),
            Price = leg.Price("price"),
            TriggerPrice = leg.Price("trigger_price"),
        };
        return leg.Has("order_type") ? built with { OrderType = leg.Text("order_type")! } : built;
    }

    private static PlaceOcoParams Place(VectorArguments a)
    {
        var p = new PlaceOcoParams
        {
            Exchange = Enum(a.Text("exchange"), Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            TransactionType = Enum(a.Text("transaction_type"), TransactionType.Of),
            Quantity = a.Integer("quantity"),
            Product = Enum(a.Text("product"), Product.Of),
            StopLoss = Leg(a.Object("stop_loss")),
            Target = Leg(a.Object("target")),
            Tag = a.Text("tag"),
        };
        p = a.Has("validity") ? p with { Validity = a.Text("validity")! } : p;
        return a.Has("alert_validity") ? p with { AlertValidity = a.Text("alert_validity")! } : p;
    }

    private static ModifyOcoParams Modify(VectorArguments a) => new()
    {
        Exchange = Enum(a.Text("exchange"), Exchange.Of),
        Tradingsymbol = a.Text("tradingsymbol"),
        TransactionType = Enum(a.Text("transaction_type"), TransactionType.Of),
        Quantity = a.Integer("quantity"),
        Product = Enum(a.Text("product"), Product.Of),
        StopLoss = Leg(a.Object("stop_loss")),
        Target = Leg(a.Object("target")),
        Tag = a.Text("tag"),
        Validity = Enum(a.Text("validity"), Validity.Of),
        AlertValidity = Enum(a.Text("alert_validity"), GttValidity.Of),
    };
}

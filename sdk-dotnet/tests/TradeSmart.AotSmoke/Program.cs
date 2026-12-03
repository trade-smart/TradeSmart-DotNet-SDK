// The Native AOT smoke test: the library used as an AOT-built trading bot uses it. Each step throws on a wrong result;
// the program prints "ok" and exits 0, or prints the failed step and exits 1. Loopback only (the offline broker on
// 127.0.0.1); synthetic values only.
using System.Reflection;
using System.Text.Json;
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Testing;

try
{
    // 1. A client built from options, as a bot configures it (no call is made).
    var options = new TradeSmartOptions
    {
        AccessToken = "synthetic-access-token",
        Config = new ClientConfig { MaxRetries = 0 }.Validate(),
    };
    using (var client = new TradeSmart("AOT0001", options))
    {
        Check(client is not null, "a client from TradeSmartOptions");
    }

    // 2. RoundToTick, from decimal and from text (invariant culture).
    Check(Prices.RoundToTick(101.23m, 0.05m) == 101.25m, "RoundToTick(101.23, 0.05)");
    Check(Prices.RoundToTick("2099.04", "0.10") == 2099.00m, "RoundToTick(\"2099.04\", \"0.10\")");

    // 3. The contract's GetQuotes fixture, served by the offline broker and parsed through the public API.
    using var broker = new OfflineBroker();
    broker.AddInstrument(new Instrument("NSE", "11536", "TCS-EQ"));
    broker.SetReply("GetQuotes", Fixture("get_quotes_success.json"));
    using TradeSmart offline = broker.Client();
    Quote quote = offline.Quote(Exchange.NSE, "11536");
    Check(quote.LastPrice == 2099.00m, "Quote.LastPrice");
    Check(quote.TickSize == 0.10m, "Quote.TickSize");
    Check(quote.Tradingsymbol == "TCS-EQ", "Quote.Tradingsymbol");
    Check(quote.Raw.ContainsKey("isin"), "Quote.Raw keeps every field");

    // 4. The buildup analytics on double changes (the generic overload) and on a snapshot of numbers and text.
    Check(
        TradeSmartOnline.Sdk.Analytics.Analytics.ClassifyBuildup(1.5, double.NaN) == Buildup.NEUTRAL,
        "ClassifyBuildup(1.5, NaN)");
    Check(
        TradeSmartOnline.Sdk.Analytics.Analytics.ClassifyBuildup(-2.5, 1500.0) == Buildup.SHORT_BUILDUP,
        "ClassifyBuildup(-2.5, 1500.0)");
    var numbers = new Dictionary<string, object?> { ["lp"] = 105.5, ["c"] = "100", ["oi"] = 1200L, ["poi"] = 1000 };
    Check(
        TradeSmartOnline.Sdk.Analytics.Analytics.BuildupFromSnapshot(numbers).PriceChange == 5.5m,
        "BuildupFromSnapshot of numbers");

    Console.WriteLine("ok");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine("AOT smoke test failed: " + error.GetType().Name + ": " + error.Message);
    return 1;
}

static void Check(bool condition, string what)
{
    if (!condition)
    {
        throw new InvalidOperationException(what);
    }
}

// The fixture's top-level fields (all text in this fixture), as SetReply takes them.
static Dictionary<string, object?> Fixture(string name)
{
    using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InvalidOperationException("no embedded fixture " + name);
    using var document = JsonDocument.Parse(stream);
    var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
    foreach (var property in document.RootElement.EnumerateObject())
    {
        fields[property.Name] = property.Value.GetString();
    }

    return fields;
}

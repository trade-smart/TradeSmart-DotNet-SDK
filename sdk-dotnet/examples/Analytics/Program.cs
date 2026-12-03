// Read-only: option analytics. First the static functions on rows you already hold (no login, no
// network), then, when you pass an option's trading symbol and a strike, a chain snapshot with its
// put-call ratio and max pain, and the buildup of that option.
//
//   dotnet run --project examples/Analytics
//   dotnet run --project examples/Analytics -- YOUR_NFO_OPTION_SYMBOL 24000
//
// The snapshot sends 1 + 4 x count requests (count 5 here: 21); to watch a chain, use the stream's live
// option chain (examples/LiveOptionChainExample), which sends none. Max pain, PCR and buildup are
// indicators, not signals to trade. Nothing here places or changes an order.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Analytics;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;

// Two synthetic rows: one strike, a call and a put.
ChainRow[] rows =
[
    new(100m, "CE", "X100CE", "1", null, openInterest: 200m, volume: 5m, null, null, null, null, null),
    new(100m, "PE", "X100PE", "2", null, openInterest: 300m, volume: 7m, null, null, null, null, null),
];
Console.WriteLine($"PCR {Analytics.Pcr(rows)}, by volume {Analytics.Pcr(rows, "volume")}"); // 1.5, 1.4
Console.WriteLine($"Max pain {Analytics.MaxPain(rows)?.Strike}"); // 100
Console.WriteLine(Analytics.ClassifyBuildup(1.5m, 200m)); // LONG_BUILDUP

// A stream snapshot holds wire text: lp last price, c previous close, oi and poi open interest.
var snapshot = new Dictionary<string, string> { ["lp"] = "101.5", ["c"] = "100", ["oi"] = "1200", ["poi"] = "1000" };
BuildupReading fromStream = Analytics.BuildupFromSnapshot(snapshot);
Console.WriteLine($"{fromStream.State} price {fromStream.PriceChange} oi {fromStream.OiChange} ({fromStream.Basis})");

if (args.Length < 2)
{
    Console.WriteLine("Pass an option's trading symbol and a strike for a live snapshot.");
    return 0;
}

await using var client = TradeSmart.FromEnv();
OptionChainSnapshot chain = await client.OptionChainSnapshotAsync(Exchange.NFO, args[0], args[1], count: 5);
Console.WriteLine($"{chain.Rows.Count} contracts at {chain.FetchedAt:HH:mm:ss}; not quoted: {string.Join(", ", chain.Missing)}");
foreach (ChainRow row in chain.Rows)
{
    Console.WriteLine($"  {row.Strike,8} {row.OptionType} last {row.LastPrice} oi {row.OpenInterest} volume {row.Volume}");
}

Console.WriteLine($"PCR {chain.Pcr()}, by volume {chain.Pcr("volume")}");
if (chain.MaxPain() is { } pain)
{
    Console.WriteLine($"Max pain {pain.Strike}");
}

ChainRow? first = chain.Rows.Count > 0 ? chain.Rows[0] : null;
if (first is not null)
{
    BuildupReading reading = await client.BuildupAsync(Exchange.NFO, first.Token);
    Console.WriteLine($"{first.Tradingsymbol}: {reading.State} price {reading.PriceChange} oi {reading.OiChange} ({reading.Basis})");
}

return 0;

// Read-only: a live NIFTY option chain on the stream for 60 seconds. It sends no REST request: the
// contracts come from the script master, the values from touchline ticks.
//
//   dotnet run --project examples/LiveOptionChainExample
//
// "NSE|26000" stands for the underlying index's instrument key; check yours in the script master.
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

await using var stream = TradeSmartStream.FromEnv();
await stream.StartAsync();

var parameters = new OptionChainParams
{
    Underlying = "NSE|26000", // no strike: centre on the underlying's first price
    Count = 5, // listed strikes on each side
    AutoRecenter = true,
};
await using LiveOptionChain chain = await stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters);
Console.WriteLine($"{chain.Symbol} expiry {chain.Expiry:yyyy-MM-dd}");

for (int i = 0; i < 6; i++)
{
    await Task.Delay(TimeSpan.FromSeconds(10));
    Console.WriteLine($"Centre {chain.Centre}");
    foreach (ChainRow row in chain.Rows())
    {
        Console.WriteLine($"  {row.Strike,8} {row.OptionType} last {row.LastPrice} bid {row.Bid} ask {row.Ask} oi {row.OpenInterest}");
    }
}

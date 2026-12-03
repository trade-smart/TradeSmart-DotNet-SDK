// Read-only: your profile, funds, positions, holdings and today's orders.
//
//   dotnet run --project examples/ReadAccount
//
// Uses the saved login (any TradeSmart SDK's login command) or TRADESMART_CLIENT_ID and
// TRADESMART_ACCESS_TOKEN. Nothing here changes your account.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Models;

await using var client = TradeSmart.FromEnv();

UserDetails profile = await client.ProfileAsync();
Console.WriteLine($"{profile.Uname} ({profile.UserId})");

Limits limits = await client.MarginsAsync();
Console.WriteLine($"Cash {limits.Cash}, margin used {limits.Marginused}");

IReadOnlyList<Position> positions = await client.PositionsAsync();
foreach (Position p in positions.Where(p => p.NetQuantity is not null and not 0))
{
    Console.WriteLine($"Position {p.Tradingsymbol}: {p.NetQuantity} @ {p.Netavgprc}");
}

IReadOnlyList<Holding> holdings = await client.HoldingsAsync();
Console.WriteLine($"{holdings.Count} holdings");

IReadOnlyList<Order> orders = await client.OrdersAsync();
foreach (Order o in orders.Take(10))
{
    Console.WriteLine($"Order {o.OrderId} {o.Tradingsymbol} {o.Status?.Wire} tag={o.Tag}");
}

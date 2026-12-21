// FOR A TEST ACCOUNT ONLY. Places one LIMIT buy far below the market, reads its status, then cancels it.
//
//   dotnet run --project examples/PlaceAndCancelTestAccount            (a dry run: prints the order)
//   dotnet run --project examples/PlaceAndCancelTestAccount -- --place (sends it: a test account only)
//
// The price is 30% below the last price, rounded to the tick, so the order should rest unfilled. It
// is never a MARKET order. An unknown outcome is reconciled by the order's tag, never by sending again.
//
// Try it in the sandbox first (TradeSmart's test environment, not your live account): run
// `dnx TradeSmart.Tool login --sandbox` once, then run this with TRADESMART_ENVIRONMENT=sandbox set in the
// same shell (see docs/sandbox.md). The first line it prints names the environment.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

const string Symbol = "SBIN-EQ";
const string Token = "3045"; // SBIN-EQ's NSE token
bool place = args.Contains("--place");

await using var client = TradeSmart.FromEnv();
// Before anything is sent: which account the order goes to.
Console.WriteLine($"Environment: {client.Environment} (REST {client.Config.BaseUrl})");
var quote = await client.QuoteAsync(Exchange.NSE, Token);
if (quote.LastPrice is not { } last || quote.TickSize is not { } tick)
{
    Console.Error.WriteLine("No last price or tick size; try during market hours.");
    return 1;
}

string tag = "example-" + Guid.NewGuid().ToString("N")[..8];
var order = new PlaceOrderParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = Symbol,
    Quantity = 1,
    TransactionType = TransactionType.BUY,
    Product = Product.CNC,
    OrderType = OrderType.LIMIT,
    Price = Prices.RoundToTick(last * 0.7m, tick), // far below the market
    Tag = tag,
};
Console.WriteLine($"Order: BUY 1 {Symbol} LIMIT {order.Price} tag {tag} (last price {last})");
if (!place)
{
    Console.WriteLine("Dry run. Pass --place to send it (a test account only).");
    return 0;
}

string orderId;
try
{
    orderId = await client.PlaceOrderAsync(order);
}
catch (OrderRejectedException e)
{
    Console.Error.WriteLine("Rejected: " + e.Emsg);
    return 1;
}
catch (Exception e) when (e is OrderStatusUnknownException or OperationCanceledException)
{
    var found = (await client.OrdersAsync()).FirstOrDefault(o => o.Tag == tag);
    Console.Error.WriteLine(found is null
        ? "Outcome unknown and not in the order book yet: check it before doing anything else."
        : $"Outcome unknown, but the order exists: {found.OrderId}. Cancel it from the order book.");
    return 1;
}

Console.WriteLine($"Accepted: {orderId}");
await Task.Delay(TimeSpan.FromSeconds(2));
var row = (await client.OrdersAsync()).FirstOrDefault(o => o.OrderId == orderId);
Console.WriteLine($"Status: {row?.Status?.Wire ?? "not in the order book yet"}");

await client.CancelOrderAsync(orderId);
Console.WriteLine("Cancel requested; the order book shows the final state.");
return 0;

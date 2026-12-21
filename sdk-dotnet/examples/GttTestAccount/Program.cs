// FOR A TEST ACCOUNT ONLY. Places a GTT that buys 1 share if the last price falls 40% (far from the
// market, so it should not fire), lists the pending GTTs, then cancels it.
//
//   dotnet run --project examples/GttTestAccount            (a dry run)
//   dotnet run --project examples/GttTestAccount -- --place (sends it: a test account only)
//
// A GTT whose condition is already true fires at once and places a real order: the trigger here is
// computed from the last price. A LIMIT order, never MARKET.
//
// Try it in the sandbox first (TradeSmart's test environment, not your live account): run
// `dnx TradeSmart.Tool login --sandbox` once, then run this with TRADESMART_ENVIRONMENT=sandbox set in the
// same shell (see docs/sandbox.md). The first line it prints names the environment.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

bool place = args.Contains("--place");
await using var client = TradeSmart.FromEnv();
// Before anything is sent: which account the order goes to.
Console.WriteLine($"Environment: {client.Environment} (REST {client.Config.BaseUrl})");
var quote = await client.QuoteAsync(Exchange.NSE, "1660"); // ITC-EQ's NSE token
if (quote.LastPrice is not { } last || quote.TickSize is not { } tick)
{
    Console.Error.WriteLine("No last price or tick size; try during market hours.");
    return 1;
}

decimal trigger = Prices.RoundToTick(last * 0.6m, tick);
string tag = "gtt-" + Guid.NewGuid().ToString("N")[..8];
var gtt = new PlaceGttParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "ITC-EQ",
    AlertType = GttAlertType.LTP_BELOW,
    TriggerValue = trigger,
    Quantity = 1,
    TransactionType = TransactionType.BUY,
    Product = Product.CNC,
    OrderType = OrderType.LIMIT,
    Price = trigger,
    Tag = tag,
};
Console.WriteLine($"GTT: BUY 1 ITC-EQ when the last price < {trigger} (now {last}), tag {tag}");
if (!place)
{
    Console.WriteLine("Dry run. Pass --place to send it (a test account only).");
    return 0;
}

string alertId;
try
{
    alertId = await client.PlaceGttAsync(gtt);
}
catch (OrderStatusUnknownException)
{
    Console.Error.WriteLine($"Outcome unknown: look for tag {tag} in PendingGtts() before anything else.");
    return 1;
}

foreach (Gtt pending in await client.PendingGttsAsync())
{
    Console.WriteLine($"Pending {pending.AlertId} {pending.Tradingsymbol} {pending.AlertType?.Wire} {pending.TriggerValue} {pending.Tag}");
}

await client.CancelGttAsync(alertId);
Console.WriteLine($"Cancelled {alertId}");
return 0;

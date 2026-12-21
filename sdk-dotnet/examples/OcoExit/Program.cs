// FOR A TEST ACCOUNT ONLY. Protects a long position of 1 ITC-EQ share with an OCO exit (a stop-loss
// 40% below the market and a target 60% above it, so neither should fire), reads it back, then cancels
// it.
//
//   dotnet run --project examples/OcoExit            (a dry run)
//   dotnet run --project examples/OcoExit -- --place (sends it: a test account only)
//
// A trigger already crossed may fire at once and send a real order. LIMIT legs only, never MARKET.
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

decimal stop = Prices.RoundToTick(last * 0.6m, tick);
decimal target = Prices.RoundToTick(last * 1.6m, tick);
var oco = new PlaceOcoParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "ITC-EQ",
    TransactionType = TransactionType.SELL, // a SELL OCO exits a long position
    Quantity = 1,
    Product = Product.CNC,
    StopLoss = new OcoLeg { TriggerValue = stop, Price = stop },
    Target = new OcoLeg { TriggerValue = target, Price = target },
    Tag = "oco-" + Guid.NewGuid().ToString("N")[..8],
};
Console.WriteLine($"OCO: SELL 1 ITC-EQ, stop-loss {stop}, target {target} (now {last})");
if (!place)
{
    Console.WriteLine("Dry run. Pass --place to send it (a test account only).");
    return 0;
}

string alertId;
try
{
    alertId = await client.PlaceOcoAsync(oco);
}
catch (OrderStatusUnknownException)
{
    Console.Error.WriteLine("Outcome unknown: check PendingGtts() for an ITC-EQ OCO before anything else.");
    return 1;
}

foreach (Gtt row in (await client.PendingGttsAsync()).Where(g => g.IsOco && g.AlertId == alertId))
{
    Console.WriteLine($"{row.AlertId}: stop-loss {row.StopLoss?.TriggerValue}, target {row.Target?.TriggerValue}");
}

try
{
    await client.CancelOcoAsync(alertId);
    Console.WriteLine($"Cancelled {alertId}");
}
catch (OrderRejectedException e)
{
    Console.Error.WriteLine("Refused (already gone?): " + e.Message);
}

return 0;

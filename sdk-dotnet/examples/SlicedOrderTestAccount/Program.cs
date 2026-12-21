// FOR A TEST ACCOUNT ONLY. A large NFO order sent as freeze-limit slices, at a LIMIT price far below
// the market; the slices placed are then cancelled. After an unknown outcome or Ctrl+C nothing is
// cancelled: the program reports what it knows and you check Orders() for the tag.
//
//   dotnet run --project examples/SlicedOrderTestAccount -- YOUR_NFO_FUTURE_SYMBOL QUANTITY            (dry run)
//   dotnet run --project examples/SlicedOrderTestAccount -- YOUR_NFO_FUTURE_SYMBOL QUANTITY --place    (sends it)
//
// QUANTITY is in units, a whole number of lots. The price is 50% below the last price, rounded to the
// tick; never a MARKET order. Cancelling the run (Ctrl+C) stops further slices; the ids placed so far
// are in the exception's Data.
//
// Try it in the sandbox first (TradeSmart's test environment, not your live account): run
// `dnx TradeSmart.Tool login --sandbox` once, then run this with TRADESMART_ENVIRONMENT=sandbox set in the
// same shell (see docs/sandbox.md). The first line it prints names the environment.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

string[] values = [.. args.Where(a => a != "--place")];
if (values.Length != 2 || !long.TryParse(values[1], out long quantity))
{
    Console.Error.WriteLine("Usage: SlicedOrderTestAccount <NFO future symbol> <quantity> [--place]");
    return 2;
}

string symbol = values[0];
bool place = args.Contains("--place");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await using var client = TradeSmart.FromEnv();
// Before anything is sent: which account the order goes to.
Console.WriteLine($"Environment: {client.Environment} (REST {client.Config.BaseUrl})");
var match = (await client.SearchInstrumentsAsync(symbol)).FirstOrDefault(m => m.Exchange == "NFO" && m.Tradingsymbol == symbol);
if (match?.Token is not { } token)
{
    Console.Error.WriteLine("Symbol not found on NFO.");
    return 1;
}

var quote = await client.QuoteAsync(Exchange.NFO, token);
if (quote.LastPrice is not { } last || quote.TickSize is not { } tick)
{
    Console.Error.WriteLine("No last price or tick size; try during market hours.");
    return 1;
}

string tag = "slices-" + Guid.NewGuid().ToString("N")[..8];
var order = new PlaceSlicedOrderParams
{
    Exchange = Exchange.NFO,
    Tradingsymbol = symbol,
    Quantity = quantity,
    TransactionType = TransactionType.BUY,
    Product = Product.NRML,
    OrderType = OrderType.LIMIT,
    Price = Prices.RoundToTick(last * 0.5m, tick), // far below the market: a test account only
    Tag = tag,
};
Console.WriteLine($"Sliced order: BUY {quantity} {symbol} LIMIT {order.Price} tag {tag}");
if (!place)
{
    Console.WriteLine("Dry run. Pass --place to send it (a test account only).");
    return 0;
}

try
{
    SlicedOrderResult result = await client.PlaceSlicedOrderAsync(order, cts.Token);
    Console.WriteLine($"Slices {string.Join('+', result.SliceQuantities)}; placed {result.OrderIds.Count}, unsent {result.UnsentQuantity}");
    if (result.Error is { } error)
    {
        Console.Error.WriteLine("Stopped: " + error.Message);
    }

    foreach (string id in result.OrderIds)
    {
        await client.CancelOrderAsync(id);
    }

    return result.Complete ? 0 : 1;
}
catch (OrderStatusUnknownException e)
{
    Console.Error.WriteLine($"A slice's outcome is unknown; placed before it: {string.Join(',', e.SlicedResult?.OrderIds ?? [])}.");
    Console.Error.WriteLine($"Check Orders() for tag {tag} before doing anything else.");
    return 1;
}
catch (OperationCanceledException e)
{
    Console.Error.WriteLine($"Cancelled: {e.Data[SlicedOrderData.NoteKey]}. Check Orders() for tag {tag}.");
    return 1;
}

# Orders

Placing, modifying, cancelling and exiting orders with the TradeSmart SDK for .NET; sliced orders;
GTT (good till triggered) and OCO (target and stop-loss) orders; how to read an order's status; and
how to recover safely when the network fails at the wrong moment. New to the SDK? Start with
[Your first order in 10 minutes](getting-started.md).

Every code block on this page uses real SDK calls with placeholder values, and **running one that
places, modifies or cancels an order changes your real account**: run them on a test account only,
with prices far from the market. `client` is a `TradeSmart`; the usings are those listed in the
[guide's introduction](README.md#about-the-code-on-these-pages).

## The order calls

| Call | What it does | Returns |
| --- | --- | --- |
| `PlaceOrder(parameters)` | New order (`PlaceOrder`) | the order id |
| `ModifyOrder(orderId, parameters)` | Change price, quantity, type or trigger of an open order (`ModifyOrder`) | the order id |
| `CancelOrder(orderId)` | Cancel an open order (`CancelOrder`) | the order id |
| `ExitOrder(orderId, product)` | Exit a cover (`CO`) or bracket (`BO`) order (`ExitSNOOrder`) | the order id |
| `OrderMargin(parameters)` | The margin an order would need (`GetOrderMargin`); a read, nothing is placed | an `OrderMargin` |
| `PlaceSlicedOrder(parameters)` | One large order as freeze-limit slices ([Sliced orders](#sliced-orders)) | a `SlicedOrderResult` |
| `PlaceGtt` / `ModifyGtt` / `CancelGtt` | GTT orders ([GTT orders](#gtt-orders)) | the alert id (a `string`) |
| `PlaceOco` / `ModifyOco` / `CancelOco` | OCO (target and stop-loss) orders ([OCO orders](#oco-orders)) | the alert id (a `string`) |

Each has an `Async` twin (`PlaceOrderAsync`, ...) returning a `Task` of the same type, and every
form takes an optional trailing `CancellationToken`
([Threads, UI programs and cancellation](threads-and-cancellation.md)).

**An acknowledgement is not an execution.** Each call returns once TradeSmart's order system has
_accepted the request_. Whether the order is open, filled, cancelled or rejected by the exchange is
confirmed with `OrderHistory(orderId)`, `Orders()` or live order updates on the
[stream](streaming.md).

Required values that identify the order (`orderId`) are positional; everything else goes into one
parameters record built with an object initializer (`new PlaceOrderParams { ... }`). A property name
the SDK does not know does not compile, so a typo such as `Triggerprice` cannot silently drop your
stop price. The properties are not C# `required`: the call validates the values before anything is
sent, and a missing one is a `RequestValidationException` naming the wire key. A parameters record is
immutable and can be reused, or copied with `with`.

### Place

```csharp
string orderId = client.PlaceOrder(new PlaceOrderParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "SBIN-EQ",
    Quantity = 1, // trade units (NFO: units, not lots)
    TransactionType = TransactionType.BUY,
    Product = Product.CNC,
    OrderType = OrderType.LIMIT,
    Price = "250.05", // far from the market; see "Prices and quantities"
    Validity = Validity.DAY, // the default
    Tag = "mystrat-0001", // unique per order; see Recovery
});
Console.WriteLine(orderId);
```

The enum properties take the static member (`Exchange.NSE`) or the wire word as a string (`"NSE"`,
`"CNC"`, `"BUY"`, `"LMT"`), which converts implicitly. Optional properties: `TriggerPrice`,
`DisclosedQuantity`, `Amo`, `Tag`, `BookLossPrice`, `BookProfitPrice`, `TrailPrice`,
`MarketProtection`, `AlgoId`.

### Modify

```csharp
client.ModifyOrder("THE_ORDER_ID", new ModifyOrderParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "SBIN-EQ",
    Quantity = 1,
    Price = 250.10m, // still far from the market
    OrderType = OrderType.LIMIT,
    Product = Product.CNC,
    Tag = "mystrat-0001",
});
```

`ModifyOrder` replaces the order: send the exchange, symbol, quantity, price, order type and product
again, as TradeSmart requires.

### Cancel and exit

```csharp
client.CancelOrder("THE_ORDER_ID");
client.ExitOrder("THE_CO_OR_BO_ORDER_ID", Product.CO); // only for CO and BO orders
```

Order ids are `string`s, so ids such as `"00022"` keep their zeros.

### Cover and bracket orders

A cover order (`Product.CO`) needs `BookLossPrice`; a bracket order (`Product.BO`) needs
`BookLossPrice` and `BookProfitPrice`; `TrailPrice` is optional on both.

### After-market orders (AMO)

Set `Amo = true`. It is always sent (`Yes` or `No`).

### Margin before you order

```csharp
OrderMargin margin = client.OrderMargin(new OrderMarginParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "SBIN-EQ",
    Quantity = 1,
    Price = "500.05",
    Product = Product.CNC,
    TransactionType = TransactionType.BUY,
    OrderType = OrderType.LIMIT,
});
Console.WriteLine($"Order margin {margin.Ordermargin}");
```

## Prices and quantities

Every price property (`Price`, `TriggerPrice`, `BookLossPrice`, `BookProfitPrice`, `TrailPrice`,
`MarketProtection`, a GTT's `TriggerValue`, an OCO leg's prices) is a `PriceInput`, which converts
implicitly from four kinds of value. What reaches the wire:

| You pass | Sent as | Example |
| --- | --- | --- |
| `decimal` | its text, trailing zeros kept, never scientific notation | `101.10m` is `101.10` |
| `string` | its own digits, as plain decimal text (surrounding spaces dropped) | `"2001.00"` is `2001.00`; `"1e2"` is `100` |
| `long` or `int` | the integer's text | `2000` is `2000` |
| `double` | its **shortest round-trip text** | `101.1` is `101.1`; `2000.0` is `2000` |

- **The wire text never depends on the machine's culture.** On a Hindi, German or Arabic Windows
  locale `101.10m` is still sent as `101.10`, never `101,10` or with other digits.
- **A `double` is never sent as a binary expansion or in scientific notation.** But `0.1 + 0.2` is
  `0.30000000000000004`, which is not on any tick grid and will be refused: round computed prices
  with `Prices.RoundToTick(price, tickSize)`, which returns a `decimal` on the tick grid. `NaN` and
  the infinities are refused (`RequestValidationException`, type `finite_number`), and so is a
  `double` beyond the range or precision of `decimal` (type `decimal_parsing`).
- **The text grammar is strict:** ASCII digits, an optional sign, fraction and exponent (within
  ±1000). A thousands separator (`"2_000"`, `"1,5"`), non-ASCII digits, `"NaN"` and `"Infinity"` are
  refused with `RequestValidationException` (type `decimal_parsing`) naming the field.
- Prices in responses are `decimal?`. `decimal` equality ignores scale (`1.5m == 1.50m`); a whole
  model record also compares its `Raw`, where numbers are exact text (`2.50` is not `2.5`), so compare
  the price properties, not whole records.

`Quantity` and `DisclosedQuantity` are `long`.

```csharp
decimal tick = 0.05m;
decimal limit = Prices.RoundToTick(1584.45m * 0.8m, tick); // 1267.55: 20% below, on the tick grid
var parameters = new PlaceOrderParams
{
    Exchange = "NSE",
    Tradingsymbol = "INFY-EQ",
    Quantity = 1,
    TransactionType = "BUY",
    Product = "CNC",
    OrderType = "LMT",
    Price = limit,
    Tag = "infy-0001",
};
Console.WriteLine(parameters); // the type and the names of the set properties, never a price or symbol
```

## Validation before sending

These mistakes throw **before anything is sent**: a `RequestValidationException` whose `Errors` list
the wire key and a reason, never the value.

| Rule | Applies to |
| --- | --- |
| `Quantity` is at least 1; prices, trigger and leg prices are not negative | place, modify, margin |
| `LIMIT` and `SL` need `Price` greater than 0 | place, modify |
| A market type without a price is sent with price `"0"`; a blank text price is refused | place, modify |
| `SL` and `SL_M` need `TriggerPrice` greater than 0; `TriggerPrice` is allowed on those two only | place, modify |
| Cover order needs `BookLossPrice`; bracket order needs `BookLossPrice` and `BookProfitPrice` | place |
| `BookProfitPrice` only on bracket orders; `BookLossPrice` and `TrailPrice` only on `CO` and `BO` | place, modify |
| `MTF` is not allowed on `MCX` | place |
| `DisclosedQuantity` is between 0 and `Quantity` | place |
| `Exchange`, `Product`, `TransactionType`, `OrderType`, `Validity` are set and valid | place, modify, margin |
| `orderId` is a non-empty string | modify, cancel, exit |
| The exit product is `CO` or `BO` | exit |

```csharp
try
{
    client.PlaceOrder(new PlaceOrderParams { Exchange = Exchange.NSE, Tradingsymbol = "SBIN-EQ" });
}
catch (RequestValidationException e)
{
    foreach (FieldError error in e.Errors)
    {
        Console.WriteLine($"{string.Join('.', error.Loc)}: {error.Type}"); // the wire key, never a value
    }
}
```

**MARKET orders are refused for API orders.** TradeSmart does not accept `MARKET` orders placed
through the API: `PlaceOrder` throws `OrderRejectedException` (a message such as
`MKT Order type not allowed for API order`) and nothing is placed. To buy or sell at the market, send
a `LIMIT` order at a price that trades now, rounded to the tick with `Prices.RoundToTick`. The SDK
itself does not block `MARKET`, so your code keeps working unchanged if TradeSmart allows it later.
Symbols containing `&`, `+` or `%` (for example `M&M-EQ`) are encoded for you: pass them unescaped.

### Price-band refusals

An order whose price is outside the exchange's price band (LPP) or circuit limits is refused with
a `PriceBandException`, a subtype of `OrderRejectedException` with the same properties (`Emsg`,
`Endpoint`, `HttpStatus`, `RequestTime`, `Raw`). `PlaceOrder`, `PlaceMultiOrder` (through
`Request`), `ModifyOrder` and `ExitOrder` throw it when `Emsg` holds one of the markers
`LPP RANGE`, `BEYOND LPP LIMIT`, `CHECK CIRCUIT LIMIT` or `BEYOND CIRCUIT LIMITS` (ASCII letter case
ignored). Nothing was placed and nothing is resent; code that catches `OrderRejectedException` or
`ApiException` still catches it. A slice of `PlaceSlicedOrder` refused this way is recorded as the
result's `Error`.

```csharp
try
{
    string id = await client.PlaceOrderAsync(new PlaceOrderParams
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "SBIN-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Price = "250.05",
    });
}
catch (PriceBandException e)
{
    Console.Error.WriteLine("Price band: " + e.Emsg); // re-price before sending again
}
catch (OrderRejectedException e)
{
    Console.Error.WriteLine("Rejected: " + e.Emsg);
}
```

When a refusal comes after an acknowledged place, the order book's `RejectReason` carries the same
texts; `Rejections.Kind` classifies it (`"price_band"`, else `null`; it never throws):

```csharp
foreach (Order order in await client.OrdersAsync())
{
    if (Rejections.Kind(order.RejectReason) == "price_band")
    {
        Console.WriteLine($"{order.OrderId}: outside the price band");
    }
}
```

## Order status lifecycle

Every order has a `Status` (`OrderStatus?`):

| Status | Meaning | Final? |
| --- | --- | --- |
| `PENDING` | Order accepted; awaiting further exchange events | no |
| `OPEN` | Open and working at the exchange | no |
| `TRIGGER_PENDING` | Waiting for its trigger (stop-loss orders) | no |
| `COMPLETE` | Fully executed | **yes** |
| `CANCELED` | Cancelled | **yes** |
| `REJECTED` | Rejected by risk checks or the exchange (`RejectReason` says why) | **yes** |

Treat only `COMPLETE`, `CANCELED` and `REJECTED` as final, and do not rely on a particular sequence of
states. A partly executed order is not final: read `FilledQuantity` and `AveragePrice`. `OrderStatus`
is an **open enum**: a `readonly record struct`, not a C# `enum`, so a status word TradeSmart adds
later is kept (`IsKnown` is `false`, `Wire` holds the text) instead of failing. Compare with `==`
(`order.Status == OrderStatus.OPEN`); a `switch` uses the `when` form or `Wire`.

`OrderHistory(orderId)` returns one `OrderHistoryEntry` per state change (an empty list when
TradeSmart does not know the id yet). TradeSmart does not document their order. For the **current**
status read the order's row in `Orders()`, which has exactly one row per order.

```csharp
OrderStatus[] finalStates = [OrderStatus.COMPLETE, OrderStatus.CANCELED, OrderStatus.REJECTED];
string orderId = "THE_ORDER_ID";
Order? row = null;
for (int i = 0; i < 30; i++)
{
    row = (await client.OrdersAsync()).FirstOrDefault(o => o.OrderId == orderId);
    if (row?.Status is { } status && finalStates.Contains(status))
    {
        break;
    }

    await Task.Delay(TimeSpan.FromSeconds(1));
}

Console.WriteLine(row is null ? "not found" : row.Status?.Wire);
```

For a running strategy prefer live order updates (`SubscribeOrders()` on the [stream](streaming.md))
to polling.

## Recovery: tag every order, never resend blindly

The SDK **never retries** a `PlaceOrder`, `PlaceMultiOrder`, `ModifyOrder`, `CancelOrder`,
`ExitSNOOrder`, GTT write (`PlaceGTTOrder`, `ModifyGTTOrder`, `CancelGTTOrder`), OCO write
(`PlaceOCOOrder`, `ModifyOCOOrder`, `CancelOCOOrder`) or iceberg write request, sends each at most
once (never re-sent on a reused connection, never with `Expect: 100-continue`), and never follows an
HTTP redirect. When a request may have reached TradeSmart but no definitive answer came back (a read
timeout, a connection dropped after sending, a gateway error page, an unreadable answer) the call
throws **`OrderStatusUnknownException`**. The order may exist.

**A cancelled `CancellationToken` after the request was handed over** is not an SDK exception: the
call throws `OperationCanceledException`, logs the outcome `unknown` with a WARNING, and never resends
the order. Handle it exactly like `OrderStatusUnknownException`: check `Orders()` (a GTT or OCO:
`PendingGtts()`) before sending anything again
([Threads, UI programs and cancellation](threads-and-cancellation.md)).

A failure that provably happened _before_ sending (cannot connect, connect timeout, no free
connection) throws `NetworkException` or `RequestTimeoutException` instead: nothing was sent, so
trying again is safe.

**Tag every order.** Pass a short `Tag` that is unique per order. It is sent as TradeSmart's
`remarks` field and comes back as `Order.Tag`, `OrderHistoryEntry.Tag` and `OrderUpdate.Tag`.

```csharp
string tag = "mystrat-" + Guid.NewGuid().ToString("N")[..8];
string? orderId = null;
try
{
    orderId = await client.PlaceOrderAsync(new PlaceOrderParams
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "SBIN-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Price = "250.05",
        Tag = tag,
    });
}
catch (OrderRejectedException e)
{
    Console.Error.WriteLine("Rejected: " + e.Emsg); // definite: nothing to reconcile
}
catch (Exception e) when (e is OrderStatusUnknownException or OperationCanceledException)
{
    for (int i = 0; i < 5 && orderId is null; i++) // the order book can lag a little
    {
        orderId = (await client.OrdersAsync()).FirstOrDefault(o => o.Tag == tag)?.OrderId;
        if (orderId is null)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    // Found: it exists, follow it and do NOT place it again. Not found: alert a human.
    Console.Error.WriteLine(orderId is null ? $"Outcome unknown; {tag} not found yet" : $"Found {orderId}");
}
```

Rules that keep you out of duplicate orders:

1. Never wrap an order call in your own retry loop (and no retry policy library around it).
2. After `OrderStatusUnknownException` (or an `OperationCanceledException` after sending), look for
   the tag **before** deciding anything. Found: the order exists, follow it. Not found: look again a
   little later; place a new order only when you are sure the first one does not exist (and give it
   a **new** tag).
3. The same applies to modify and cancel: read `OrderHistory()` to see whether the change happened.
4. After a stream reconnect, call `Orders()` and `Positions()`: updates sent while the stream was
   down are not replayed.

## Rate limits

TradeSmart documents `PlaceOrder` at 30 per second and 600 per minute, but most client accounts are
limited to **10 orders per second**; a higher rate needs an exchange-approved strategy with an algo
ID. The SDK enforces 10 per second by default, per client, so use one client per account and process
(a client is thread-safe: share it between threads and tasks). TradeSmart allows **600 order calls
per user per minute, modifications and cancellations included** (its vendor, 2026-12-05; before that
production refused above 200), and the default per-minute cap is **600** per rolling 60 seconds.
`PlaceOrder`, `PlaceMultiOrder`, `ModifyOrder`, `CancelOrder` and `ExitOrder` share one limit, the
`orders` group, in both windows: a modify, cancel or exit in a heavy burst waits or is refused like a
place. GTT, OCO and iceberg calls are not counted. An account the vendor has not moved to 600 still
gets server refusals above its own limit: lower `OrderRateLimitPerMinute` for it. In the default
`"wait"` mode an order call waits for a free slot for at most `OrderRateLimitMaxWait` (1 second); if it
would have to wait longer it throws `RateLimitException` and is **not sent**, so a stale order is never
placed late. With `RateLimitMode = "raise"` it throws at once. The message names the window that
refused, for example `client-side rate limit for orders (10 per second)`. A strategy that cancels in a
hurry (a risk exit) must handle `RateLimitException` on `CancelOrder` and `ExitOrder`; `RetryAfter` is
a `TimeSpan?`. `PlaceSlicedOrder` checks the minute room before its first slice, counting the modifies
and cancels already sent. Details: [Configuration](configuration.md#rate-limits-and-retries).

### Algo ID

An exchange-approved algo ID is set once in the configuration and sent on every `PlaceOrder` and
`ModifyOrder`; a call can override it with its own `AlgoId`. A rate above 10 per second needs one.

```csharp
var config = new ClientConfig { AlgoId = "YOUR_ALGO_ID", OrderRateLimitPerSecond = 20 };
using var algoClient = TradeSmart.FromEnv(config);
Console.WriteLine(algoClient.Config.AlgoId);
```

## Sliced orders

An order larger than the exchange's freeze quantity must be sent in slices. `PlaceSlicedOrder` takes
every `PlaceOrder` property plus `MaxSliceQuantity` and `MaxSlices` (default 25). `Quantity` is in
trade units, a whole multiple of the lot size, on every exchange. It reads the lot size from the
script master and the freeze quantity from `SecurityInfo()`, plans the slices and sends them one
after another through the `PlaceOrder` path (never retried, paced by the order rate limit); a
quantity within one slice goes out as one order.

```csharp
try
{
    SlicedOrderResult result = await client.PlaceSlicedOrderAsync(new PlaceSlicedOrderParams
    {
        Exchange = Exchange.NFO,
        Tradingsymbol = "NIFTY26DECFUT",
        Quantity = 3510,
        TransactionType = TransactionType.BUY,
        Product = Product.NRML,
        OrderType = OrderType.LIMIT,
        Price = "10000.00", // a test account only: far below the market
        Tag = "slices-0001",
    });
    Console.WriteLine($"{result.Complete} {string.Join(',', result.OrderIds)} {result.UnsentQuantity}");
    if (result.Error is { } error)
    {
        Console.Error.WriteLine(error.Message); // a definite stop
    }
}
catch (OrderStatusUnknownException e)
{
    // One slice is ambiguous: SlicedResult lists the slices placed before it.
    // Read Orders() for the tag before sending anything again.
    Console.Error.WriteLine(e.SlicedResult is { } soFar ? string.Join(',', soFar.OrderIds) : "unknown");
}
```

Problems that can be found before anything is sent throw first: `ArgumentException` for the
contract, lot size, freeze quantity, quantity or slice limits; `RequestValidationException` for a bad
order parameter; `ConfigurationException` when the rate-limit settings would stop the order
part-way; `RateLimitException` when the current minute has no room for all the slices. Messages name
settings by the contract's snake_case names (`max_slices`, `order_rate_limit_per_minute`).

Sending stops at the first failure. A definite one comes back as a result with `Complete` false and
`Error` set, with the slices placed so far; an ambiguous one throws `OrderStatusUnknownException`
carrying `SlicedResult`.

**Cancelling a sliced order** stops further slices. The `OperationCanceledException` passes through
unchanged, with two entries in its `Exception.Data`: `SlicedOrderData.NoteKey` (a `string` listing the
order ids placed and the unsent quantity) and `SlicedOrderData.SlicedResultKey` (the partial
`SlicedOrderResult`). A slice that was being sent at that moment may still be placed (its outcome
line is `accepted` or `unknown`; it is never resent), so check `Orders()` (every slice carries your
`Tag`) before sending anything again. **Await the task** to see those entries: `.Wait()` and
`.Result` on a cancelled task throw an `AggregateException` with a new exception, without them. To bound a sliced order in time,
cancel its token (`CancellationTokenSource.CancelAfter`); `Task.WaitAsync(timeout)` only stops your
wait, not the slices
([Threads, UI programs and cancellation](threads-and-cancellation.md#sliced-orders)).

## GTT orders

A GTT (good till triggered) order is held on TradeSmart's server as an alert. When the value the
alert watches crosses the trigger value, the server places the order. **A GTT whose condition is
already true when it is placed fires at once** and places a real order, so check the last price
first.

| Call | What it does | Returns |
| --- | --- | --- |
| `PlaceGtt(parameters)` | Place a GTT (`PlaceGTTOrder`) | the alert id (`string`) |
| `ModifyGtt(alertId, parameters)` | Replace a pending GTT (send every field again) | the acknowledged alert id |
| `CancelGtt(alertId)` | Cancel a pending GTT | the acknowledged alert id |
| `PendingGtts()` | GTTs waiting for their trigger | `IReadOnlyList<Gtt>` |
| `TriggeredGtts()` | GTTs that fired | `IReadOnlyList<TriggeredGtt>` |
| `GttAlertTypes()` | The enabled alert families, such as `LTP` | `IReadOnlyList<string>` |

```csharp
string alertId = client.PlaceGtt(new PlaceGttParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "ITC-EQ",
    AlertType = GttAlertType.LTP_BELOW, // fires when the last price is below the trigger
    TriggerValue = "200.00", // a test account only: far below the market
    Quantity = 1,
    TransactionType = TransactionType.BUY,
    Product = Product.CNC,
    OrderType = OrderType.LIMIT,
    Price = "200.00",
    Tag = "gtt-0001", // required: finds the GTT again after an unknown outcome
    AlertValidity = GttValidity.GTT, // the default; DAY ends it with the trading day
});
foreach (Gtt gtt in client.PendingGtts())
{
    Console.WriteLine($"{gtt.AlertId} {gtt.Tag}");
}

client.CancelGtt(alertId);
```

A `GTT`-validity alert lasts until it triggers or is cancelled, at most 365 days or the contract
expiry. The alert types are the `GttAlertType` members (`LTP_ABOVE`, `LTP_BELOW`,
`CHANGE_PERCENT_ABOVE`, ...); a percentage-change trigger may be negative. A GTT order's product is
`CNC`, `NRML` or `CO`, on NSE, NFO, BSE, BFO or MCX. `Validity` (the order's) defaults to `DAY` and
`AlertValidity` (the GTT's own) to `GTT` on `PlaceGtt`; **`ModifyGtt` has no defaults** for either:
pass both, or the call is refused before sending, so nothing changes by accident. After an unknown
outcome find the GTT by its tag in `PendingGtts()` and never place it again.

`CancelGtt` succeeds on the reply `OI deleted`; an `Invalid Oi` reply to `ModifyGtt` or `CancelGtt`
(observed for an alert that no longer exists, or an already cancelled one) throws
`OrderRejectedException`, decided by that reply alone. On a GTT write, `Not_Ok` is
`OrderRejectedException` too; any other `stat` word, `Ok`, or a reply without an alert id is
`OrderStatusUnknownException`. The OCO alert types (`OCO_BUY`, `OCO_SELL`) are refused by `PlaceGtt`
and `ModifyGtt` before sending: an OCO is placed, changed and cancelled with the OCO calls below.

## OCO orders

An OCO (one cancels the other) order is a **multi-day exit with a target and a stop-loss**, held on
TradeSmart's server as one alert. Two orders wait there against one instrument, each behind its own
trigger value. When the last price reaches one trigger, the server sends that side's order to the
exchange and cancels the other. Nothing reaches the exchange before then. Bracket orders are
intraday only; an OCO can stay for days.

**A trigger that is already crossed when the OCO is placed may fire at once** and send a real order.
The SDK does not read the last price and does not check the triggers against the market: check the
last price first.

| Call | What it does | Returns |
| --- | --- | --- |
| `PlaceOco(parameters)` | Place an OCO (`PlaceOCOOrder`) | the alert id (`string`) |
| `ModifyOco(alertId, parameters)` | Replace a pending OCO (`ModifyOCOOrder`; send every field again) | the acknowledged alert id |
| `CancelOco(alertId)` | Cancel a pending OCO (`CancelOCOOrder`) | the acknowledged alert id |

**Stop-loss and target.** `StopLoss` and `Target` are an `OcoLeg` each:

- `TriggerValue`: the OCO trigger of this side, a number greater than 0, sent as written.
- `OrderType`: `LIMIT` (the default), `MARKET`, `SL` or `SL_M`. **A `MARKET` leg may be refused** by
  the exchange for API orders, as `MARKET` orders are: the SDK sends what it is given, so use `LIMIT`
  legs.
- `Price`: required and greater than 0 for `LIMIT` and `SL`; sent as `0` when unset on `MARKET` and
  `SL_M`.
- `TriggerPrice`: the stop trigger of the **order** the leg sends, required for `SL` and `SL_M` and
  refused for the others. It is not the OCO trigger value.

Both legs share one instrument, one side and one size (an OCO protects one position): `Exchange`
(NSE, NFO, BSE, BFO or MCX), `Tradingsymbol`, `TransactionType`, `Quantity` (trade units, a whole
multiple of the lot size) and `Product` (`CNC`, `NRML` or `CO`). `Tag` is optional: it is sent as each
leg's remarks, but whether the list rows return it is not documented, so match an OCO by its alert
id, or by its symbol, quantity and triggers.

**The side rule** (checked before sending). A BUY OCO closes a short position: the stop-loss trigger
must be above the target trigger. A SELL OCO closes a long position: the stop-loss trigger must be
below the target trigger. Equal triggers are refused (compared as numbers, so `1430.0` equals
`1430`). The SDK always sends the stop-loss as slot `x` and the target as slot `y`, and never swaps
them.

**Validity.** `Validity` is the legs' order validity (`DAY`, `EOS` or `IOC`; default `DAY` on
`PlaceOco`). `AlertValidity` is the OCO's own: `GTT` (the default on `PlaceOco`) keeps it until one
side triggers or it is cancelled, `DAY` ends it with the trading day. **`ModifyOco` has no defaults**
for either: pass both, or the call is refused before sending.

```csharp
// Protect a long position of 10 ITC-EQ shares (a test account only: triggers far from the market).
string alertId = client.PlaceOco(new PlaceOcoParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "ITC-EQ",
    TransactionType = TransactionType.SELL, // a SELL OCO exits a long position
    Quantity = 10,
    Product = Product.CNC,
    StopLoss = new OcoLeg { TriggerValue = "150.00", Price = "149.50" }, // below
    Target = new OcoLeg { TriggerValue = "900.00", Price = "900.00" }, // above
    Tag = "oco-0001",
});
Console.WriteLine(alertId);
client.CancelOco(alertId);
```

**Never retried.** Like the GTT writes, the three OCO calls are each sent at most once. A success
needs the reply `OI created`, `OI replaced` or `OI deleted` with an alert id. An `Invalid Oi` reply to
`ModifyOco` or `CancelOco` throws `OrderRejectedException`, decided by that reply alone; `Not_Ok` is
`OrderRejectedException` too. Any other `stat` word, `Ok`, or a reply without an alert id is unknown,
as is an ambiguous failure: the call throws `OrderStatusUnknownException`, so **check `PendingGtts()`
before acting** and never place it again blindly.

```csharp
try
{
    client.CancelOco("THE_ALERT_ID");
}
catch (OrderRejectedException e)
{
    // Invalid Oi or another refusal (Not_Ok): definite, nothing changed.
    Console.Error.WriteLine("Refused: " + e.Message);
}
catch (OrderStatusUnknownException)
{
    // The cancel may have happened: read PendingGtts() before doing anything else.
    Console.Error.WriteLine("Outcome unknown; check PendingGtts()");
}
```

**Reading back.** An OCO is listed with the GTTs: `PendingGtts()` while it waits, `TriggeredGtts()`
once it fired or was cancelled. On `Gtt` and `TriggeredGtt`, `IsOco` is true for the alert types
`OCO_BUY` and `OCO_SELL`, and `StopLoss` and `Target` each give an `OcoSide` (the `Leg`, an
`OcoLegRow`, and its `TriggerValue`), or `null` on a plain GTT row or an ambiguous one (equal
triggers, a missing leg or trigger). They decide by trigger value and the alert type, never by slot,
so an OCO placed from another front end in either slot order reads correctly. The raw legs and
triggers are `OcoFirst`, `OcoSecond` and `OcoTriggers`.

```csharp
foreach (Gtt gtt in client.PendingGtts().Where(g => g.IsOco))
{
    if (gtt.StopLoss is { } stopLoss && gtt.Target is { } target)
    {
        Console.WriteLine($"{gtt.AlertId} stop-loss {stopLoss.TriggerValue} target {target.TriggerValue}");
    }
}
```

`CancelGtt` and `ModifyGtt` are not for OCOs. A runnable version of this section is the `OcoExit`
example (a test account only).

## Order logging

Each order call writes one Information line to the `tradesmart.orders` logger ([Logging](logging.md)):

```text
PlaceOrder accepted order_id=26110700000001 in 42 ms
```

| Word | Meaning |
| --- | --- |
| `accepted` | TradeSmart acknowledged the request (not a fill; check `Orders()`) |
| `rejected` | TradeSmart answered with an error |
| `unknown` | The outcome is unknown; also one Warning line (`PlaceOrder: order status unknown; check orders() before acting`; a GTT or OCO write names `pending_gtts()`; after a cancellation: `PlaceOrder: outcome unknown - check orders()`) |
| `not_sent` | The request never reached TradeSmart: no or an expired token, the SDK's rate limit, a closed client, a connect failure |

Invalid parameters (`RequestValidationException`, `ArgumentException`) are refused before an order
call starts and log no line, and neither does a cancellation before the request was handed over.
Prices, payloads and tokens are never logged.

## Multi-leg and basket orders

`PlaceMultiOrder` exists in the API, but TradeSmart has not documented its request and response
format, so the SDK has no typed method for it. It can be reached through the low-level `Request()`
([Reference](reference.md#low-level-request)), which applies the same never-retry rule, rate limit
and error handling.

# Testing your code

How to test a strategy or a service built on the SDK without a TradeSmart account, a network or an
open market, and how the SDK tests itself. The snippets use the usings of the
[guide's introduction](README.md#about-the-code-on-these-pages) and name the
`TradeSmartOnline.Sdk.Testing` namespace themselves.

`TradeSmartOnline.Sdk.Testing.OfflineBroker` is a local TradeSmart that runs inside your test. Your
code uses the real `TradeSmart` client and the real `TradeSmartStream`; only the server is local
(HTTP and WebSocket on `127.0.0.1`, free ports). You need no account, keys, network, static IP or
open market. The broker never decides a price or a fill: your test does. The later sections show
simpler seams (your own interface, your own local server) for cases the broker does not model.

## The offline broker

A complete xUnit test (any test framework works the same way): set the market, create the client,
run your code, fill the order.

```csharp
using TradeSmartOnline.Sdk.Testing;

public static class DipBuyer // your code: buy ACC-EQ at or below 100
{
    public static void BuyTheDip(TradeSmart client)
    {
        Quote quote = client.Quote(Exchange.NSE, "22");
        if (quote.LastPrice is { } last && last <= 100m)
        {
            client.PlaceOrder(new PlaceOrderParams
            {
                Exchange = Exchange.NSE,
                Tradingsymbol = "ACC-EQ",
                Quantity = 10,
                TransactionType = TransactionType.BUY,
                Product = Product.MIS,
                OrderType = OrderType.LIMIT,
                Price = 100m,
                Tag = "dip-0001",
            });
        }
    }
}

public sealed class DipBuyerTests
{
    // [Fact] in your test project
    public void BuysOnTheDip()
    {
        using var broker = new OfflineBroker();
        using TradeSmart client = broker.Client();                         // 2. a real client, already logged in
        broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));        // 1. set the market
        broker.SetQuote("NSE", "22", new Dictionary<string, object?> { ["lastPrice"] = "99.50" });
        DipBuyer.BuyTheDip(client);                                          // 3. run your code
        OfflineOrder order = broker.Orders[^1];                              // 4. what it sent
        if (order.Side != "B" || order.Quantity != 10)
        {
            throw new InvalidOperationException("unexpected order " + order);
        }

        broker.Fill(order.Id, "100");                                         // 5. fill it
        Console.WriteLine(client.Orders()[0].Status == OrderStatus.COMPLETE); // True
    }
}
```

Nothing in the client or the stream loads the `Testing` namespace; only your test does (a test in
the SDK's suite checks it). **Dispose the broker** (`using`, as above, or `Dispose()` /
`DisposeAsync()`): it stops the streams it built, stops its servers and deletes its private
script-master folder. A client or stream the broker built keeps it alive, so a helper may return only
`broker.Client()`. A test project with more tests (a failure drill, the stream, Greeks and a chain
snapshot offline) is
[`examples/OfflineBroker`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples/OfflineBroker).

| Member | What it sets or does |
| --- | --- |
| `AddInstrument(instrument)` | An instrument: search, `Instruments()`, the script master, `SecurityInfo()`, option chains and Greeks all use it. `new Instrument(exchange, token, symbol)` with the `init` properties `LotSize`, `TickSize`, `InstrumentType`, `Expiry`, `Strike`, `OptionType`, `Underlying` and `Extra` |
| `SetQuote(exchange, token, fields)` | `lastPrice`, `open`, `high`, `low`, `close`, `volume`, `oi`, `changePercent`, `bid`, `ask`, `bidQty`, `askQty` (or the API's own keys) |
| `Tick(exchange, token, fields)` | Like `SetQuote`, and pushes the change to subscribed streams |
| `SetCandles(exchange, token, candles)` | The candles `HistoricalData()` and `DailyHistory()` return (`open`, `high`, `low`, `close`, `volume`, `oi`, `vwap`, and `time`) |
| `SetFunds(fields)`, `SetUser(fields)` | `Margins()` and `Profile()`, with the API's keys |
| `SetHoldings(rows)`, `SetPositions(rows)` | `Holdings()` and the starting `Positions()` |
| `SetReply(endpoint, body)` | A fixed reply for one endpoint the broker does not model |
| `Accept(id)`, `Reject(id, message)`, `Fill(id, price, quantity?)`, `Cancel(id)`, `Trigger(id)` | Move an order through its lifecycle |
| `TriggerGtt(alertId)` | Fire a pending GTT: its order is placed and the GTT becomes a triggered one; returns the new order id |
| (no OCO triggering) | An OCO is placed, listed, modified and cancelled, but never fired: `TriggerGtt` on an OCO throws `InvalidOperationException`, as no fired OCO has been observed |
| `DefaultPlace`, `DefaultRejectMessage` | How a new order is booked: `open` (default), `pending` or `reject` |
| `Orders`, `Requests`, `ClientId` | What your code sent: the orders (`OfflineOrder`, live views), every REST call (`OfflineRequest`, secrets masked) and the account id (`OFFLINE01` unless you pass one to the constructor) |
| `Client(config?)` | A real client, already logged in for 24 hours |
| `Stream(options?)` | A real stream wired to the broker (see below) |
| `InstrumentsDir` | The broker's private script-master folder (deleted on `Dispose`) |

`Quote()` of an instrument with no `SetQuote` is an `ApiException` ("no data"); quote fields you do
not set are zero. A value that is not a number, or an unknown field name, throws an
`ArgumentException` at once and changes nothing. Field values are text, a `decimal`, an integer, a
`double` or a `PriceInput`; a price passed to `Fill` is a `PriceInput`.

Reads keep the production retry count with a 1 ms back-off, so a retried drill costs no real time;
orders are never retried. The client-side order rate limit (10 a second, 600 a minute, counting
places, modifies, cancels and exits) still applies: a test that sends more than 600 order calls a
minute gets `RateLimitException` unless it uses a larger `OrderRateLimitMaxWait`, whose waits are real
(the 10-a-second limit still paces bursts; `OrderRateLimitPerMinute` cannot be raised above 600). The URLs of a broker's client are
the broker's own: a `ClientConfig` that sets one is a `ConfigurationException`.

### Failure drills

`broker.FailNext(endpoint, drill)` arms one failure for the next call of that endpoint. It fires once
and at once (no test waits for a real timeout); drills armed for one endpoint fire in the order they
were armed. Build drills with `Drills`:

```csharp
using TradeSmartOnline.Sdk.Testing;

using var broker = new OfflineBroker();
using TradeSmart offline = broker.Client(new ClientConfig { MaxRetries = 0 });
broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
broker.FailNext("PlaceOrder", Drills.TimeoutAfterSend()); // the order IS booked, the reply lost
try
{
    offline.PlaceOrder(new PlaceOrderParams
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "ACC-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.MIS,
        OrderType = OrderType.LIMIT,
        Price = 100m,
        Tag = "test-0001",
    });
}
catch (OrderStatusUnknownException)
{
    Console.WriteLine(broker.Orders.Count); // 1: look the tag up, never resend
}
```

| Drill | The next call of the endpoint |
| --- | --- |
| `Drills.Reject(message)` | is answered `Not_Ok` with that `emsg`; nothing takes effect |
| `Drills.TimeoutAfterSend()` | takes effect, then the connection is cut with no reply: an order gets `OrderStatusUnknownException` (and is booked); a read is retried (the drill fires once, so the retry succeeds); with `MaxRetries = 0` it gets `NetworkException` |
| `Drills.ConnectError()` | is neither recorded nor applied and the connection is cut: an order gets `OrderStatusUnknownException` and is never booked; a read is retried (the retry succeeds); with `MaxRetries = 0` it gets `NetworkException` |
| `Drills.RateLimit(retryAfter?)` | is answered HTTP 429, with `Retry-After` (in whole seconds, rounded up) when given: an order gets `RateLimitException`; a read is retried with no real wait (the retry succeeds); with `MaxRetries = 0` it gets `RateLimitException` |
| `Drills.ServerError(status = 503, json = false)` | is an HTTP 5xx: an HTML page by default (an order: unknown outcome; a read is retried and the retry succeeds, with `MaxRetries = 0` it gets `ServerException`), a JSON `Not_Ok` with `json: true` (an order: `OrderRejectedException`) |
| `Drills.BadBody()` | gets a reply that is not JSON (a read: `ResponseParseException`, never retried; an order: `OrderStatusUnknownException`) |
| `Drills.SessionExpired()` | is answered `Not_Ok` "Session Expired" with HTTP 401 (`AuthenticationException`) |

Two drills differ from the contract because the broker is a real server on real sockets: a lost reply
on a read that is not retried is a `NetworkException`, not a `RequestTimeoutException`, and a connect
error on an order is an unknown outcome, not a `NetworkException` (the safe side;
[Deviations](deviations.md#the-offline-broker)). A drill fires once, so a read the SDK retries (a lost
reply, a connect error, HTTP 429 or a 5xx) succeeds on the retry: pass
`new ClientConfig { MaxRetries = 0 }` to `Client(...)` to see the read drill's error instead. A write
is never retried.

### Greeks and analytics offline

Options and futures added with their contract details (`InstrumentType`, `Expiry`, `Strike`,
`OptionType` and `Underlying`) feed the broker's script master and option chain, so `OptionGreeks`,
`OptionChainSnapshot` and `Buildup` run against the broker too; the example project does this.
Adding an instrument deletes that exchange's cached script master in the broker's folder, so the
next read gets the new list.

```csharp
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Testing;

using var broker = new OfflineBroker();
using TradeSmart offline = broker.Client();
var expiry = new DateOnly(2099, 12, 31); // a far expiry: the test does not depend on the date
broker.AddInstrument(new Instrument("NFO", "9001", "NIFTY99DECFUT") { InstrumentType = "FUTIDX", Expiry = expiry, Underlying = "NIFTY" });
broker.AddInstrument(new Instrument("NFO", "9002", "NIFTY99DEC24000CE")
{
    InstrumentType = "OPTIDX", Expiry = expiry, Strike = 24000, OptionType = "CE", Underlying = "NIFTY",
});
broker.SetQuote("NFO", "9001", new Dictionary<string, object?> { ["lastPrice"] = "24100" });
broker.SetQuote("NFO", "9002", new Dictionary<string, object?> { ["lastPrice"] = "100" });
OptionGreeks g = offline.OptionGreeks(Exchange.NFO, "NIFTY99DEC24000CE");
Console.WriteLine($"{g.Status} {g.Model} {g.Forward} {g.Iv}"); // ok black76 24100 ...
```

### The broker's stream

`broker.Stream(options)` gives a real `TradeSmartStream` (call `Start()` or `StartAsync()`), wired to
the broker's WebSocket server on `127.0.0.1`. Its reconnect back-off is 1 ms and it sends a heartbeat
every 0.5 s, so no reconnect waits in real time.

[Live option chains](streaming.md#live-option-chains) work on it: their contracts come from the
broker's script master (the options you added) and their values from `Tick(...)`, and `Requests`
stays empty. A tick pushed while the stream is reconnecting is not replayed, so a test that waits for
a value pushes the tick again until it arrives.

```csharp
using TradeSmartOnline.Sdk.Testing;

using var broker = new OfflineBroker();
broker.AddInstrument(new Instrument("NSE", "22", "ACC-EQ"));
// A 60 s heartbeat: a loaded machine never makes the stream reconnect (and miss a message) mid-test.
using TradeSmartStream offline = broker.Stream(new TradeSmartStreamOptions { Config = new ClientConfig { HeartbeatInterval = 60 } });
using var subscribed = new ManualResetEventSlim();
var ticks = new List<StreamMessage>();
offline.Touchline += (_, message) =>
{
    if (message is TouchlineAck)
    {
        subscribed.Set(); // the subscription's tk reply
    }
    else
    {
        lock (ticks)
        {
            ticks.Add(message); // tf updates
        }
    }
};
offline.Start();
offline.SubscribeTouchline("NSE|22"); // sends the request and returns
subscribed.Wait(TimeSpan.FromSeconds(5));
broker.Tick("NSE", "22", new Dictionary<string, object?> { ["lastPrice"] = "99.90" }); // a tf message reaches ticks
```

`broker.Tick(exchange, token, fields)` takes the fields of `SetQuote` and sends a touchline (`tf`)
and a depth (`df`) message to the streams subscribed to that instrument. Order changes reach streams
subscribed with `SubscribeOrders()` as `om` messages and fills reach `SubscribePositions()` as `pm`
messages, in the order they happened. An order subscription has no reply (the API documents none):
to know it is active, subscribe to something with a reply after it, for example
`SubscribePositions()`, and wait for its message.

On a loaded machine (a busy CI runner, a long GC pause) a stall of about 1 s makes a stream with the
broker's 0.5 s heartbeat detect silence and reconnect; order, position and tick messages sent while
it reconnects are not replayed, as on the real stream. For a test that waits for a pushed message,
give the stream a longer heartbeat as above: the broker replaces only the 30 s default.

| Stream drill | What happens |
| --- | --- |
| `broker.DropStream()` | Cuts every stream connection; the real stream reconnects and subscribes again |
| `broker.RefuseStreamLogin()` | The next stream login is refused (`AuthenticationException`) |
| `broker.SilenceStream()` / `broker.ResumeStream()` | Stops / restarts answering heartbeats; the stream notices the silence after twice its heartbeat interval (about 1 s) and reconnects |

**One stream per login is not enforced.** The broker keeps every stream open, where TradeSmart closes
the older stream of a login ([Streaming](streaming.md)). Use one stream in your code, even if two work in a test.

### Disposing the broker

- `Dispose()` stops every stream the broker built with `Stream()` (waiting up to 5 seconds in all),
  stops both servers and deletes the private script-master folder. `DisposeAsync()` does the same
  without blocking a thread. Both are idempotent. Afterwards no client or stream can be built
  (`ObjectDisposedException`); a client built before keeps its settings, but the broker no longer
  answers it.
- Dispose the broker from your test's thread, not from inside a stream event handler.
- A broker you never dispose is cleaned up by a finalizer once it and every client and stream built
  from it are unreachable. Finalizers do not run at process exit, so a short process that never
  disposes its brokers can leave `tradesmart-offline-*` folders in the temporary directory. Dispose
  the broker (`using`).
- Every thread the broker starts is a named background thread (`tradesmart-offline-broker`,
  `tradesmart-offline-stream-*`; [Threads](threads-and-cancellation.md#the-sdks-threads)), so it
  never keeps your process running.

## Assumed shapes

The offline broker's replies use the API's documented field names and the reply shapes the SDK is
tested against. The details below are not confirmed by TradeSmart yet. The offline broker assumes
them, and this list will change when TradeSmart confirms them.

- Order history report types: `NewAck`, `New`, `Replaced`, `Fill`, `Canceled`, `Rejected`.
- A new order sends two order updates: `NewAck`, then `New`. `Trigger()` sends `New`.
- An accepted stop-loss order is `TRIGGER_PENDING`. A partly filled order modified to `SL-LMT` is
  `TRIGGER_PENDING` too.
- Order history is newest first (as seen live). The trade book is in fill order, oldest first.
- `ExitOrder()` (`ExitSNOOrder`) cancels the whole cover or bracket order. The offline broker models
  no stop-loss or target legs, so your test fills any square-off itself. Its error texts ("Order not
  found to Exit", "order is not a cover or bracket order", "order is not open to exit") are the
  offline broker's own.
- The body of an HTTP 429 (`Drills.RateLimit`) and of `Drills.ServerError(status, json: true)` is a
  JSON `Not_Ok`; TradeSmart does not document these bodies. A 5xx without JSON is
  `OrderStatusUnknownException` on an order.
- Average prices have 2 decimals.
- Modifying an unknown order: "Order not found to Modify". Modifying to a quantity not above the
  filled quantity: "quantity must be more than the filled quantity N".
- Cancelling or modifying a closed order is refused at once. (Live, NSE first acknowledged such a
  cancel and then refused it in the order book.)
- An instrument with no `SetQuote` answers `Quote()` with the "no data" error.
- Holdings are a list with one record per row you set (missing amounts are zero); the API's shape
  for a non-empty holdings list is not confirmed.

## Keep the SDK behind your own interface

The simplest seam is your own: let your strategy depend on a small interface of the calls it needs,
implemented once with the SDK and replaced in tests by a fake:

```csharp
public interface IBroker
{
    Task<string> BuyLimitAsync(string symbol, long quantity, decimal price, string tag, CancellationToken cancellationToken);
    Task<IReadOnlyList<Order>> OrdersAsync(CancellationToken cancellationToken);
}

public sealed class TradeSmartBroker(TradeSmart client) : IBroker
{
    public Task<string> BuyLimitAsync(string symbol, long quantity, decimal price, string tag, CancellationToken cancellationToken) =>
        client.PlaceOrderAsync(new PlaceOrderParams
        {
            Exchange = Exchange.NSE,
            Tradingsymbol = symbol,
            Quantity = quantity,
            TransactionType = TransactionType.BUY,
            Product = Product.CNC,
            OrderType = OrderType.LIMIT,
            Price = price,
            Tag = tag,
        }, cancellationToken);

    public Task<IReadOnlyList<Order>> OrdersAsync(CancellationToken cancellationToken) =>
        client.OrdersAsync(cancellationToken);
}

public sealed class FakeBroker : IBroker
{
    public List<(string Symbol, long Quantity, decimal Price, string Tag)> Placed { get; } = [];

    public Task<string> BuyLimitAsync(string symbol, long quantity, decimal price, string tag, CancellationToken cancellationToken)
    {
        Placed.Add((symbol, quantity, price, tag));
        return Task.FromResult("TEST-" + Placed.Count);
    }

    public Task<IReadOnlyList<Order>> OrdersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>([]);
}
```

The models are records with `init` properties, so a fake can build the rows your code reads:
`new Order { OrderId = "TEST-1", Tag = "mystrat-0001", Status = OrderStatus.OPEN }`. Test the hard
paths too: make the fake throw `OrderStatusUnknownException` and check that your code looks for the
tag instead of placing the order again.

```csharp
var row = new Order { OrderId = "TEST-1", Tag = "mystrat-0001", Status = OrderStatus.OPEN, Price = 250.05m };
var unknown = new OrderStatusUnknownException("PlaceOrder", "PlaceOrder: order status unknown (test)");
Console.WriteLine($"{row.OrderId} {row.Status} {unknown.Endpoint}");
```

## A local HTTP server

To test the real client against replies you write yourself, point it at a server on your own
machine. Every REST call is a `POST {BaseUrl}/{Endpoint}` with a form body `jData=<json>`, and the
answer is JSON:

```csharp
var config = new ClientConfig
{
    BaseUrl = "http://127.0.0.1:18080/api", // your test server
    WsUrl = "ws://127.0.0.1:18080/ws",
    MaxRetries = 0, // fail fast in tests
};
using var local = new TradeSmart("TESTCLIENT", new TradeSmartOptions { AccessToken = "test-access-token", Config = config });
Console.WriteLine(local.Config.BaseUrl);
```

ASP.NET Core's `WebApplication` on a loopback port, or any small `HttpListener`, can serve the canned
bodies. Use synthetic values only (`TESTCLIENT`, `test-access-token`), never a real token or account
id.

## `FromEnv` in tests

`TradeSmart.FromEnv()` reads `TRADESMART_*` variables and the saved login in your profile. A test
that calls it can pick up your real login: set `TRADESMART_TOKEN_FILE` to a file in a temporary
folder, and `TRADESMART_CLIENT_ID` and `TRADESMART_ACCESS_TOKEN` to synthetic values, in the test
process only. Also clear `TRADESMART_ENVIRONMENT` there (an empty value counts as unset):
when it is `sandbox` in your shell, `FromEnv()` builds a sandbox client that ignores every `TRADESMART_*`
value above and reads your real `sandbox-token.json`. Do not pin
`Environment = TradeSmartEnvironment.Production` in the test's config for this: with the variable set to
`sandbox` that is refused as a conflict. Better, construct the client yourself with `new TradeSmart(clientId, options)`, or use
the offline broker's `Client()`.

## Never place real orders in automated tests

Automated tests run often, unattended and in parallel. Run order code against the offline broker, a
fake or a local server. Live tests that place orders belong only on a designated test account,
behind their own opt-in, with LIMIT prices far from the market, and never on a funded account.

## Offline broker or sandbox

The offline broker and TradeSmart's sandbox answer different questions: the broker is a local server
inside your test (no account, keys or network; fills and failures on demand), the sandbox is TradeSmart's
own test environment (an end-to-end check against its real systems; fills only against an opposite
order). Keep both: the broker for fast tests and failure drills, the sandbox for a final run. See
[The sandbox](sandbox.md#sandbox-or-offline-broker). A test that builds a client with `FromEnv()` should
also point `TRADESMART_SANDBOX_TOKEN_FILE` at an empty temporary folder (and leave `TRADESMART_ENVIRONMENT`
unset), or build the client explicitly.

## The SDK's own tests

The SDK's test suite (unit, conformance and integration tests, xUnit v3) runs in Docker and allows no
network except loopback: every test that needs a server starts one on `127.0.0.1`, and the saved
login and cache folders point at an empty temporary folder. It checks every shared conformance vector
of every TradeSmart SDK (a vector file without a test class is a failure), the order-safety rules
against a real HTTP handler (an order is never sent twice, whatever the connection does), the offline
broker and the login command over loopback servers, the order, GTT, OCO, read and stream wire text
under Hindi (`hi-IN`), German (`de-DE`) and Arabic (`ar-SA`) cultures in every run, the whole suite
again under `hi-IN` and `de-DE` before a merge or a release, every C# block of this guide (compiled),
the examples (built; the offline-broker example's tests run), and every public file for secrets. How
to run it:
[CONTRIBUTING.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/CONTRIBUTING.md).

# Streaming

Live prices (touchline and depth), order updates and position updates over TradeSmart's WebSocket,
and live option chains. The SDK has one stream class, `TradeSmartStream`, with the two calling forms
of every .NET API: blocking (`Start`, `SubscribeTouchline`) and `Async` (`StartAsync`,
`SubscribeTouchlineAsync`). It delivers messages three ways, which you can mix:

| Way | What you write | Use it when |
| --- | --- | --- |
| .NET events | `stream.Touchline += (sender, message) => ...` | The simplest choice; console programs, services, UI programs |
| Async handlers | `stream.MessageAsync = async message => ...` | Your handler awaits I/O (a database, a queue) |
| Iteration | `await foreach (var message in stream.ReadAllAsync())` | A processing loop that pulls messages |

The stream connects, authenticates, sends heartbeats, reconnects with back-off and resubscribes by
itself. It is single-use: create a new stream after `Dispose()`. The snippets use the usings of the
[guide's introduction](README.md#about-the-code-on-these-pages).

## Events

```csharp
using var stream = TradeSmartStream.FromEnv();
stream.Touchline += (_, message) =>
{
    if (message is TouchlineFeed feed)
    {
        Console.WriteLine($"{feed.Tradingsymbol} {feed.LastPrice}");
    }
};
stream.OrderUpdate += (_, update) => Console.WriteLine($"{update.OrderId} {update.Status}");
stream.Reconnected += (_, _) =>
{
    // Updates sent while the stream was down are not replayed: read the order book again.
};
stream.Error += (_, error) => Console.Error.WriteLine("stream error: " + error.Message);

stream.Start(); // returns once CONNECTED, or throws
stream.SubscribeTouchline(new object[] { "NSE|22", new ScripKey("NSE", "2885") });
stream.SubscribeOrders();
stream.RunForever(); // blocks until the stream is stopped or fails for good (see Error)
```

- `Start()` waits at most `2 × WsAuthTimeout + 5` seconds by default (`Start(TimeSpan)` sets another
  limit), then throws `RequestTimeoutException` and stops the stream. An expired token or a refused
  login is `AuthenticationException`. `StartAsync(cancellationToken)` is the awaitable form.
- **Events** are `Touchline`, `Depth`, `OrderUpdate`, `Position`, `Message` (every message),
  `Connected`, `Disconnected`, `Reconnected`, `StateChanged` and `Error`. Handlers run one at a
  time on one background thread, `tradesmart-callbacks`, in arrival order: `Message` first, then the
  event for the message's type. They never run on your UI thread: see
  [Threads, UI programs and cancellation](threads-and-cancellation.md#stream-events-in-winforms-and-wpf).
  A slow handler never delays reading, heartbeats or reconnects.
- A handler that **throws** is logged and its exception passed to `Error`; the stream continues (an
  exception from an `Error` handler, or from a `StateChanged` handler, is only logged).
- The blocking `Stop()` (and `Dispose()`) waits up to 5 seconds (`Stop(TimeSpan)`); `StopAsync()`
  (and `DisposeAsync()`) gives each still-running async handler 2 seconds, then abandons it with a
  Warning. From the moment either is called no further message reaches your handlers: the messages
  still waiting are counted in one Debug line (one Warning with a `MessageAsync` handler, below).
  Inside a handler both only request the shutdown and return at once. `RunForever()` inside a
  handler, and `RunForeverAsync()` inside a handler or a task a handler started, throw
  `InvalidOperationException`.
- The subscribe and unsubscribe methods work from any thread, inside handlers too. They never wait
  for the network: they update the subscription list and queue the request, and none waits for the
  server's acknowledgement. Subscribing before `Start()` is allowed: the keys are sent once
  connected.
- `TradeSmartStream.FromClient(client)` builds a stream from an existing client's id, token and
  configuration; the constructors take a client id and a token (a `string` or an `AccessToken`).

## Async handlers and iteration

```csharp
await using var stream = TradeSmartStream.FromEnv();
stream.MessageAsync = async message =>
{
    if (message is OrderUpdate update)
    {
        await File.AppendAllTextAsync("orders.log", $"{update.OrderId} {update.Status}\n");
    }
};
stream.StateChangedAsync = state =>
{
    Console.WriteLine(state);
    return Task.CompletedTask;
};
await stream.StartAsync();
await stream.SubscribeOrdersAsync();
await stream.RunForeverAsync(cancellationToken);
```

`MessageAsync` is awaited, one message at a time and in order, before the typed event of the same
message runs. `StateChangedAsync` is started in order with the other events but not awaited, so a
slow one never holds back the messages. At close, `StopAsync()` gives each still-running task 2
seconds, then abandons it with a Warning. Messages still waiting when you stop are not passed to
`MessageAsync`; one Warning says how many (and how many were order or position updates), so an
order update you never saw shows at the default log level (they still reach `ReadAllAsync`). An
event handler and an async handler for the same messages are separate subscribers, and both run.

```csharp
await using var stream = TradeSmartStream.FromEnv();
await stream.StartAsync();
await stream.SubscribeTouchlineAsync("NSE|22");
await foreach (StreamMessage message in stream.ReadAllAsync(cancellationToken))
{
    if (message is TouchlineFeed feed)
    {
        Console.WriteLine(feed.LastPrice);
    }
}
```

`ReadAllAsync` allows one reader at a time and ends when the stream stops (or your token is
cancelled).

## Instruments, limits and snapshots

- An instrument is `"EXCH|TOKEN"` (such as `"NSE|22"`), a `ScripKey`, or a sequence of either.
  Anything else (`null` included) is a `RequestValidationException` and nothing is sent.
- One stream holds at most **1,000** touchline and depth subscriptions; beyond that the subscribe
  call throws `SubscriptionLimitException` and nothing is sent.
- `Snapshot("NSE|22")` returns the latest merged wire fields of an instrument as an
  `IReadOnlyDictionary<string, string>` (wire key to exact wire text), or `null` when the instrument
  has not been seen. `State`, `ReconnectCount` and `HeartbeatAcks` report the stream's health.

```csharp
IReadOnlyDictionary<string, string>? latest = stream.Snapshot(new ScripKey("NSE", "22"));
Console.WriteLine(latest?.GetValueOrDefault("lp") ?? "not seen yet");
Console.WriteLine($"{stream.State} reconnects={stream.ReconnectCount} heartbeats={stream.HeartbeatAcks}");
```

**Use one stream per login.** TradeSmart keeps only the newest stream connection of a login: when a
second one opens, in the same program or in another, the server closes the first. Both streams then
reconnect and close each other again and again, and each misses updates meanwhile. Run one stream and
share its data. The 1,000 subscriptions are therefore in practice the limit of the whole login. The
sign is this Warning of the category `tradesmart.stream`, repeated:

```text
WebSocket connection closed by the server (code 1000); reconnecting. If this repeats, another stream is probably using this login: TradeSmart keeps only the newest stream connection of a login
```

No log line appears until you set up logging ([Logging](logging.md)); without it, the sign is a reconnect
count (`ReconnectCount`) that keeps rising.

## Live option chains

`stream.OptionChain(exchange, symbol, parameters)` watches one option series on the stream's own
connection. Its contracts come from the script master and its prices, open interest, bid and ask
from touchline ticks, so building, reading, recentring, reconnecting and closing a chain **send no
REST request** (the script-master file download is its only HTTP traffic). Use it instead of calling
`OptionChain` on the client in a loop. `NIFTY` is the script master's `Symbol` of the series and
`NSE|26000` a placeholder key for its underlying index:

```csharp
await using var stream = TradeSmartStream.FromEnv();
await stream.StartAsync();
var parameters = new OptionChainParams
{
    Strike = 25000, // or no strike: centre on the underlying's first price
    Count = 10, // listed strikes on each side, 1 to 50 (default 25)
    Underlying = "NSE|26000",
    AutoRecenter = true, // follow the underlying
    Updated = (_, row) => Console.WriteLine($"{row.Strike} {row.LastPrice}"),
};
await using LiveOptionChain chain = await stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters);
foreach (ChainRow row in chain.Rows()) // sorted by strike, then CE before PE
{
    Console.WriteLine($"{row.Tradingsymbol} {row.Bid} {row.Ask}");
}

OptionChainSnapshot snapshot = chain.Snapshot(); // contracts with no value yet are in Missing
Console.WriteLine($"{snapshot.Rows.Count} rows, centre {chain.Centre}, strikes {chain.Strikes.Count}");
await chain.RecenterAsync(25300);
```

- **Series.** `exchange` is one with options in the script master (`NFO`, `BFO`, `MCX`, `CDS`,
  `BCD`); `symbol` is the script master's `Symbol` as filed (`NIFTY`, `BANKNIFTY`; on BFO the common
  name, `SENSEX`, or the code in the file, `BSXOPT`), compared trimmed and ignoring case. `Expiry` is a `DateOnly`; `null` (the
  default) takes the nearest expiry not yet past its close (in IST: NFO and BFO 15:30, CDS and BCD
  12:30, MCX 23:30). `Underlying` is one key, held for the chain's whole life.
- **Checks.** An exchange without options, a blank symbol, a `Count` outside 1 to 50,
  `AutoRecenter` without an underlying, neither a strike nor an underlying, or an underlying that is
  not one instrument key is an `ArgumentException` before anything is downloaded; no matching
  contract (or a past expiry) is an `ArgumentException` naming the symbol, before anything is
  subscribed. A window that would take the stream over 1,000 subscriptions is
  `SubscriptionLimitException`. A script-master download error fails the call; nothing is
  subscribed and the stream stays usable.
- **When the chain is ready.** `OptionChain` returns once the contracts are read and the first
  window is subscribed (sent at once on a running stream; before `Start()`, sent on connect). A
  chain your `Updated` handler disposes before `OptionChain` returns is returned closed (its keys
  released, no further updates); `OptionChain` throws "closed" when the stream stopped and closed
  the chain first, even if your handler disposes it afterwards
  ([Deviations](deviations.md#live-option-chains)).
- **Window.** The centre is `Strike`, or with no strike the underlying's price once known. `Centre`
  is the listed strike nearest to it (ties to the lower), `null` until known. The window is the
  `Count` listed strikes at or below the centre and the `Count` above it, each with CE and PE: **4 ×
  `Count` contracts, at most 200**, plus the underlying key.
- **Rows.** `Rows()` returns `ChainRow`s with `LastPrice`, `OpenInterest`, `Volume`, `Close`, `Bid`,
  `Ask`, `PreviousOpenInterest` and `UpdatedAt`, from the stream's latest merged values. `Snapshot()`
  returns an `OptionChainSnapshot` of the current values. A closed chain still reads its last
  values.
- **Updates.** `Updated` runs on the `tradesmart-callbacks` thread like every stream event. When a
  touchline message for a key the chain holds also reaches you, `Updated` runs after your own
  `Touchline` handler for that message. Its row holds the stream's latest merged values (as `Rows()`
  does), which can already include ticks the stream has read but not yet delivered to you, so while
  delivery lags a row can be ahead of your `Touchline` handler and two `Updated` calls can carry the
  same values. Set it in `OptionChainParams.Updated` to miss no row; `chain.Updated += ...` works too.
- **Recentring and closing.** `Recenter(strike)` moves the window (keys held by you or another chain
  stay subscribed). `Dispose()` releases every key only this chain holds; disposing the stream
  closes its chains.
- **Greeks, PCR, max pain and buildup.** A chain carries prices, not Greeks; `Snapshot()` gives PCR and
  max pain, and [Option analytics](analytics.md#live-greeks-buildup-pcr-and-max-pain-from-the-stream)
  shows how to compute Greeks and buildup from the rows with no REST request.

## Message types

Every message is a record deriving from the abstract record `StreamMessage`:

| Wire `t` | Record | Event |
| --- | --- | --- |
| `tk`, `tf` | `TouchlineAck`, `TouchlineFeed` | `Touchline` |
| `dk`, `df` | `DepthAck`, `DepthFeed` | `Depth` |
| `om` | `OrderUpdate` | `OrderUpdate` |
| `pk`, `pm` | `PositionAck`, `PositionUpdate` | `Position` |
| `uk`, `udk`, `uok`, `upk` | `UnsubscribeAck` | `Message` |
| any other | `UnknownMessage` (the raw fields kept) | `Message` |

```csharp
static string Describe(StreamMessage message) => message switch
{
    TouchlineFeed feed => $"tick {feed.Token} {feed.LastPrice}",
    DepthFeed depth => $"depth {depth.Token}",
    OrderUpdate update => $"order {update.OrderId} {update.Status}",
    _ => message.T,
};

stream.Message += (_, message) => Console.WriteLine(Describe(message));
```

The connect and heartbeat replies (`ConnectAck`, `HeartbeatAck`) are handled by the stream itself.
A feed message carries only the fields that changed: `null` means "not sent this time", and
`Snapshot(key)` holds the merged latest values. Every message keeps its wire fields in `Raw` and the
ones the record does not name in `Extra`.

## Falling behind

While your handlers (or the `ReadAllAsync` reader) lag behind by `StreamBacklogLimit` messages
(1,000) or more, touchline and depth updates of the same instrument are merged, the latest value of
each field winning, and a Warning says so. Order and position updates are never merged, dropped or
reordered. Do the minimum in a handler (update state, hand work to a `Channel` or a queue). An
inbound message larger than 1 MiB is not read: a Warning gives its size, and the connection is
dropped and reconnected.

## States

`StreamState` is `DISCONNECTED`, `CONNECTING`, `AUTHENTICATING`, `CONNECTED`, `RECONNECTING` or
`CLOSED` (a C# `enum`). A lost connection is retried up to `ReconnectMaxAttempts` (20) times with a
growing delay (`ReconnectBackoffBase` 1 s to `ReconnectBackoffCap` 60 s), then the stream fails with
`NetworkException`, raised to `Error`; `RunForever` then returns once the `Error` handlers have run.
If the stream has already ended when `RunForever` is called (it failed or was stopped between
`Start()` and `RunForever()`), `RunForever` throws `TradeSmartException` ("stream already stopped"):
a stream never restarts, so create a new one.
An expired token ends the stream with `AuthenticationException`: log in again and create a new
stream.

# Threads, UI programs and cancellation

How the SDK's two calling forms behave on your threads, how to cancel a call or bound it in time,
how to use the SDK from a WinForms or WPF program, and which threads the SDK starts. The snippets use
the usings of the [guide's introduction](README.md#about-the-code-on-these-pages).

## Two calling forms

Every REST method exists twice: `PlaceOrder(...)` blocks the calling thread until the answer is
there; `PlaceOrderAsync(...)` returns a `Task` at once and completes later. Both send the same
request, apply the same rules (validation, rate limits, never retrying an order) and throw the same
exceptions; the `Async` form throws them when the task is awaited, unwrapped, and even a refused
argument surfaces only when you await.

- **The client is thread-safe.** Share one `TradeSmart` between threads and tasks; it holds one
  connection pool and one order rate limiter.
- **The blocking forms never wait on a `Task`.** They use the synchronous `HttpClient.Send` and SDK
  primitives, so calling one from a thread with a `SynchronizationContext` (a WinForms or WPF UI
  thread, an old ASP.NET request thread) cannot deadlock. It still freezes that thread while it
  waits.
- **The `Async` forms use `ConfigureAwait(false)` inside the SDK**, so the SDK's own continuations
  never queue onto your UI thread. Your code after `await` resumes where you awaited, as usual.
- Prefer the `Async` forms in UI programs and servers; use the blocking forms in console tools,
  scripts and dedicated worker threads.

## Cancellation

Every REST method of the client, blocking or `Async`, takes an optional trailing `CancellationToken`
(`LoginUrl()` and `SetAccessToken()` need no network and take none). On the stream, the `Async`
forms take one (`StartAsync`, `SubscribeTouchlineAsync`, `RunForeverAsync`, `OptionChainAsync`, ...,
but not `StopAsync()`); the blocking `Start(TimeSpan?)` and `Stop(TimeSpan?)` take a timeout instead,
and the blocking subscribe forms never wait for the network. What happens when a client call is
cancelled depends on when:

| Cancelled | What happens |
| --- | --- |
| Before the request is handed to the HTTP handler (during validation, the rate-limit wait or the wait for a free connection) | Nothing is sent; an order call logs **no** outcome line; the call throws `OperationCanceledException` |
| After the request was handed over, on a state-changing call (an order, GTT or OCO write) | The outcome line is `unknown` with the Warning `PlaceOrder: outcome unknown - check orders()` (GTT and OCO writes: `check pending_gtts()`); the call throws `OperationCanceledException`. **The order may exist, and it is never resent** |
| After the request was handed over, on a read | No retry; `OperationCanceledException` |

```csharp
using var cts = new CancellationTokenSource();
try
{
    string orderId = await client.PlaceOrderAsync(new PlaceOrderParams
    {
        Exchange = Exchange.NSE,
        Tradingsymbol = "SBIN-EQ",
        Quantity = 1,
        TransactionType = TransactionType.BUY,
        Product = Product.CNC,
        OrderType = OrderType.LIMIT,
        Price = "250.05", // a test account only: far below the market
        Tag = "cancel-demo-0001",
    }, cts.Token);
    Console.WriteLine(orderId);
}
catch (OperationCanceledException)
{
    // Maybe sent: look for the tag in Orders() before doing anything else.
    bool exists = (await client.OrdersAsync()).Any(o => o.Tag == "cancel-demo-0001");
    Console.WriteLine(exists ? "it was placed" : "not found yet; look again before placing anything");
}
```

Treat `OperationCanceledException` from an order call exactly like `OrderStatusUnknownException`
([Orders: recovery](orders.md#recovery-tag-every-order-never-resend-blindly)). The blocking forms
take the token too: `client.PlaceOrder(parameters, cts.Token)` stops a rate-limit wait from another
thread.

## Timeouts

The SDK applies `ConnectTimeout` and `ReadTimeout` to every attempt. A read can be retried, so a
whole read call can take longer (about 50 seconds with the defaults, see
[Configuration](configuration.md#rate-limits-and-retries)). To bound a whole call, cancel its token
after a time:

```csharp
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
try
{
    Quote quote = await client.QuoteAsync(Exchange.NSE, "3045", cts.Token);
    Console.WriteLine(quote.LastPrice);
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
    Console.WriteLine("no quote within 3 seconds");
}
```

Use `CancelAfter` (or the `CancellationTokenSource(TimeSpan)` constructor) rather than
`task.WaitAsync(timeout)`: `WaitAsync` only stops **your** wait and leaves the call running; the
token stops the call itself (a read is not retried, an order not yet handed over is not sent).

### Sliced orders

`PlaceSlicedOrder` sends its slices one after another. Cancelling its token stops further slices;
a slice that was being sent may still be placed. The `OperationCanceledException` carries the order
ids placed so far in its `Exception.Data`:

```csharp
using var cts = new CancellationTokenSource();
cts.CancelAfter(TimeSpan.FromSeconds(10)); // stops the slices, not just the wait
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
        Tag = "slices-0002",
    }, cts.Token);
    Console.WriteLine(result.Complete);
}
catch (OperationCanceledException e)
{
    Console.WriteLine(e.Data[SlicedOrderData.NoteKey]); // the order ids placed and the unsent quantity
    if (e.Data[SlicedOrderData.SlicedResultKey] is SlicedOrderResult soFar)
    {
        Console.WriteLine(string.Join(',', soFar.OrderIds));
    }
}
```

**Await the task** (or call the blocking `PlaceSlicedOrder`) to see those entries: `.Wait()` and
`.Result` on a cancelled task throw an `AggregateException` holding a new `TaskCanceledException`,
without them (only `GetAwaiter().GetResult()` rethrows the original exception, as `await` does). The
keys are the constants `SlicedOrderData.NoteKey` and `SlicedOrderData.SlicedResultKey`.

## Blocking calls on a UI thread

A blocking call on the UI thread works (it never deadlocks) but freezes the window until the answer
arrives, retries and rate-limit waits included. In a WinForms or WPF program call the `Async` form
from an `async` event handler:

<!-- no-compile -->
```csharp
// WinForms: a button that places an order (a test account only).
private async void PlaceButton_Click(object sender, EventArgs e)
{
    placeButton.Enabled = false;
    try
    {
        string orderId = await _client.PlaceOrderAsync(_parameters); // the window stays responsive
        statusLabel.Text = "Accepted: " + orderId; // back on the UI thread after await
    }
    catch (OrderStatusUnknownException)
    {
        statusLabel.Text = "Outcome unknown: check the order book before anything else";
    }
    finally
    {
        placeButton.Enabled = true;
    }
}
```

Keep one `TradeSmart` for the whole program (a field of the main form or of your app class), and
dispose it when the program closes.

## Stream events in WinForms and WPF

Stream events (`Touchline`, `OrderUpdate`, ..., a live chain's `Updated`) are raised on the SDK's
`tradesmart-callbacks` thread, **never on the UI thread**. Touching a control there throws
"cross-thread operation not valid" (WinForms) or `InvalidOperationException` (WPF). Marshal to the UI
thread yourself; the SDK does not do it for you, because a busy UI thread would then stall the
stream's delivery, and the stream never lets anything block its reader.

<!-- no-compile -->
```csharp
// WinForms: BeginInvoke queues the update and returns at once, so the stream is never blocked.
_stream.Touchline += (_, message) =>
{
    if (message is TouchlineFeed feed && feed.LastPrice is { } price)
    {
        priceLabel.BeginInvoke(() => priceLabel.Text = price.ToString());
    }
};

// WPF: Dispatcher.InvokeAsync does the same.
_stream.OrderUpdate += (_, update) =>
    Dispatcher.InvokeAsync(() => Orders.Add($"{update.OrderId} {update.Status}"));
```

Use `BeginInvoke` / `InvokeAsync` (queue and return), not `Invoke` (wait): `Invoke` blocks the
stream's callback thread until the UI thread is free. For fast feeds, update a field in the handler
and refresh the screen from a UI timer a few times a second.

A framework-free version of this pattern (events in, queues to one consumer) is the `UiPattern`
example: the stream's handlers write into `Channel<T>` queues (ticks into a bounded one that drops the
oldest, order updates into an unbounded one, so none is lost), and one `async` loop (your UI thread, in
a real program) reads them. The smallest form, order updates only:

```csharp
using System.Threading.Channels;

var updates = Channel.CreateUnbounded<string>();
await using var uiStream = TradeSmartStream.FromEnv();
uiStream.OrderUpdate += (_, update) => updates.Writer.TryWrite($"{update.OrderId} {update.Status}");
await uiStream.StartAsync();
await uiStream.SubscribeOrdersAsync();
await foreach (string line in updates.Reader.ReadAllAsync(cancellationToken))
{
    Console.WriteLine(line); // in a UI program: update a control here, on the UI thread
}
```

## The SDK's threads

| Thread | What runs on it |
| --- | --- |
| `tradesmart-stream` | A stream's reader: receives and parses messages, nothing else |
| `tradesmart-callbacks` | A stream's event handlers and `MessageAsync`, one at a time, in order; `StateChangedAsync` is started there, not awaited |
| The thread pool | A stream's timers (heartbeats, reconnect back-off) and the `Async` forms' continuations inside the SDK |
| `tradesmart-offline-broker` | The [offline broker](testing.md#the-offline-broker)'s HTTP server: accepts connections (only in a test that creates a broker) |
| `tradesmart-offline-broker connection` | One per HTTP request to the offline broker, while it is served |
| `tradesmart-offline-stream-accept-N`, `-read-N`, `-write-N` | The offline broker's WebSocket server: accepting, and each stream connection's reader and writer |

The offline broker's threads all end within 5 seconds of `Dispose()`; the client and the stream never
start them.

Every SDK thread is a background thread (`IsBackground = true`), so it never keeps your process
alive; dispose the stream to stop it cleanly. No lock is held while the SDK waits for the network.

Inside a stream handler:

- `Stop()` and `StopAsync()` return at once (the close finishes in the background).
- `RunForever()` and `RunForeverAsync()` throw `InvalidOperationException` (`RunForeverAsync()` also
  from a task a handler started).
- Subscribing and unsubscribing work.
- A handler that blocks forever delays only later handlers: reading, heartbeats and reconnects go
  on, and `Stop` returns within its timeout.

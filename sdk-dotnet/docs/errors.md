# Errors and troubleshooting

Every exception the SDK throws for a TradeSmart problem is a `TradeSmartException`, in the namespace
`TradeSmartOnline.Sdk.Errors`. Catch the class you can handle; catch the more specific classes
first (the compiler insists).

```text
TradeSmartException
├── ConfigurationException          bad settings, no token, a closed client, a bad Request() name
├── RequestValidationException      a parameter failed a client-side check (Errors)
├── SubscriptionLimitException      more than 1,000 stream subscriptions
├── TransportException
│   ├── NetworkException            the connection could not be opened or was lost
│   └── RequestTimeoutException     a timeout
├── OrderStatusUnknownException     a write may or may not have been executed
├── ResponseParseException          the body was not the expected JSON, or a record would not parse
└── ApiException                    the API answered with an error
    ├── AuthenticationException     missing, invalid or expired credentials
    ├── RateLimitException          server 429 or the SDK's own limiter (RetryAfter)
    ├── NotFoundException           HTTP 404
    ├── ServerException             HTTP 5xx on a read
    └── OrderRejectedException      Not_Ok on a write: the request was not accepted
        └── PriceBandException      an order refused for its price (price band or circuit limit)
```

Standard .NET exceptions also appear:

- **`OperationCanceledException`**: your `CancellationToken` was cancelled (a `TaskCanceledException`
  is one). It is not an SDK exception
  ([Threads, UI programs and cancellation](threads-and-cancellation.md)).
- **`ArgumentException`** (and `ArgumentNullException`): a programming error rather than a data
  problem, such as an exchange the script master does not know, a `Request()` payload value of an
  unsupported type, an impossible sliced order or live option chain. Nothing is sent.
- **`InvalidOperationException`**: `RunForever` from a stream handler (`RunForeverAsync` also from a
  task a handler started), or a second `ReadAllAsync` reader.
- **`IOException`** and **`UnauthorizedAccessException`**: a script-master file could not be saved.

The `Async` forms throw the same exceptions, unwrapped, when the task is awaited; even a refused
argument surfaces when you await, never as a synchronous throw from the call.

```csharp
try
{
    var positions = await client.PositionsAsync();
    Console.WriteLine(positions.Count);
}
catch (AuthenticationException)
{
    Console.Error.WriteLine("Log in again: the token is missing or expired.");
}
catch (RateLimitException e)
{
    Console.Error.WriteLine($"Too many requests; retry after {e.RetryAfter}");
}
catch (ApiException e)
{
    Console.Error.WriteLine($"{e.Endpoint} failed: {e.Emsg} (HTTP {e.HttpStatus})");
}
catch (TransportException e)
{
    Console.Error.WriteLine("Network problem: " + e.Message);
}
```

## What each exception carries

| Exception | Properties |
| --- | --- |
| `RequestValidationException` | `Errors`: a list of `FieldError(Loc, Msg, Type)`; `Loc` is the wire key (`[qty]`); `Msg` never holds the value |
| `ApiException` and subclasses | `Endpoint`, `HttpStatus` (`null` for the SDK's own checks), `Emsg`, `RequestTime`, `Raw` |
| `RateLimitException` | the `ApiException` properties and `RetryAfter` (a `TimeSpan?`) |
| `OrderStatusUnknownException` | `Endpoint`, `HttpStatus`, `Body` (redacted, at most 2,000 characters), `SlicedResult` |
| `ResponseParseException` | `Endpoint`, `HttpStatus`, `Body` (redacted) |

Exceptions on the REST path set no `InnerException`: an inner exception could hold raw values or
request headers. `Message` and `ToString()` are redacted.

### Reading `ApiException.Raw`

`Raw` is the response body as received, redacted: an `IReadOnlyDictionary<string, object?>` or an
`IReadOnlyList<object?>` of plain values (a `string` for a body that is not JSON). **JSON numbers in it are their exact text** (a `string`),
never a `double`, so a quantity of `9007199254740993` or a price of `101.10` keeps every digit.

### What is redacted

`Message`, `ToString()`, `Raw`, `Body` and every log line have secrets masked (tokens, secret keys,
checksums, codes): a server message that echoes one shows `***` instead. `Emsg` is the server's
message **as it was sent** (the behaviour contract's rule, as in the Python SDK), so do not log it
unfiltered if the server could echo a secret into it. Masking is by key name and pattern; values you
put into your own messages under other names are not masked.

## What counts as "unknown" on a write

A state-changing call throws `OrderStatusUnknownException` when the request may have reached
TradeSmart and no definitive answer came back: a timeout after sending, a dropped or reset
connection, a gateway error page, a body that cannot be read, a body longer than `MaxResponseBytes`,
a body that is not JSON, and a success that lacks the documented `stat` word. A cancelled
`CancellationToken` after the request was handed to the HTTP handler throws
`OperationCanceledException` instead, logs `unknown` with a Warning and never resends; handle it
like `OrderStatusUnknownException` (check `Orders()`, a GTT or OCO: `PendingGtts()`, before sending
anything again). A refused connection, a connect timeout or no free connection provably sent nothing
and throw `NetworkException` or `RequestTimeoutException` instead.

The SDK never retries a write, whatever the failure. See
[Orders: recovery](orders.md#recovery-tag-every-order-never-resend-blindly).

## Troubleshooting

### Login and access

| Symptom | Cause and fix |
| --- | --- |
| `ConfigurationException` naming a login, from `FromEnv()` | No usable saved login: never logged in, a login for another client id, or an unsafe token file (on Linux and macOS it must be readable only by you); on every system a token file that is empty, a pipe, a device or over 64 KiB is refused unread. The message says which. Log in again |
| `ConfigurationException: TRADESMART_ACCESS_TOKEN is set but TRADESMART_CLIENT_ID is not` | A token from the environment is never paired with the saved login's client id. Set both, or unset the token to use the saved login |
| `ConfigurationException` about a closed client | The client was disposed; nothing was sent. Create a new client |
| `AuthenticationException` about an expired or missing token | TradeSmart tokens end at the next 06:00 IST. Log in again and create a new client. If the machine's clock is wrong, fix it (`CheckTokenExpiry = false` lets the server decide) |
| `AuthenticationException` on every call although the token is fresh | Compare the machine's public IP with the **Primary** and **Secondary Static IP** of your app on the API Dashboard |
| `GenerateSession` failed | The one-time code was used, expired, or its outcome is unknown. Restart the login: a code never works twice |

### Orders

| Symptom | Cause and fix |
| --- | --- |
| `RequestValidationException` | The order broke a rule; nothing was sent. `Errors` lists the wire keys. See [validation](orders.md#validation-before-sending) |
| `OrderRejectedException` | TradeSmart or the exchange refused the request; read `Emsg` (insufficient funds, price outside the band, market closed, MARKET not allowed for API orders). Retrying will not help |
| `PriceBandException` | The order's price is outside the exchange's price band (LPP) or circuit limits; it is an `OrderRejectedException`, so catching that still works. Nothing was placed: re-price it before sending another ([Price-band refusals](orders.md#price-band-refusals)) |
| `OrderStatusUnknownException` | The request may or may not have reached the exchange. **Do not resend.** Find the order by its tag in `Orders()` (a GTT or OCO write: in `PendingGtts()`) |
| `OrderRejectedException` `Invalid Oi` on `ModifyGtt`, `CancelGtt`, `ModifyOco` or `CancelOco` | The alert was already cancelled or no longer exists. Read `PendingGtts()` and `TriggeredGtts()` |
| `RateLimitException` with `HttpStatus` `null` | The SDK's own limiter: an order would have waited more than 1 s, or `RateLimitMode` is `"raise"`. Nothing was sent; wait `RetryAfter` |
| The order is `REJECTED` although `PlaceOrder()` returned an id | `PlaceOrder()` only confirms that TradeSmart accepted the request; the exchange or risk checks can still reject it. Read `RejectReason` |
| A symbol such as `M&M-EQ` | Pass it unescaped; the SDK encodes `&`, `+` and `%` |

### Market data

| Symptom | Cause and fix |
| --- | --- |
| Candles miss today | A `DateOnly` means 00:00 IST, so a date ends at midnight. Pass `DateTimeOffset.UtcNow` to include today |
| `RequestValidationException` for the field `time` | A `DateTime` of kind `Local` or `Unspecified` (`DateTime.Now`). Use a `DateTimeOffset`, a `DateOnly`, a UTC `DateTime` or epoch seconds |
| `ArgumentException` about an exchange | Use `NSE`, `BSE`, `NFO`, `BFO`, `CDS`, `BCD` or `MCX` |
| `ResponseParseException` about the script master | The cached instrument file is damaged. Delete the file named in the message and call `Instruments()` again |
| `NetworkException`: the response body exceeded `max_response_bytes` | A reply or script-master download was longer than `MaxResponseBytes` (64 MiB); it is not retried. A real reply is far smaller: report it ([Deviations](deviations.md#size-limits)) |

### Streaming

| Symptom | Cause and fix |
| --- | --- |
| `AuthenticationException` from `Start()` | Wrong client id or an expired token. Terminal: log in again and create a new stream |
| `NetworkException` about reconnect attempts | The connection kept failing. Check connectivity and the static IP; raise `ReconnectMaxAttempts` |
| A Warning about falling behind | Your handlers are slower than the feed; price updates are being merged (order updates never are) |
| `SubscriptionLimitException` | More than 1,000 touchline and depth subscriptions on one stream. Unsubscribe some |
| `InvalidOperationException` from `RunForever()` | It was called inside a stream handler; call it from your own thread |
| A UI control throws "cross-thread operation not valid" | Stream events run on the SDK's thread: marshal to the UI thread ([how](threads-and-cancellation.md#stream-events-in-winforms-and-wpf)) |

### Unexpected data

A `ResponseParseException` means TradeSmart sent something the SDK would not guess at: `Body` holds
the redacted response. Please report it with the body.

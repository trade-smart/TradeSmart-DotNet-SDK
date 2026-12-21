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
| `ConfigurationException` naming a login, from `FromEnv()` | No usable saved login: never logged in, a login for another client id, or an unsafe token file (on Linux and macOS it must be readable only by you); on every system a token file that is empty, a pipe, a device or over 64 KiB is refused unread. The message says which. Log in again (a sandbox client: `dnx TradeSmart.Tool login --sandbox`; see [Sandbox](#sandbox) below) |
| `ConfigurationException: TRADESMART_ACCESS_TOKEN is set but TRADESMART_CLIENT_ID is not` | A token from the environment is never paired with the saved login's client id. Set both, or unset the token to use the saved login |
| `ConfigurationException` about a closed client | The client was disposed; nothing was sent. Create a new client |
| `AuthenticationException` about an expired or missing token | TradeSmart tokens end at the next 06:00 IST. Log in again and create a new client. If the machine's clock is wrong, fix it (`CheckTokenExpiry = false` lets the server decide) |
| `AuthenticationException` on every call although the token is fresh | Compare the machine's public IP with the **Primary** and **Secondary Static IP** of your app on the API Dashboard. In the sandbox, register the IP on the sandbox App Key (created in the sandbox web terminal). A refusal from the server ends with ` (this client: <environment>, <host>)`, for example ` (this client: production, v2api.tradesmartonline.in)`, and a stream's ` (this stream: <environment>, <host>)`: check that the environment and host are the ones your token belongs to (a sandbox token sent to production, or the other way round, is refused) |
| `GenerateSession` failed | The one-time code was used, expired, or its outcome is unknown. Restart the login: a code never works twice. A refusal reads `GenAcsTok failed: <reason> (this client: <environment>, <host>)`: in the sandbox the App Key and Secret Key must be the sandbox ones |

### Sandbox

See [The sandbox](sandbox.md) for the switch, the login and the files.

| Symptom | Cause and fix |
| --- | --- |
| `ConfigurationException: TRADESMART_ENVIRONMENT must be 'production' or 'sandbox'` | The variable holds another value (`uat`, `prod`, a typo). Set it to `sandbox` or `production`, or unset it (unset means production) |
| `ConfigurationException: TRADESMART_ENVIRONMENT=... conflicts with the config's environment '...'; remove one` | The config names one environment and the variable the other; nothing was sent. Usually a leftover `TRADESMART_ENVIRONMENT` in a profile, `.env` file or job: unset it, or remove the environment from the config |
| `ConfigurationException: environment must be 'production' or 'sandbox'` | `ClientConfig.FromDictionary` takes the key `environment` as exactly `production` or `sandbox` (lower case, no spaces), or a `TradeSmartEnvironment`; in code use `Environment = TradeSmartEnvironment.Sandbox` |
| `ConfigurationException: environment 'sandbox' cannot use the production host in base_url` (or `ws_url`, `authorize_url`; also "a non-ASCII host" or "an encoded host") | A sandbox config holds an address set by hand. Remove `BaseUrl`, `WsUrl` and `AuthorizeUrl` from the config: the switch fills in the sandbox addresses |
| `... the saved login at PATH is for production; log in with: dnx TradeSmart.Tool login --sandbox` (or `is for the sandbox`) | The token file holds the other environment's login, for example `token.json` copied to `sandbox-token.json`, or a token-file variable pointing at the other file. Remove it with the logout of its own environment (`dnx TradeSmart.Tool logout --token-file PATH` for a production login, add `--sandbox` for a sandbox one, with `TRADESMART_ENVIRONMENT` unset), or point the variable at the right file, then log in again |
| `PATH holds a production login; use another --token-file, or remove it with: dnx TradeSmart.Tool logout --token-file PATH` (exit 2) or `PATH holds a production login; not removed; remove it with: dnx TradeSmart.Tool logout --token-file PATH` (exit 1); for a sandbox login `... holds a sandbox login; ... dnx TradeSmart.Tool logout --sandbox --token-file PATH` | The login or logout command refused to overwrite or remove the other environment's login. Run the command it names (it removes that login), or use another `--token-file`. The path is quoted for your shell; ` (PowerShell)` after it means only PowerShell takes that quoting. A message ending ` (unset TRADESMART_ENVIRONMENT first)` names the other environment's command, which cannot run while that variable is set: unset it, then run the command |
| `--sandbox conflicts with TRADESMART_ENVIRONMENT=production; remove one` (exit 2) | Drop `--sandbox` or unset the variable |
| The login prints `SANDBOX: logging in to the TradeSmart sandbox (UAT)...` without `--sandbox` | `TRADESMART_ENVIRONMENT=sandbox` is set in this shell; the login, logout and token-path commands follow it. Unset it (or set it to `production`) for your live account |
| `(selected by TRADESMART_ENVIRONMENT=sandbox; unset it, or set it to production, for your live account)` (after a `FromEnv()` error, or printed by the login, logout or token-path command) | The variable, not your config or `--sandbox`, chose the sandbox. Unset it, or set it to `production`, for your live account |
| `TRADESMART_CLIENT_ID is ignored in the sandbox; set TRADESMART_SANDBOX_CLIENT_ID` (also `TRADESMART_APP_KEY`, `TRADESMART_SECRET_KEY`), from `login --sandbox` | The sandbox never reads the production variables, so the command asks for that value. Set the `TRADESMART_SANDBOX_*` variable, or type the sandbox value at the prompt |
| `... (a sandbox login exists at PATH; for the sandbox set environment sandbox or TRADESMART_ENVIRONMENT=sandbox)` (or `...; for the sandbox set environment sandbox in the config)`) | A production client found no production login, but you have a sandbox login. To use it, ask for the sandbox (`Environment = TradeSmartEnvironment.Sandbox`, or the variable when the config does not name an environment); for production run `dnx TradeSmart.Tool login` |
| Warning `environment 'production' uses the sandbox host in base_url; for the sandbox set environment sandbox; for production build the client from a default config, not from a sandbox client's config` (or `ws_url`, `authorize_url`) | A production client or stream holds a sandbox address, usually because its config was copied from a sandbox client's `Config` and only the environment changed. Build the production client from a new `ClientConfig`; for the sandbox set `Environment = TradeSmartEnvironment.Sandbox` |
| `ConfigurationException: the config's environment '...' differs from the client's '...'; leave Environment unset in the stream's config (or pass no config) and the stream takes the client's` | `TradeSmartStream.FromClient` got a config naming the other environment. Leave `Environment` out of the stream's config, or pass no config |
| `ConfigurationException` naming `TRADESMART_SANDBOX_CLIENT_ID` although `TRADESMART_CLIENT_ID` is set | The client is a sandbox client, which reads only the `TRADESMART_SANDBOX_*` variables and `sandbox-token.json`. Run `dnx TradeSmart.Tool login --sandbox`, or, if you meant production, unset `TRADESMART_ENVIRONMENT` |
| `ConfigurationException` naming `TRADESMART_CLIENT_ID` and `token.json` right after `dnx TradeSmart.Tool login --sandbox` | The program built a production client. Build it with `new ClientConfig { Environment = TradeSmartEnvironment.Sandbox }`, or set `TRADESMART_ENVIRONMENT=sandbox` where it runs |
| A program reports production although you set `TRADESMART_ENVIRONMENT=sandbox` | The variable is not set where the program runs (another terminal, an IDE, a scheduled job), its name is misspelled, or the package is older than 2.3.0. Name the environment in the config instead |
| `ApiException` on quotes in the sandbox saying a limit of 120 is exceeded | The sandbox allows fewer quote calls a minute than the SDK's own limiter. Slow down; see [How the sandbox differs](sandbox.md#how-the-sandbox-differs) |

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
| `AuthenticationException` from `Start()` | Wrong client id or an expired token (the server's refusal reads `WebSocket authentication rejected (s=<status>) (this stream: <environment>, <host>)`; check that the token belongs to that environment). Terminal: log in again and create a new stream |
| `NetworkException` about reconnect attempts | The connection kept failing. Check connectivity and the static IP; raise `ReconnectMaxAttempts`. Also check that no other stream uses the same login |
| Warning `WebSocket connection closed by the server (code 1000) ...`, again and again | Another stream is probably using the same login, in this program or another one: TradeSmart keeps only the newest, so the two close each other. Keep one stream per login and share its data |
| A Warning about falling behind | Your handlers are slower than the feed; price updates are being merged (order updates never are) |
| `SubscriptionLimitException` | More than 1,000 touchline and depth subscriptions on one stream. Unsubscribe some |
| `InvalidOperationException` from `RunForever()` | It was called inside a stream handler; call it from your own thread |
| A UI control throws "cross-thread operation not valid" | Stream events run on the SDK's thread: marshal to the UI thread ([how](threads-and-cancellation.md#stream-events-in-winforms-and-wpf)) |

### Unexpected data

A `ResponseParseException` means TradeSmart sent something the SDK would not guess at: `Body` holds
the redacted response. Please report it with the body.

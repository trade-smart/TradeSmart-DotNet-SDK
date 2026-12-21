# Logging

The SDK logs through `Microsoft.Extensions.Logging` (`ILogger`), the logging abstraction of .NET.
It never configures logging and never writes to the console: hand it your `ILoggerFactory` in
`ClientConfig.LoggerFactory`, and its lines go wherever your application's logs go. Without one it
logs nothing. The snippets use the usings of the
[guide's introduction](README.md#about-the-code-on-these-pages).

## Plugging in your logging library

The console logger (package `Microsoft.Extensions.Logging.Console`):

```csharp
using var loggerFactory = LoggerFactory.Create(builder => builder
    .AddSimpleConsole(options => options.SingleLine = true)
    .SetMinimumLevel(LogLevel.Information)
    .AddFilter("tradesmart.transport", LogLevel.Warning));
var config = new ClientConfig { LoggerFactory = loggerFactory };
using var logged = TradeSmart.FromEnv(config);
logged.Profile(); // nothing is logged for a read that succeeds at once; orders log one line each
```

In an application built on the .NET generic host (`Host.CreateApplicationBuilder`, ASP.NET Core, a
worker service), take the host's `ILoggerFactory` from dependency injection and pass it the same way;
its configuration (`appsettings.json`'s `Logging` section) then applies to the SDK's categories too.

Serilog (packages `Serilog.Extensions.Logging` and a sink such as `Serilog.Sinks.File`):

<!-- no-compile -->
```csharp
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.File("trading-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();
using var loggerFactory = LoggerFactory.Create(builder => builder.AddSerilog(dispose: true));
using var client = TradeSmart.FromEnv(new ClientConfig { LoggerFactory = loggerFactory });
```

NLog (package `NLog.Extensions.Logging`, with your `nlog.config`):

<!-- no-compile -->
```csharp
using NLog.Extensions.Logging;

using var loggerFactory = LoggerFactory.Create(builder => builder.AddNLog());
using var client = TradeSmart.FromEnv(new ClientConfig { LoggerFactory = loggerFactory });
```

## Logger names

| Category | What it logs |
| --- | --- |
| `tradesmart` | The client |
| `tradesmart.transport` | Requests, retries and waits; redacted payloads when `LogPayloads` is on |
| `tradesmart.orders` | One line per order call, with its outcome ([Orders: logging](orders.md#order-logging)) |
| `tradesmart.stream` | The stream: connection, backlog merging, handler errors |
| `tradesmart.instruments` | Script-master downloads and re-checks |

## What is logged

- **Information:** one line per order call (`PlaceOrder accepted order_id=... in 42 ms`) and a
  summary per complete sliced order; in the category `tradesmart`, one line when a sandbox
  client or stream is built (`sandbox environment: REST host <host>`; nothing in production). A production client or stream
  with an address on the sandbox host logs a warning for each such field (see [The sandbox](sandbox.md#go-live)).
- **Warning:** an order whose outcome is unknown (`PlaceOrder: order status unknown; check orders()
  before acting`), a sliced order that stopped part-way, a stream connection that was lost,
  closed by the server or silent (see [Streaming](streaming.md)), a stream falling behind or receiving an
  oversized message, a script-master re-check that failed, a stream handler that did not finish in
  time at `Stop`, messages a stop left undelivered to a `MessageAsync` handler (how many, and how many
  were order or position updates).
- **Debug:** details such as retries and their delays, rate-limit waits and the stream's closing;
  with `LogPayloads = true`, the request payload of each call, redacted (response bodies are never
  logged).

### Transport lines (Debug, `tradesmart.transport`)

Each response, each retry and each client-side rate-limit wait writes one line, so a slow call
shows where its time went; a final failure is the exception, not a line. Times are whole
milliseconds; a wait is rounded up.

| When | Line |
| --- | --- |
| A response arrived | `POST /GetQuotes -> HTTP 200 stat=Ok in 120 ms` |
| A read failed and will be retried, just before the back-off | `POST /GetQuotes attempt 1 failed (read_timeout); retrying in 512 ms` |
| The client-side rate limit makes a call wait, just before the wait | `GetOptionChain: client-side rate limit option_chain (5 per second); waiting 1000 ms` |

- The retry line gives the number of the attempt that failed (1 for the first), its failure kind
  (one of the twelve retried kinds: `server`, `rate_limit`, `network`, `request_timeout`,
  `connect_error`, `connect_timeout`, `pool_timeout`, `read_timeout`, `write_timeout`,
  `connection_reset`, `remote_protocol_error`, `decoding_error`) and the delay
  before the next attempt (the back-off, or the server's `Retry-After` on an HTTP 429). Order calls
  and the other state-changing calls are never retried, so they never write it.
- The wait line names the rate group (`orders`, `quotes`, `tpseries`, `option_chain`) and the
  window that is full. A call refused instead of waiting (`RateLimitMode = "raise"`, or an order
  that would wait longer than `OrderRateLimitMaxWait`) writes no wait line; it throws
  `RateLimitException`.
- These lines carry the endpoint, numbers and fixed words only: never a header, a token, a body or
  an exception message.

The lines are written with the `LoggerMessage` source generator (no boxing, Native AOT safe), and
structured placeholders carry only values that were already redacted.

## Secrets are masked

Tokens, secret keys, checksums and authorisation codes never reach a log line: every message passes
through the same redaction as exception messages, by key name and by pattern, before it reaches your
logger. Order lines carry the endpoint, the outcome word, the order id and the time taken, never a
price, a symbol or a payload. `LogPayloads` is off by default; when you turn it on, each request
payload is logged redacted at Debug (`POST /PlaceOrder payload={...}`); response bodies are never
logged.

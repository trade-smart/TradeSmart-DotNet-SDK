# Configuration

Every setting of the SDK lives in one immutable record, `ClientConfig`, shared by the client and the
stream. The defaults suit most users; this page explains each setting, the environment variables,
the saved login, rate limits, retries and connections. The snippets use the usings of the
[guide's introduction](README.md#about-the-code-on-these-pages).

```csharp
var config = new ClientConfig { ReadTimeout = 20, RateLimitMode = "raise" };
using var configured = TradeSmart.FromEnv(config);
Console.WriteLine(configured.Config.ReadTimeout); // 20
var slower = config with { ConnectTimeout = 10 }; // a changed copy
```

**All durations are in seconds**, as `double`. The client and the stream validate the configuration
when they are created (`config.Validate()` does it yourself): an invalid value throws
`ConfigurationException`, whose message names the setting and never repeats the value. An object
initializer cannot check its values while it runs, so an invalid configuration is reported when a
client or stream receives it, not when the record is built.

`ClientConfig.FromDictionary(...)` takes the contract's snake_case setting names with untyped
values, validated as the Python SDK validates them (for configuration read from a file):

```csharp
var fromFile = ClientConfig.FromDictionary(new Dictionary<string, object?>
{
    ["read_timeout"] = 20,
    ["rate_limit_mode"] = "raise",
    ["max_retries"] = 3,
});
Console.WriteLine(fromFile.MaxRetries); // 3
```

An unknown name is a `ConfigurationException`, and so is a value of the wrong kind (`2.0` or `true`
for an integer setting).

## All settings

| Setting | Default | What it does |
| --- | --- | --- |
| `BaseUrl` | `https://v2api.tradesmartonline.in/NorenWClientAPIv2` | The REST base URL (a trailing `/` is removed). For the sandbox use `Environment`, never hand-set addresses ([Environments](#environments-production-and-sandbox)) |
| `WsUrl` | `wss://v2api.tradesmartonline.in/NorenWSAPI/` | The stream's URL (sandbox: use `Environment`) |
| `AuthorizeUrl` | `https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth` | The login page `LoginUrl()` builds on (sandbox: use `Environment`) |
| `ScriptMasterBaseUrl` | `https://v2api.tradesmartonline.in` | Where the script master is downloaded from (sandbox: use `Environment`) |
| `ConnectTimeout` | 5 | Seconds to open a connection |
| `ReadTimeout` | 10 | Seconds to wait for a response (and the longest pause in a download's body) |
| `MaxRetries` | 2 | Retries of a read after a network failure, a timeout, HTTP 429 or a server error |
| `BackoffBase`, `BackoffCap` | 0.5, 8 | The retry delay grows from the base to the cap (randomised) |
| `RateLimitMode` | `"wait"` | `"wait"` for a free slot, or `"raise"` `RateLimitException` at once |
| `OrderRateLimitPerSecond` | 10 | Order calls per second: place, modify, cancel and exit (up to 30 with an algo ID) |
| `OrderRateLimitPerMinute` | 600 | Order calls per rolling minute: place, modify, cancel and exit (1 to 600) |
| `OrderRateLimitMaxWait` | 1 | The longest an order waits for a slot in `"wait"` mode |
| `AlgoId` | `null` | An exchange-approved algo ID, sent on every `PlaceOrder` and `ModifyOrder` |
| `UserAgent` | `tradesmart-dotnet/2.3.0` | The `User-Agent` of every request |
| `LogPayloads` | `false` | Log each request payload, redacted, at Debug (never a response body) |
| `CheckTokenExpiry` | `true` | Refuse an expired token before sending (`false` lets the server decide) |
| `HeartbeatInterval` | 30 | Seconds between stream heartbeats |
| `WsAuthTimeout` | 10 | Seconds to wait for the stream's login reply |
| `ReconnectMaxAttempts` | 20 | Stream reconnect attempts (`null`: no limit) |
| `ReconnectBackoffBase`, `ReconnectBackoffCap` | 1, 60 | The reconnect delay grows from the base to the cap |
| `KeepaliveExpiry` | 50 | Seconds an idle connection is kept |
| `MaxConnections` | 10 | Concurrent connections per client |
| `MaxKeepaliveConnections` | 5 | Validated and kept; see [Deviations](deviations.md#connections-and-http) |
| `StreamBacklogLimit` | 1000 | Undelivered stream messages before price updates are merged |
| `MaxResponseBytes` | 67108864 (64 MiB) | The longest response body read (REST replies and script-master downloads); a longer one is abandoned: a read throws `NetworkException`, not retried, and an order call `OrderStatusUnknownException`. Not in Python; `FromDictionary` name `max_response_bytes` ([Deviations](deviations.md#size-limits)) |
| `InstrumentsDir` | `null` | The script-master folder (`null`: the user cache folder) |
| `ScriptMasterRefreshTime` | `"07:00"` | TradeSmart's daily script-master refresh, IST |
| `ScriptMasterRecheckMinutes` | 15 | How often a stale file is re-checked |
| `Environment` | `null` | `TradeSmartEnvironment.Production`, `TradeSmartEnvironment.Sandbox` or `null` (not set: `FromEnv()` takes `TRADESMART_ENVIRONMENT`, else production). Use this setting for the sandbox, never its addresses set by hand. `FromDictionary` name `environment` (`"production"` or `"sandbox"`) |
| `LoggerFactory` | `null` | Your `ILoggerFactory` ([Logging](logging.md)); not a contract setting |

## Environment variables and the saved login

`TradeSmart.FromEnv()` and `TradeSmartStream.FromEnv()` look credentials up in this order:

| Value | Source |
| --- | --- |
| Client ID | `TRADESMART_CLIENT_ID`, else the saved login's |
| Access token | `TRADESMART_ACCESS_TOKEN` (only together with `TRADESMART_CLIENT_ID`), else the saved login's token when it was issued for the same Client ID. An expired saved login is not used |
| App Key, Secret Key | `TRADESMART_APP_KEY`, `TRADESMART_SECRET_KEY` (the client only): allow `GenerateSession()` when there is no token |
| Token file | `TRADESMART_TOKEN_FILE`, else `%APPDATA%\tradesmart\token.json` on Windows, else `$XDG_CONFIG_HOME/tradesmart/token.json` (fallback `~/.config/tradesmart/token.json`) |

The rows above are production's. In the sandbox the same values come from `TRADESMART_SANDBOX_CLIENT_ID`, `TRADESMART_SANDBOX_ACCESS_TOKEN`, `TRADESMART_SANDBOX_APP_KEY`, `TRADESMART_SANDBOX_SECRET_KEY` and `TRADESMART_SANDBOX_TOKEN_FILE` (default file `sandbox-token.json` in the same folder as `token.json`), and `TRADESMART_ENVIRONMENT` selects the environment ([Environments](#environments-production-and-sandbox)).

Every value is stripped of surrounding whitespace; a blank one (whitespace only) counts as unset. A
token set without a Client ID is a `ConfigurationException`: a token from the environment is never
paired with the saved login's Client ID.

**The saved login is shared with every TradeSmart SDK** (Python, JavaScript, Java, Go and Rust): this SDK's login
command (`dnx TradeSmart.Tool login`, [The login command](login.md)) and theirs write the same file (created
readable only by you, replaced atomically). On Linux and macOS the .NET SDK refuses a token file that
is open to group or others; on Windows the .NET SDK and its login command write the file with an
access list that gives access to you only (and to the Administrators group too when an elevated
process writes it, as that group then owns new files), nothing inherited from the folder
([Getting started](getting-started.md#3-log-in-once-a-day), [Deviations](deviations.md)).

Without `FromEnv`, pass the values yourself:

```csharp
var options = new TradeSmartOptions
{
    AccessToken = Environment.GetEnvironmentVariable("MY_TOKEN_VARIABLE"),
    Config = new ClientConfig { ReadTimeout = 15 },
};
using var manual = new TradeSmart("YOUR_CLIENT_ID", options);
Console.WriteLine(manual); // the client id and the environment only, never a token
```

## Environments: production and sandbox

The four addresses in the table above (`BaseUrl`, `WsUrl`, `AuthorizeUrl`, `ScriptMasterBaseUrl`) are
production's. To reach TradeSmart's sandbox, use the `Environment` setting (or
`TRADESMART_ENVIRONMENT`), **never** the sandbox addresses set by hand: the switch also separates the
login, the saved files and the variables, and refuses the production host in a sandbox client. Guide:
[The sandbox](sandbox.md).

- **Where it is decided.** `ClientConfig.Environment` is `null` (not set) by default. Only
  `FromEnv()` (clients and streams) reads `TRADESMART_ENVIRONMENT`, which takes `production` or
  `sandbox` (spaces and case ignored; anything else throws `ConfigurationException`). A config that
  sets `Environment` decides; a variable that names the other environment is a
  `ConfigurationException`. The constructors `new TradeSmart(...)` never read the variable.
- **Sandbox addresses.** In the sandbox every address left at its default is replaced by the
  constants `ClientConfig.SandboxBaseUrl` (`https://kambala-uat.tradesmartonline.in/NorenWClientAPIV2`),
  `SandboxWsUrl` (`wss://kambala-uat.tradesmartonline.in/NorenWSAPIExtra/`),
  `SandboxAuthorizeUrl` (`https://kambala-uat.tradesmartonline.in/OAuthlogin/authorize/oauth`)
  and `SandboxScriptMasterBaseUrl` (production's `https://v2api.tradesmartonline.in`).
  A sandbox client refuses the production host in `BaseUrl`, `WsUrl` or `AuthorizeUrl`.
- **Reusing a config.** A sandbox client's `Config` holds the sandbox addresses, and a copy
  (`client.Config with { Environment = TradeSmartEnvironment.Production }`) keeps them even though the
  environment changed: build a production client from a new `ClientConfig` instead. A production client
  or stream on the sandbox host logs one Warning in the category `tradesmart` for each such address:
  `environment 'production' uses the sandbox host in base_url; for the sandbox set environment sandbox; for production build the client from a default config, not from a sandbox client's config`
  (also `ws_url`, `authorize_url`).
- **Variables.** Production reads `TRADESMART_CLIENT_ID`, `TRADESMART_ACCESS_TOKEN`,
  `TRADESMART_APP_KEY`, `TRADESMART_SECRET_KEY` and `TRADESMART_TOKEN_FILE`; the sandbox reads
  only `TRADESMART_SANDBOX_CLIENT_ID`, `TRADESMART_SANDBOX_ACCESS_TOKEN`,
  `TRADESMART_SANDBOX_APP_KEY`, `TRADESMART_SANDBOX_SECRET_KEY` and
  `TRADESMART_SANDBOX_TOKEN_FILE`. Neither reads the other's.
- **Reading it back.** `Environment` on a client or stream is `Production` or `Sandbox`;
  `ToString()` shows it, and a sandbox client or stream logs one INFO line when it is built
  (`sandbox environment: REST host <host>`).

## Rate limits and retries

The SDK enforces these limits per client instance (shared by every thread and task using that
client):

| Calls | Per second | Per minute |
| --- | --- | --- |
| `PlaceOrder`, `ModifyOrder`, `CancelOrder` and `ExitOrder` (and `PlaceMultiOrder` via `Request()`): one shared limit, the `orders` group | `OrderRateLimitPerSecond` (10; up to 30 with `AlgoId`) | `OrderRateLimitPerMinute` (600; 1 to 600) |
| `Quote` (and `GetQuotesMultiple` via `Request()`) | 100 | 1,000 |
| `HistoricalData` | 100 | 500 |
| `OptionChain` (and `GetOptionChain` via `Request()`) | 5 | 60 |
| everything else, GTT, OCO and iceberg calls included | no limit | no limit |

The `OptionChain` limit is fixed, not a `ClientConfig` setting: the SDK limits `GetOptionChain` to 5
calls a second and 60 a minute to protect the service. It follows `RateLimitMode` like the others. A
[live option chain](streaming.md#live-option-chains) on the stream sends no REST request at all.

- `"wait"` mode (default): a call waits for a free slot. An order waits at most
  `OrderRateLimitMaxWait` (1 s); if it would need longer it throws `RateLimitException` (with
  `RetryAfter`) and is not sent. Reads keep waiting. The `Async` forms wait without holding a
  thread.
- `"raise"` mode: the call throws `RateLimitException` at once (`HttpStatus` `null`).
- Two clients do not share a limiter: use one client per account and process.

**Retries.** Only read calls are retried, only after `NetworkException` (not for a reply over
`MaxResponseBytes`), `RequestTimeoutException`, HTTP 429 and server errors, up to `MaxRetries`
times with a growing, randomised delay, or the server's `Retry-After` when it is a plain number of
seconds (an HTTP date is ignored). Order calls, the login token exchange and the GTT, OCO and
iceberg writes are **never** retried, and a script-master download is a single attempt. A read with
the defaults can take about 3 × (`ConnectTimeout` + `ReadTimeout`) plus the back-off, roughly 50
seconds; bound a whole call with your own token
([Threads, UI programs and cancellation](threads-and-cancellation.md#timeouts)).

## Connections

- **One `HttpClient` per client**, over the SDK's own `SocketsHttpHandler`: redirects are never
  followed, cookies are off, HTTP/1.1 exactly, at most `MaxConnections` connections, idle ones closed
  after `KeepaliveExpiry` seconds. A request waiting for a free connection longer than its timeout
  fails without being sent. Create one client per process and keep it all day; dispose it at the end.
- **Connections are renewed every 10 minutes.** A connection in steady use never goes idle, so the
  SDK retires each pooled connection after 10 minutes and opens a new one, which looks the API host
  up again: a process kept up all day follows a DNS change (a failover) instead of talking to the
  old address until the connection breaks. A connection is retired only between requests, never in
  the middle of one, so an order is never cut or resent by it; the cost is one new connection (TCP
  and TLS handshake) per connection every 10 minutes. This is fixed, not a setting.
- **Proxies** come from the system default proxy (`HttpClient.DefaultProxy`: the Windows Internet
  Options, or `HTTPS_PROXY` on Linux and macOS), so a trading machine behind a corporate proxy works
  as other .NET programs do. There is no proxy setting.
- **No custom HTTP handler.** You cannot inject your own `HttpMessageHandler`: a handler chain could
  follow redirects or resend an order body the SDK cannot see
  ([Deviations](deviations.md#connections-and-http)).
- **Plain URLs.** `http://` and `ws://` URLs are accepted (a local test server); keep the defaults
  for real trading.

## Low-latency setup

1. **Host close to TradeSmart.** Run on a server with a short, stable path to
   `v2api.tradesmartonline.in`, typically in India, with a fixed public IP that is your registered
   static IP.
2. **Warm start.** Create one client per process and keep it all day. Make a cheap read
   (`client.Profile()`) shortly before you expect to trade, so a connection is open; orders reuse
   warm connections (and are still sent at most once). Connections are renewed every 10 minutes, so
   the first request on a renewed connection pays a new TCP and TLS handshake; a cheap read every few
   minutes while you trade keeps that cost off your orders.
3. **Fast stream handlers.** Do the minimum in a handler (update state, hand work to a `Channel`). A
   slow handler delays every later message of that stream.
4. **Native AOT.** The SDK uses no reflection-based JSON and is marked trimming- and AOT-compatible
   (analyzer-checked), so it is ready for `PublishAot` in a fast-starting trading process; test your own
   published application.

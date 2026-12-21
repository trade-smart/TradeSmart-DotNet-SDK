# Changelog

All notable changes to the TradeSmart SDK for .NET (NuGet package `TradeSmart`) are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [2.3.0] — 2026-12-21

Default `User-Agent`: `tradesmart-dotnet/2.3.0`. A minor release: the sandbox switch, which lets the
same program run against TradeSmart's sandbox (its test environment) and against your live account.

### Added

- **`ClientConfig.Environment`** (a `TradeSmartEnvironment?`: `Production` or `Sandbox`; not set,
  `null`, means production), the enum `TradeSmartEnvironment`, the four constants
  `ClientConfig.SandboxBaseUrl`, `SandboxWsUrl`, `SandboxAuthorizeUrl` and
  `SandboxScriptMasterBaseUrl`, and the property `Environment` on `TradeSmart` and `TradeSmartStream`.
  In the sandbox every address left at its production default is replaced when the client or stream is
  built, and the production host, a non-ASCII host and a `%` or `\` in the host part (an encoded host)
  are refused in `BaseUrl`, `WsUrl` and `AuthorizeUrl`. `ToString()` of a client or stream shows the
  environment, and a sandbox client or stream logs one INFO line (`sandbox
  environment: REST host <host>`). Any other value of the `FromDictionary` key `environment` is a
  `ConfigurationException`.
- **`TRADESMART_ENVIRONMENT`**, read by `FromEnv()` on the client and the stream and by the `login`, `token-path` and
  `logout` commands, nowhere else (`production` or
  `sandbox`; a bad value, or one that contradicts the config, is a `ConfigurationException`). The
  sandbox reads its own variables (`TRADESMART_SANDBOX_CLIENT_ID`, `TRADESMART_SANDBOX_ACCESS_TOKEN`,
  `TRADESMART_SANDBOX_APP_KEY`, `TRADESMART_SANDBOX_SECRET_KEY`, `TRADESMART_SANDBOX_TOKEN_FILE`) and
  its own saved login; neither environment reads the other's.
- **`dnx TradeSmart.Tool login --sandbox`**, also `token-path --sandbox` and `logout --sandbox` (or
  `TRADESMART_ENVIRONMENT=sandbox`): the sandbox login page, `sandbox-token.json` (it holds
  `"environment": "sandbox"`) and `sandbox-credentials.json`. The command never saves over or removes a
  login of the other environment, and a client refuses a saved login of the other environment.
- The guide [The sandbox](docs/sandbox.md), the example `examples/SandboxCheck` and the conformance
  vectors `environment.json`.
- Messages that say which environment is in use: a refusal from the server (`AuthenticationException`,
  also a `GenerateSession` refusal, `GenAcsTok failed: <reason>`) ends with
  ` (this client: <environment>, <host>)`, a stream's authentication refusal with
  ` (this stream: <environment>, <host>)`; when `TRADESMART_ENVIRONMENT=sandbox` chose the sandbox,
  `FromEnv()` errors (also the first call of a client built without a token) end with
  `(selected by TRADESMART_ENVIRONMENT=sandbox; unset it, or set it to production, for your live account)`,
  which the `login`, `token-path` and `logout` commands also print; a production `FromEnv()` that finds no
  production login but a sandbox one says ` (a sandbox login exists at <path>; ...)`; a production client
  or stream holding a sandbox address (a config copied from a sandbox client) logs a Warning
  `environment 'production' uses the sandbox host in <field>; ...`.
- `login --sandbox` prompts read `Sandbox client id: `, `Sandbox app key: ` and `Sandbox secret key: `,
  and right before asking for a value whose production variable is set it says so on stderr
  (`TRADESMART_CLIENT_ID is ignored in the sandbox; set TRADESMART_SANDBOX_CLIENT_ID`; the value is never
  shown).
- The Docker `login` service passes `TRADESMART_ENVIRONMENT` and the `TRADESMART_SANDBOX_*` variables
  (not the token-file variables).

### Changed

- **One stream per login is now documented, and the log says when it is the likely problem.** TradeSmart
  keeps only the newest stream connection of a login, so two streams of one login close each other in a
  loop. When the server closes a stream normally (code 1000), the warning now reads `WebSocket connection
  closed by the server (code 1000); reconnecting. If this repeats, another stream is probably using this
  login: ...` instead of `WebSocket connection lost; reconnecting`. Reconnecting itself is unchanged.
- **The live option chain takes common names on BFO.** `stream.OptionChain(Exchange.BFO, "SENSEX",
  parameters)` now opens the options the exchange files under `BSXOPT`; so do `BANKEX`, `SENSEX50` and
  the BSE stock names. The codes work as before. When nothing matches on BFO, the error lists the
  closest names with their codes (`SENSEX (BSXOPT)`).
- `Config` of a client or stream holds the resolved configuration (its `Environment` set);
  `ClientConfig.Default` itself leaves it unset.
- For production users: `ToString()` of a client or stream now also shows `environment=production`;
  `Config` of a client built from a configuration that leaves `Environment` unset reports
  `TradeSmartEnvironment.Production`, so the record no longer equals the configuration passed in;
  `FromEnv()` throws a `ConfigurationException` when `TRADESMART_ENVIRONMENT` holds anything but
  `production` or `sandbox` (blank is unset), instead of ignoring it; and `dnx TradeSmart.Tool login`
  and `logout` first read the existing token file's environment: they refuse to save over, or remove,
  a sandbox login.
- The login and logout refusals of the other environment's login name the command that removes it:
  `<path> holds a <environment> login; use another --token-file, or remove it with: dnx TradeSmart.Tool logout [--sandbox] --token-file <path>`
  and `<path> holds a <environment> login; not removed; remove it with: ...`, followed by
  ` (PowerShell)` when only PowerShell takes the quoted path and by ` (unset TRADESMART_ENVIRONMENT first)`
  when that variable is set; the forget-keys hints get the same ` (PowerShell)` mark.
- The sandbox login's last line says when `FromEnv()` uses the saved file: `... uses it when the config
  sets environment sandbox or TRADESMART_ENVIRONMENT=sandbox.`
- `TradeSmartStream.FromClient` with a config naming the other environment now ends
  `...; leave Environment unset in the stream's config (or pass no config) and the stream takes the client's`.
- A `FromEnv()` error about a saved login of the other environment names the login command once.
- `HistoricalData` (`TPSeries`) calls are now limited client-side to 500 per minute (was 1000); the per-second limit
  (100) and the quote limits are unchanged.

## [2.2.0] — 2026-12-08

**TradeSmart SDK behaviour 2.0 — full.** The first release of the .NET SDK. Every item of the shared
behaviour contract, required and recommended, is implemented, and every conformance vector file and
test fixture is covered (a vector file without a test class fails the suite; the 17 cases C# cannot
express are pinned with their reasons). The version, 2.2.0, matches the Python and JavaScript SDKs'
release with the live option chain.

### Added

- `PriceBandException` (a subtype of `OrderRejectedException`) and `Rejections.Kind(string?)`: an
  order refused for its price, the exchange's price band (LPP) or a circuit limit, is a
  `PriceBandException` on `PlaceOrder`, `PlaceMultiOrder` (through `Request`), `ModifyOrder` and
  `ExitSNOOrder`; `Rejections.Kind` reads the same texts from an order-book row's `RejectReason`.
  Code that catches `OrderRejectedException` or `ApiException` still catches every refusal; a sliced
  order's slice refused this way records it as the result's `Error`. The live-order driver reports it
  as `OrderRejectedError`.
- `TradeSmart`, one client with a blocking and an `Async` form of every REST method of the contract
  (each taking an optional `CancellationToken`; `LoginUrl` and `SetAccessToken` need no network and
  have no `Async` form): login (`LoginUrl`, `GenerateSession`), account reads
  (`Profile`, `Margins`, `Positions`, `Holdings`, `Orders`, `OrderHistory`, `Trades`), orders
  (`PlaceOrder`, `ModifyOrder`, `CancelOrder`, `ExitOrder`, `OrderMargin`), `PlaceSlicedOrder`, GTT
  orders (`PlaceGtt`, `ModifyGtt`, `CancelGtt`, `PendingGtts`, `TriggeredGtts`, `GttAlertTypes`), OCO
  orders (`PlaceOco`, `ModifyOco`, `CancelOco`, with `OcoLeg` and the readers `IsOco`, `StopLoss` and
  `Target` on `Gtt` and `TriggeredGtt`), market data (`SearchInstruments`, `Quote`, `SecurityInfo`,
  `OptionChain`, `HistoricalData`, `DailyHistory`), the script master (`Instruments`,
  `DownloadInstruments`) and the low-level `Request()`. `Instruments` parses a file once and returns
  the same read-only list until the file changes; callers that find the file stale at the same time
  share one download ([Instruments](docs/instruments.md)).
- `TradeSmartStream`: touchline, depth, order and position subscriptions over the WebSocket, with
  heartbeats, reconnects with back-off and resubscription; .NET events, async handlers
  (`MessageAsync`, `StateChangedAsync`) and `ReadAllAsync`; snapshots; the backlog merge rule; live
  option chains (`OptionChain`, `LiveOptionChain`) fed by touchline ticks with no REST request (a
  chain disposed from its own first `Updated` is returned closed; `OptionChain` throws "closed"
  only when the stream closed it). Messages a stop leaves undelivered to `MessageAsync` are counted
  in one Warning that says how many were order or position updates.
- Order safety: state-changing calls are never retried and sent at most once (a request body that
  can be written only once, no `Expect: 100-continue`, no redirects); an ambiguous outcome is
  `OrderStatusUnknownException`, decided by each endpoint's exact success word; one outcome line per
  order on the `tradesmart.orders` logger. An order cancelled while it waits for a free connection
  ends cancelled with nothing sent and no outcome line, even when a connection frees at that moment.
- Debug lines on `tradesmart.transport` for every retry of a read (attempt, failure kind, delay) and
  every client-side rate-limit wait (group, window, wait) ([Logging](docs/logging.md)).
- Order rate limit of 600 calls a minute, modifications and cancellations included (TradeSmart,
  2026-12-05): `ClientConfig.OrderRateLimitPerMinute` defaults to 600 (1 to 600; production enforced 200
  before). `PlaceOrder`, `PlaceMultiOrder`, `ModifyOrder`, `CancelOrder` and `ExitOrder` share one
  client-side limit, the `orders` group, in both windows (10 a second and 600 a minute by default,
  blocking and `Async` forms alike), so a modify, cancel or exit in a heavy burst waits up to
  `OrderRateLimitMaxWait` or throws `RateLimitException` (nothing sent) like a place; handle it on a
  cancel you send in a hurry. GTT, OCO and iceberg calls are not counted. The refusal message names
  the group `orders` (`client-side rate limit for orders (600 per minute)`), where the group was named
  `place_order` in the shared contract before. `PlaceSlicedOrder`'s up-front minute check counts the
  modifies and cancels already sent. An account the vendor has not moved to 600 lowers
  `OrderRateLimitPerMinute` ([Orders](docs/orders.md#rate-limits)).
- Pooled connections are renewed every 10 minutes (between requests only), so a client kept up all
  day follows a DNS change of the API host.
- `ClientConfig.MaxResponseBytes` (64 MiB by default): a REST reply or script-master download longer
  than it is abandoned while it is read; a read throws `NetworkException` (not retried), an order call
  `OrderStatusUnknownException` ([Deviations](docs/deviations.md#size-limits)). Response bodies are
  read into one buffer, without the extra copies.
- `decimal` prices and money everywhere, exact JSON numbers, culture-independent wire text,
  `PriceInput`, `TimeInput` (a local or unspecified `DateTime` is refused), `Prices.RoundToTick`.
- `FromEnv()` with the saved login shared with the Python, JavaScript and Java SDKs. The token file
  and the saved keys are written readable only by you: mode `0600` in a `0700` folder on Linux and
  macOS, and on Windows an owner-only access list with nothing inherited from the folder (the
  Administrators group also gets access when an elevated process writes the file, as that group then
  owns new files; a save that cannot set the list fails and writes nothing). A token or keys file
  that is empty, not a regular file (a FIFO, a device) or over 64 KiB is refused without being read,
  so `TRADESMART_TOKEN_FILE` pointing at a pipe cannot make `FromEnv()` hang. On Linux and macOS
  the login command restricts an existing default `tradesmart` folder that group or others can
  access to its owner, and warns about any other folder they can write to.
- Logging through `Microsoft.Extensions.Logging` with secrets redacted; the only runtime dependency.
- Marked trimming- and AOT-compatible (analyzer-checked).
- Verifiable releases: the packages are built with one pinned .NET SDK from locked restores
  (committed `packages.lock.json` files, nuget.org only), and each GitHub Release carries both
  packages, the symbols package, their assemblies and a CycloneDX SBOM of each package, all with
  build-provenance attestations ([Verifying a release](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/SECURITY.md#verifying-a-release)).
- Option Greeks (`TradeSmartOnline.Sdk.Greeks`): `TradeSmart.OptionGreeks` / `OptionGreeksAsync` with
  `OptionGreeksParams` (Black-76 on the selected future with the carry to the option's expiry, or
  Black-Scholes-Merton on a spot price; a `Status` on every result), and the pure functions
  `OptionPricing.Black76`, `BlackScholes`, `ImpliedVolatility` and `GreeksFromPrice`.
- Option analytics (`TradeSmartOnline.Sdk.Analytics`): `TradeSmart.OptionChainSnapshot` (with
  `Pcr()` and `MaxPain()`; the `Async` form runs at most 10 quotes at a time and sends no further
  quote after an error that is not specific to one contract), `TradeSmart.Buildup`, and
  `Analytics.Pcr`, `MaxPain`, `ClassifyBuildup` and `BuildupFromSnapshot` for a stream snapshot.
  `ClassifyBuildup` takes `decimal?` changes or changes of any other number type (`double`, `int`, ...;
  a NaN or infinite change is `NEUTRAL`), and `BuildupFromSnapshot` also takes a dictionary whose
  values are numbers or text.
- The login command, the .NET tool `TradeSmart.Tool` (command `tradesmart`, run as
  `dnx TradeSmart.Tool login`; it runs on .NET 10 or any newer runtime): `login`, `token-path` and
  `logout`, a loopback redirect server with a paste fallback, and saved keys (`credentials.json`)
  shared with the other SDKs' login commands. The redirect server keeps at most 32 connections open
  (a new one closes the oldest idle one, or is refused when none is idle) and gives each 10 seconds
  for the request and the reply.
- The offline broker (`TradeSmartOnline.Sdk.Testing.OfflineBroker`): a local TradeSmart for tests,
  REST and stream on loopback, with orders, GTT and OCO, market and account data, failure drills
  (`Drills`) and stream drills; real clients and streams, no account or network.
- The user guide (with pages on the Greeks, analytics, the login command and testing with the offline
  broker), runnable examples (among them `Greeks`, `Analytics` and the xUnit project `OfflineBroker`,
  whose tests run in the SDK's suite), and tests that compile every C# block of the guide.

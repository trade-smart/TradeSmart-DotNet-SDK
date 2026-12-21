# Reference

Every public type of the TradeSmart SDK for .NET in one page. Each member's XML documentation (shown
by your IDE) has the details. The snippets use the usings of the
[guide's introduction](README.md#about-the-code-on-these-pages).

## Namespaces

| Namespace | What is in it |
| --- | --- |
| `TradeSmartOnline.Sdk` | `TradeSmart`, `TradeSmartOptions`, `ClientConfig`, `TradeSmartEnvironment`, `AccessToken`, `Secret`, `PriceInput`, `Prices`, `TimeInput`, `SdkVersion` |
| `TradeSmartOnline.Sdk.Params` | The parameters records (`PlaceOrderParams`, ...), `OcoLeg`, `RequestParams`, `Expect` |
| `TradeSmartOnline.Sdk.Models` | The response records (`Order`, `Position`, `Quote`, ...), the stream messages, `SlicedOrderResult`, `ChainRow`, `OptionChainSnapshot` |
| `TradeSmartOnline.Sdk.Enums` | The open enums (`Exchange`, `OrderType`, `Product`, `TransactionType`, `Validity`, `OrderStatus`, `GttAlertType`, `GttValidity`) and `Buildup` |
| `TradeSmartOnline.Sdk.Errors` | `TradeSmartException` and its subclasses, `FieldError` ([Errors](errors.md)) |
| `TradeSmartOnline.Sdk.Streaming` | `TradeSmartStream`, `TradeSmartStreamOptions`, `LiveOptionChain`, `OptionChainParams`, `ScripKey`, `StreamState` |
| `TradeSmartOnline.Sdk.Greeks` | `OptionPricing`, the records `Greeks` and `OptionGreeks` ([Option Greeks](greeks.md)) |
| `TradeSmartOnline.Sdk.Analytics` | `Analytics`, the records `MaxPain` and `BuildupReading` ([Option analytics](analytics.md)) |
| `TradeSmartOnline.Sdk.Testing` | `OfflineBroker`, `Instrument`, `OfflineOrder`, `OfflineRequest`, `Drills`, `Drill`, `DrillKind` ([Testing your code](testing.md)) |

The record `Greeks` and the class `Analytics` have their namespace's name (the contract's and the
other SDKs' names). With `using TradeSmartOnline.Sdk.Greeks;` and
`using TradeSmartOnline.Sdk.Analytics;` your code writes `Greeks` and `Analytics.Pcr(...)`; code
inside a `TradeSmartOnline.Sdk.*` namespace of its own writes `Greeks.Greeks` and
`Analytics.Analytics`.

## The client

`new TradeSmart(clientId, options)` or `TradeSmart.FromEnv(config)`. Thread-safe, `IDisposable` and
`IAsyncDisposable`; after `Dispose()` every call throws `ConfigurationException` and sends nothing.
`ToString()` shows the client id and the environment only. Properties: `ClientId`, `Config`, `AccessToken`,
`Environment` (`TradeSmartEnvironment.Production` or `Sandbox`; [The sandbox](sandbox.md)); the same property is on
`TradeSmartStream`.

Every method below except `LoginUrl()` and `SetAccessToken()` (no network, no `Async` form, no token)
also exists as `<Name>Async(...)` returning a `Task` of the same type, and both forms take an optional
trailing `CancellationToken`.

| Method | Endpoint | Returns |
| --- | --- | --- |
| `LoginUrl()` | (the login page) | `string` |
| `GenerateSession(code)` | `GenAcsTok` | `AccessToken` (also stored on the client) |
| `SetAccessToken(token)` | (none) | (a `string` or an `AccessToken`) |
| `Profile()` | `UserDetails` | `UserDetails` |
| `Margins()` | `Limits` | `Limits` |
| `Positions()` | `PositionBook` | `IReadOnlyList<Position>` |
| `Holdings(parameters?)` | `Holdings` | `IReadOnlyList<Holding>` |
| `Orders()` | `OrderBook` | `IReadOnlyList<Order>` |
| `OrderHistory(orderId)` | `SingleOrdHist` | `IReadOnlyList<OrderHistoryEntry>` |
| `Trades()` | `TradeBook` | `IReadOnlyList<Trade>` |
| `PlaceOrder(parameters)` | `PlaceOrder` | the order id |
| `ModifyOrder(orderId, parameters)` | `ModifyOrder` | the order id |
| `CancelOrder(orderId)` | `CancelOrder` | the order id |
| `ExitOrder(orderId, product)` | `ExitSNOOrder` | the order id |
| `OrderMargin(parameters)` | `GetOrderMargin` | `OrderMargin` |
| `PlaceSlicedOrder(parameters)` | `PlaceOrder`, one per slice | `SlicedOrderResult` |
| `PlaceGtt(parameters)` | `PlaceGTTOrder` | the alert id |
| `ModifyGtt(alertId, parameters)` | `ModifyGTTOrder` | the alert id |
| `CancelGtt(alertId)` | `CancelGTTOrder` | the alert id |
| `PlaceOco(parameters)` | `PlaceOCOOrder` | the alert id |
| `ModifyOco(alertId, parameters)` | `ModifyOCOOrder` | the alert id |
| `CancelOco(alertId)` | `CancelOCOOrder` | the alert id |
| `PendingGtts()` | `GetPendingGTTOrder` | `IReadOnlyList<Gtt>` |
| `TriggeredGtts()` | `GetTrgOi` | `IReadOnlyList<TriggeredGtt>` |
| `GttAlertTypes()` | `GetEnabledGTTs` | `IReadOnlyList<string>` |
| `SearchInstruments(text)` | `SearchScrip` | `IReadOnlyList<ScripMatch>` |
| `Quote(exchange, token)` | `GetQuotes` | `Quote` |
| `SecurityInfo(exchange, token)` | `GetSecurityInfo` | `SecurityInfo` |
| `OptionChain(exchange, tradingSymbol, strikePrice, count)` | `GetOptionChain` | `IReadOnlyList<OptionContract>` |
| `HistoricalData(exchange, token, parameters?)` | `TPSeries` | `IReadOnlyList<Candle>` |
| `DailyHistory(exchange, tradingSymbol, from, to)` | `EODChartData` | `IReadOnlyList<DailyCandle>` |
| `OptionGreeks(exchange, tradingSymbol, options?)` | the script master, `GetQuotes` (at most two) | `OptionGreeks` ([Option Greeks](greeks.md)) |
| `OptionChainSnapshot(exchange, tradingSymbol, strikePrice, count = 25)` | `GetOptionChain`, then `GetQuotes` per contract | `OptionChainSnapshot` ([Option analytics](analytics.md)) |
| `Buildup(exchange, token)` | `GetQuotes`, `TPSeries` | `BuildupReading` ([Option analytics](analytics.md#buildup)) |
| `Instruments(exchange)` | (the script-master file) | `IReadOnlyList<IReadOnlyDictionary<string, string>>` |
| `DownloadInstruments(exchange, parameters?)` | (the script-master file) | the file's path |
| `Request(endpoint, payload, parameters)` | any | `object?` |

The endpoint names are TradeSmart's; the SDK's own request-name table is the shared contract's.

### Low-level request

`Request()` calls any endpoint by name, with the same rules as the typed methods: the token, the
`jData` encoding, classification of the answer, the rate limits, and **never a retry when
`StateChanging` is true** (the known writes are always treated as state-changing).

```csharp
object? result = client.Request(
    "GetQuotes",
    new Dictionary<string, object?> { ["exch"] = "NSE", ["token"] = "3045" },
    new RequestParams { Expect = Expect.Object });
if (result is IReadOnlyDictionary<string, object?> body)
{
    Console.WriteLine(body.GetValueOrDefault("lp")); // numbers are their exact text
}
```

Payload values: `string`, `decimal`, integer types, `bool`, and nested dictionaries or `object?`
lists of them; anything else is an `ArgumentException` before sending. The result is a dictionary or
a list (`Expect.List`) of plain values, with JSON numbers as their exact text.

## Helpers

| Member | What it does |
| --- | --- |
| `Prices.RoundToTick(price, tickSize)` | Rounds to the nearest tick (half away from zero), as a `decimal`; overloads for `decimal`, `string`, `long` and `double` |
| `PriceInput` | A price argument: converts implicitly from `decimal`, `string`, `long`, `int` and `double` |
| `TimeInput` | A time argument: converts implicitly from `DateTimeOffset`, `DateOnly`, `DateTime` (UTC only at the call) and epoch seconds (`long`) |
| `AccessToken.Of(token, issuedAt)` | A token with its issue time; `ExpiresAt` is the next 06:00 IST; `IsExpired(TimeProvider)` |
| `Secret` | A masked text: `ToString()` is `***`, `Reveal()` gives the value |
| `ScripKey(exchange, token)`, `ScripKey.Parse("NSE|22")` | A stream instrument key |
| `SdkVersion.Version` | `"2.3.0"` |
| `TradeSmartEnvironment` | `Production`, `Sandbox`. Set with `ClientConfig.Environment` (a `TradeSmartEnvironment?`; `null` is not set), read with `TradeSmart.Environment` and `TradeSmartStream.Environment` ([The sandbox](sandbox.md)) |
| `ClientConfig.SandboxBaseUrl`, `SandboxWsUrl`, `SandboxAuthorizeUrl`, `SandboxScriptMasterBaseUrl` | The addresses a sandbox client uses ([The sandbox](sandbox.md)); never set them by hand |
| `SlicedOrderData.NoteKey`, `SlicedOrderData.SlicedResultKey` | The `Exception.Data` keys (`"TradeSmart.Note"`, `"TradeSmart.SlicedResult"`) of a cancelled sliced order |

```csharp
decimal limit = Prices.RoundToTick("1267.5321", "0.05"); // 1267.55
var key = ScripKey.Parse("NSE|22");
Console.WriteLine($"{limit} {key.Exchange} {key.Token} {SdkVersion.Version}");
```

## Greeks and analytics

| Member | What it does |
| --- | --- |
| `OptionPricing.Black76(forward, strike, years, rate, volatility, optionType)` | Black-76 price and Greeks on a future's price: a `Greeks` |
| `OptionPricing.BlackScholes(spot, strike, years, rate, volatility, optionType, dividendYield = 0)` | Black-Scholes-Merton on spot: a `Greeks` |
| `OptionPricing.ImpliedVolatility(optionPrice, underlying, strike, years, rate, optionType, model = "black76", dividendYield = 0)` | The volatility that reproduces a price, a `double?` |
| `OptionPricing.GreeksFromPrice(optionPrice, underlying, strike, years, rate, optionType, model = "black76", dividendYield = 0, tickSize = 0)` | IV and Greeks from a traded price, with a `Status` |
| `OptionPricing.DefaultRate`, `DefaultDividendYield`, `MinYears`, `NearExpiryYears` | `0.065`, `0`, one minute and thirty minutes in years |
| `Analytics.Pcr(rows, by = "oi")` | The put-call ratio of chain rows, a `decimal?` |
| `Analytics.MaxPain(rows)` | The max-pain strike and every candidate's payout, a `MaxPain?` |
| `Analytics.ClassifyBuildup(priceChange, oiChange)` | A `Buildup` state, from `decimal?` changes or changes of another number type |
| `Analytics.BuildupFromSnapshot(snapshot)` | A `BuildupReading` from a stream `Snapshot(key)`, or from a dictionary of numbers and text |

`Greeks` holds `Price`, `Iv`, `Delta`, `Gamma`, `Theta`, `Vega`, `Rho` (each a `double?`, never NaN),
`Status` and `YearsToExpiry`; `OptionGreeks` adds the inputs (`OptionTradingsymbol`, `OptionPrice`,
`UnderlyingTradingsymbol`, `UnderlyingPrice`, `Forward`, `SameExpiryFuture`, `Model`, `Rate`,
`DividendYield`, `Expiry`, `CalculatedAt`). `OptionChainSnapshot` holds `Exchange`, `Tradingsymbol`,
`Rows`, `Missing` and `FetchedAt`, with `Pcr(by)` and `MaxPain()`.

```csharp
using TradeSmartOnline.Sdk.Analytics;
using TradeSmartOnline.Sdk.Greeks;

Greeks g = OptionPricing.BlackScholes(24000, 24000, 30 / 365.0, OptionPricing.DefaultRate, 0.18, "PE", dividendYield: 0.012);
Buildup state = Analytics.ClassifyBuildup(-2.5m, 1500m); // SHORT_BUILDUP
Console.WriteLine($"{g.Price} {g.Delta} {state}");
```

## The offline broker

`new OfflineBroker(clientId = "OFFLINE01")` in `TradeSmartOnline.Sdk.Testing`: `IDisposable` and
`IAsyncDisposable`, thread-safe. `Client(config?)` and `Stream(options?)` build a real client and
stream pointed at it; `AddInstrument`, `SetQuote`, `Tick`, `SetCandles`, `SetFunds`, `SetHoldings`,
`SetPositions`, `SetUser` and `SetReply` set the market and the account; `Accept`, `Reject`, `Fill`,
`Cancel`, `Trigger` and `TriggerGtt` move orders; `FailNext(endpoint, drill)` with `Drills.Reject`,
`TimeoutAfterSend`, `ConnectError`, `RateLimit`, `ServerError`, `BadBody`, `SessionExpired`, and
`DropStream`, `RefuseStreamLogin`, `SilenceStream`, `ResumeStream` drill failures; `Orders`
(`OfflineOrder`), `Requests` (`OfflineRequest`), `ClientId`, `DefaultPlace`, `DefaultRejectMessage`
and `InstrumentsDir` report and configure ([Testing your code](testing.md)).

## The login command

The .NET tool `TradeSmart.Tool` (command `tradesmart`): `dnx TradeSmart.Tool login`, `token-path` and
`logout`, with `--token-file`, `--client-id`, `--app-key`, `--port`, `--listen-host`,
`--no-browser`, `--no-save-keys`, `--forget-keys` and `--sandbox`. Exit codes `0`, `1` (failed or cancelled) and
`2` (usage or configuration) ([The login command](login.md)).

## Parameters records

`PlaceOrderParams`, `ModifyOrderParams`, `OrderMarginParams`, `PlaceSlicedOrderParams`,
`PlaceGttParams`, `ModifyGttParams`, `PlaceOcoParams`, `ModifyOcoParams` (with `OcoLeg`),
`HoldingsParams`, `HistoricalDataParams`, `DownloadInstrumentsParams`, `OptionGreeksParams`, `RequestParams` and the
stream's `OptionChainParams`: `sealed record`s with `init` properties, immutable and reusable. Their
`ToString()` shows the type and the names of the set properties only.

## Enums

The wire enums are **open**: a `readonly record struct` holding the wire text, with static members
(`Exchange.NSE`), `Of(string)` (never fails), `Wire`, `IsKnown`, equality by wire text, and an
implicit conversion from `string`.

| Enum | Members |
| --- | --- |
| `Exchange` | `NSE`, `BSE`, `NFO`, `BFO`, `CDS`, `BCD`, `MCX` |
| `OrderType` | `LIMIT`, `MARKET`, `SL`, `SL_M` (wire `LMT`, `MKT`, `SL-LMT`, `SL-MKT`) |
| `Product` | `CNC`, `MIS`, `NRML`, `CO`, `BO`, `MTF` |
| `TransactionType` | `BUY`, `SELL` |
| `Validity` | `DAY`, `IOC`, `EOS` |
| `OrderStatus` | `PENDING`, `OPEN`, `TRIGGER_PENDING`, `COMPLETE`, `CANCELED`, `REJECTED` |
| `GttAlertType` | `LTP_ABOVE`, `LTP_BELOW`, `CHANGE_PERCENT_ABOVE`, ..., `OCO_BUY`, `OCO_SELL` |
| `GttValidity` | `DAY`, `GTT` |

```csharp
OrderType fromWire = OrderType.Of("SL-LMT");
OrderType later = "SOME-NEW-TYPE"; // kept, not an error
Console.WriteLine($"{fromWire == OrderType.SL} {later.IsKnown} {later.Wire}"); // True False SOME-NEW-TYPE
```

`StreamState` and `Buildup` are closed value sets and real C# `enum`s.

## Models

Generated `sealed record`s with `init` properties: `UserDetails`, `Limits`, `Position`, `Holding`
(with `HoldingInstrument`), `Order`, `OrderHistoryEntry`, `Trade`, `OrderMargin`, `Gtt`,
`TriggeredGtt` (with `OcoLegRow`, `OcoTrigger`, `OcoSide`), `ScripMatch`, `Quote`, `SecurityInfo`,
`OptionContract`, `Candle`, `DailyCandle`, `SlicedOrderResult`, `ChainRow`, `OptionChainSnapshot`;
and in their own namespaces `Greeks`, `OptionGreeks`, `MaxPain` and `BuildupReading`.
Prices and money are `decimal?`, quantities `long?`, ids and tokens `string?`, times
`DateTimeOffset?`; a value TradeSmart did not send is `null`, lists are never `null`. Every response
record keeps the redacted wire object in `Raw` (numbers as exact text) and the keys it does not name
in `Extra`.

## Streams

`TradeSmartStream`: `new TradeSmartStream(clientId, token, options)`, `TradeSmartStream.FromEnv(options)`,
`TradeSmartStream.FromClient(client, options)`.

| Member | What it does |
| --- | --- |
| `Start(timeout?)`, `StartAsync(ct)` | Connect; return once `CONNECTED` |
| `Stop(timeout?)`, `StopAsync()`, `Dispose()`, `DisposeAsync()` | Close (idempotent) |
| `RunForever()`, `RunForeverAsync(ct)` | Start if needed and wait until closed |
| `SubscribeTouchline` / `UnsubscribeTouchline`, `SubscribeDepth` / `UnsubscribeDepth` | Price subscriptions; the blocking forms never wait for the network, the `Async` forms take a token |
| `SubscribeOrders` / `UnsubscribeOrders`, `SubscribePositions` / `UnsubscribePositions` | Order and position updates (and `Async` forms) |
| `Touchline`, `Depth`, `OrderUpdate`, `Position`, `Message`, `Connected`, `Disconnected`, `Reconnected`, `StateChanged`, `Error` | Events |
| `MessageAsync`, `StateChangedAsync` | Async handlers |
| `ReadAllAsync(ct)` | The messages as an `IAsyncEnumerable<StreamMessage>` |
| `State`, `ReconnectCount`, `HeartbeatAcks`, `Snapshot(key)` | Health and the latest merged values |
| `OptionChain(exchange, symbol, parameters?)`, `OptionChainAsync(...)` | A `LiveOptionChain` |

`LiveOptionChain`: `Rows()`, `Snapshot()`, `Exchange`, `Symbol`, `Expiry`, `Centre`, `Strikes`,
`IsClosed`, `Recenter(strike)` / `RecenterAsync`, the `Updated` event, `Dispose()` / `DisposeAsync()`
([Streaming](streaming.md)).

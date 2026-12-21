# TradeSmart SDK for .NET

TradeSmart's official SDK for the [TradeSmart API V2](https://apidocs.tradesmartonline.in/v2/), for
.NET 10 or newer (C#, F# and Visual Basic). Log in once a day, read your account, find instruments,
place and manage orders, and stream live prices and order updates.

> **Version 2.3.0. TradeSmart SDK behaviour 2.0 — full.** Everything the shared behaviour
> contract describes is implemented and passes the shared conformance vectors (every file, each case
> C# can express): REST calls, orders with GTT and OCO, sliced orders, the script master, the live
> stream and live option chains, option Greeks and analytics, the `dnx TradeSmart.Tool login` command
> and an offline broker for tests.
> Trading involves real money: read the
> [Orders guide](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/orders.md)
> before sending anything that changes state, and try your program in the
> [sandbox](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/sandbox.md) first.

## What you get

- **One client, one stream, two calling forms:** `TradeSmart` and `TradeSmartStream`. Every REST
  method has a blocking form (`PlaceOrder`) and an `Async` form (`PlaceOrderAsync`) returning a `Task`,
  both taking an optional `CancellationToken`; the stream has blocking and `Async` forms too. Both
  classes are thread-safe and `IDisposable` / `IAsyncDisposable`.
- **Orders:** place, modify, cancel and exit; large orders sent in slices; GTT (good-till-triggered)
  and OCO (target and stop-loss) orders. Orders are never retried automatically, and an unclear
  outcome is reported (`OrderStatusUnknownException`), not guessed.
- **Market data:** instrument search, the script master, quotes, candles and option chains.
- **Live streaming:** prices and order updates over a WebSocket that reconnects and resubscribes by
  itself, as .NET events, `async` handlers or an `IAsyncEnumerable`; and live option chains kept
  current by touchline ticks, with no REST requests.
- **Option Greeks and analytics:** implied volatility, delta, gamma, theta, vega and rho (Black-76 and
  Black-Scholes-Merton, estimates), chain snapshots, put-call ratio, max pain and open-interest
  buildup.
- **A login command:** `dnx TradeSmart.Tool login` logs you in once a day and saves the token where
  `TradeSmart.FromEnv()` finds it.
- **The sandbox:** one switch (`ClientConfig.Environment = TradeSmartEnvironment.Sandbox` or
  `TRADESMART_ENVIRONMENT=sandbox`) runs the same program against TradeSmart's test environment,
  with its own login (`login --sandbox`), files and variables.
- **An offline broker for tests:** a local TradeSmart inside your test, REST and stream, with failure
  drills: test a strategy with the real client, no account or network.
- **Exact numbers:** prices and money are `decimal`, never `double`; no number in a response is read
  through a `double`, and wire text never depends on the machine's culture. Models are records;
  absent values are `null`.
- **Small and AOT-ready:** one runtime dependency, `Microsoft.Extensions.Logging.Abstractions`;
  no reflection-based JSON; the library is marked trimming- and AOT-compatible (analyzer-checked).

## Install

```bash
dotnet add package TradeSmart
```

You also need a TradeSmart API app (free, self-service on the TradeSmart web platform's API
Dashboard): its **App Key** (shown as "App ID"), **Secret Key**, your **Client ID**, the Redirect URL
`http://127.0.0.1:8080/callback` and your static IP. Step by step:
[Get API access](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/getting-started.md#1-get-api-access).

No TradeSmart account yet? [Open one online](https://signup.tradesmartonline.in/?utm_source=DotNetSDK&utm_medium=Organic&utm_campaign=SDK_Open_Demat&utm_content=registry&channel=Organic&platform=web).

## Quick start

Log in once a day (the token is valid until 06:00 IST) with the SDK's login command, a .NET tool you
run without installing anything:

```bash
dnx TradeSmart.Tool login
```

It saves the login that every TradeSmart SDK shares (the login command of every TradeSmart SDK serves .NET too); or set `TRADESMART_CLIENT_ID` and `TRADESMART_ACCESS_TOKEN` in the
environment
([The login command](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/login.md)).
Then:

```csharp
using TradeSmartOnline.Sdk;

using var client = TradeSmart.FromEnv(); // the saved login or the TRADESMART_* variables
Console.WriteLine(client.Profile().UserId);
Console.WriteLine(client.Margins().Cash); // a decimal, or null when TradeSmart sent none
```

The same with `async` and `await`:

```csharp
using TradeSmartOnline.Sdk;

await using var client = TradeSmart.FromEnv();
var profile = await client.ProfileAsync();
Console.WriteLine(profile.UserId);
```

An order, on a **test account** with a limit price far from the market:

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Params;

using var client = TradeSmart.FromEnv();
var order = new PlaceOrderParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "SBIN-EQ",
    Quantity = 1,
    TransactionType = TransactionType.BUY,
    Product = Product.CNC,
    OrderType = OrderType.LIMIT,
    Price = 250.05m, // far below the market: a test account only
    Tag = "quickstart-0001",
};
// Send it once, with one of the two forms: the blocking one ...
// (an unclear outcome throws OrderStatusUnknownException: look up the Tag in Orders(), never resend)
string orderId = client.PlaceOrder(order);
// ... or, in async code (a UI program, a server), the awaitable one instead:
// string orderId = await client.PlaceOrderAsync(order);
```

Option Greeks, from the SDK's quotes or from your own numbers (estimates, not exchange values; never
the only basis for a risk decision):

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Greeks;

using var client = TradeSmart.FromEnv();
OptionGreeks g = client.OptionGreeks(Exchange.NFO, "YOUR_NFO_OPTION_SYMBOL"); // the script master, at most two quotes
Console.WriteLine($"{g.Status} iv {g.Iv} delta {g.Delta} theta {g.Theta}");

// No network: a call on a future at 24000, strike 24000, 30 days, 6.5 % rate, 18 % volatility.
Greeks model = OptionPricing.Black76(24000, 24000, 30 / 365.0, 0.065, 0.18, "CE");
Console.WriteLine($"{model.Price} {model.Delta}");
```

**WinForms and WPF:** call the `Async` forms from the UI thread (a blocking call freezes the window
while it waits; it never deadlocks), and marshal stream events to the UI thread with
`Control.BeginInvoke` or `Dispatcher.InvokeAsync`: events are raised on the SDK's own thread
([Threads, UI programs and cancellation](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/threads-and-cancellation.md)).

**New here?** Follow
[Your first order in 10 minutes](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/getting-started.md):
API access, install, login, and a first order placed, checked, modified and cancelled.

## User guide

| Page | What is in it |
| --- | --- |
| [Getting started](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/getting-started.md) | API access, install, login, first call, first order |
| [Orders](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/orders.md) | Every order call, prices, validation, order status, recovery after an unclear outcome, sliced orders, GTT, OCO |
| [Streaming](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/streaming.md) | Live prices and order updates: events, async handlers, `ReadAllAsync`, live option chains |
| [Instruments and market data](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/instruments.md) | Search, script master, quotes, candles, option chains |
| [Option Greeks](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/greeks.md) | IV and Greeks from the SDK's quotes, and the pure pricing functions |
| [Option analytics](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/analytics.md) | Live chains with Greeks, chain snapshots, PCR, max pain, buildup |
| [The login command](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/login.md) | `dnx TradeSmart.Tool login`, the saved login and saved keys |
| [The sandbox](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/sandbox.md) | TradeSmart's test environment: get access, log in with `--sandbox`, switch your code, go live |
| [Errors](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/errors.md) | The exception tree and troubleshooting |
| [Configuration](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/configuration.md) | Settings, environment variables, rate limits, retries, connections |
| [Threads, UI programs and cancellation](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/threads-and-cancellation.md) | `CancellationToken`, timeouts, WinForms and WPF, the SDK's threads |
| [Logging](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/logging.md) | `Microsoft.Extensions.Logging`, the console logger, Serilog, NLog |
| [Testing your code](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/testing.md) | The offline broker for your tests, other seams, the SDK's own tests |
| [Reference](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/reference.md) | Every method, model, enum and exception |
| [Deviations](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/deviations.md) | Where the .NET SDK differs from the Python reference, and why |
| [Architecture](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/architecture.md) | How the SDK is built |

Runnable programs are in
[`examples/`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples). The
ones that place orders are marked for a test account and are a dry run unless you pass `--place`;
`examples/OfflineBroker` tests a strategy against the offline broker.

## Support

- Bugs and questions: [GitHub issues](https://github.com/trade-smart/TradeSmart-DotNet-SDK/issues).
- Security issues: the [security policy](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/SECURITY.md).
- Account and API access: `support@tradesmartonline.in`.
- Changes: [changelog](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/CHANGELOG.md).
- Contributing: [CONTRIBUTING.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/CONTRIBUTING.md).

## Licence

Apache License 2.0, see [LICENSE](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/LICENSE)
and [NOTICE](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/NOTICE).
Copyright (c) 2026 TradeSmart Fintech Securities Limited.

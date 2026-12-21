# TradeSmart SDK for .NET: user guide

`TradeSmart` is TradeSmart's official NuGet package for the
[TradeSmart API V2](https://apidocs.tradesmartonline.in/v2/): log in, read your account, find
instruments, place and manage orders, and stream live prices and order updates from .NET 10 or newer.

This guide is for traders and developers who want to automate trading on a TradeSmart account. You do
not need to read the SDK's source code: everything you need is here and in the
[reference](reference.md). **TradeSmart SDK behaviour 2.0 — full**: everything the shared behaviour
contract describes is implemented, the required items and the recommended ones (option Greeks,
analytics, the login command and an offline broker for tests).

## The 10-minute path

1. **Get API access** on the TradeSmart web platform (<https://web.tradesmartonline.in/api>): generate
   an API key with your static IP and the Redirect URL `http://127.0.0.1:8080/callback`. The dashboard
   shows an **App ID**; that is the **App Key** of this SDK.
2. **Add the package**: `dotnet add package TradeSmart`.
3. **Log in** once a day (the token is valid until 06:00 IST) with `dnx TradeSmart.Tool login`; the
   login command of every other TradeSmart SDK (Python, JavaScript, Java, Go, Rust) saves the same
   login.
4. **Call the API** with `TradeSmart.FromEnv()`: no keys in your code.
5. **Place, check, modify and cancel** your first order.

Step by step, with copy-paste code: **[Your first order in 10 minutes](getting-started.md)**.

## Pages

| Page | What is in it |
| --- | --- |
| [Getting started](getting-started.md) | API access, install, login, first call, first order (place, status, modify, cancel), live updates, common errors |
| [Orders](orders.md) | Every order call and parameter, prices, validation, the status lifecycle, recovery by tag, rate limits, sliced orders, GTT and OCO orders, logging |
| [Streaming](streaming.md) | `TradeSmartStream`: events, async handlers, `ReadAllAsync`, live option chains, reconnects, message types, snapshots |
| [Instruments and market data](instruments.md) | Search, the script master and when it is refreshed, quotes, candles, option chains, account reads |
| [Errors](errors.md) | The exception tree, what each exception carries, what "unknown" means, troubleshooting |
| [Configuration](configuration.md) | Every `ClientConfig` setting, environment variables, the saved login, rate limits and retries, connections |
| [Threads, UI programs and cancellation](threads-and-cancellation.md) | Blocking and `Async` forms, `CancellationToken`, timeouts, WinForms and WPF, the SDK's threads |
| [Logging](logging.md) | `ILoggerFactory`, the console logger, Serilog, NLog; what is logged, how secrets are masked |
| [Option Greeks](greeks.md) | `OptionGreeks()` (IV, delta, gamma, theta, vega, rho) and the pure `OptionPricing` functions |
| [Option analytics](analytics.md) | Live option chains with Greeks and buildup, chain snapshots, PCR, max pain, buildup |
| [The login command](login.md) | `dnx TradeSmart.Tool login`, its options, the saved login and saved keys, Docker |
| [The sandbox](sandbox.md) | TradeSmart's test environment: get access, log in with `--sandbox`, switch your code, go live, how it differs |
| [Testing your code](testing.md) | The offline broker (a local TradeSmart for tests) and its drills, other seams, the SDK's own tests |
| [Reference](reference.md) | Every method, helper, enum, model and exception in one page |
| [Deviations](deviations.md) | Where the .NET SDK differs from the Python reference SDK, and why |
| [Architecture](architecture.md) | How the SDK is built |

## About the code on these pages

Every C# block in this guide is compiled by the SDK's test suite, so it matches the real API (a few
blocks marked as needing WinForms, WPF or a third-party logging library are not). Each block is a
program of its own with top-level statements. Shorter blocks use `client` (a `TradeSmart`), `stream`
(a `TradeSmartStream`) and `cancellationToken` without declaring them, and these usings:

```text
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Streaming;
```

A console project's implicit usings (`<ImplicitUsings>enable</ImplicitUsings>`) already cover the
`System` ones. Blocks that use `TradeSmartOnline.Sdk.Greeks`, `TradeSmartOnline.Sdk.Analytics` or
`TradeSmartOnline.Sdk.Testing` name that namespace themselves.

## More

- [Examples](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples):
  runnable programs (login, read your account, place and cancel on a test account, a stream, a live
  option chain, a sliced order, GTT, OCO, a UI pattern with `async` and events, Greeks, analytics, a
  sandbox check) and
  an xUnit project that tests a strategy against the offline broker.
- [Changelog](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/CHANGELOG.md).

> Trading involves real money. The SDK never retries an order and tells you when an order's outcome is
> unknown; read [Orders](orders.md#recovery-tag-every-order-never-resend-blindly) before running a
> strategy.

# TradeSmart SDK for .NET

The official .NET SDK for the [TradeSmart API V2](https://apidocs.tradesmartonline.in/v2/), from
TradeSmart Fintech Securities Limited. Log in, read your account, find instruments, place and manage
orders (GTT, OCO and sliced orders included), stream live prices, order updates and live option
chains, compute option Greeks and analytics, log in with the `dnx TradeSmart.Tool login` command, and
test against an offline broker, from .NET 10 or newer. Version **2.3.0**. **TradeSmart
SDK behaviour 2.0 — full.**

## Install

```bash
dotnet add package TradeSmart
```

You need a TradeSmart account and an API app (App Key and Secret Key), which you create yourself,
free, on the [TradeSmart web platform](https://web.tradesmartonline.in/api). Register your static IP,
and `http://127.0.0.1:8080/callback` as the Redirect URL.

No TradeSmart account yet? [Open one online](https://signup.tradesmartonline.in/?utm_source=DotNetSDK&utm_medium=Organic&utm_campaign=SDK_Open_Demat&utm_content=readme&channel=Organic&platform=web).

## Quick start

Log in once a day (the token is valid until 06:00 IST) with `dnx TradeSmart.Tool login` (every
TradeSmart SDK's login command saves the same login), or set `TRADESMART_CLIENT_ID` and
`TRADESMART_ACCESS_TOKEN`
([details](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/getting-started.md#3-log-in-once-a-day)).
Then:

```csharp
using TradeSmartOnline.Sdk;

await using var client = TradeSmart.FromEnv(); // uses the saved login
Console.WriteLine((await client.ProfileAsync()).UserId);
Console.WriteLine(client.Margins().Cash); // every method also has a blocking form
```

Try it first in the
[sandbox](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/sandbox.md)
(TradeSmart's test environment): `dnx TradeSmart.Tool login --sandbox`.

## Next steps

- **[Your first order in 10 minutes](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/getting-started.md)**:
  API access, login, and a first order placed, checked, modified and cancelled.
- **[User guide](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/README.md)**:
  orders, streaming, instruments, option Greeks and analytics, the login command, the sandbox
  (TradeSmart's test environment), threads and UI programs, errors, configuration, logging, testing
  with the offline broker and reference.
- **[Examples](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples)**:
  runnable programs.
- **[`specifications/`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/specifications)**:
  the behaviour contract, conformance vectors and fixtures every TradeSmart SDK follows.

## Repository layout

| Folder | What is in it |
| --- | --- |
| [`sdk-dotnet/`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet) | The SDK: source, tests, user guide, examples |
| [`specifications/`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/specifications) | The language-neutral behaviour contract, vectors and fixtures |

## Support

- Bugs and questions: [GitHub issues](https://github.com/trade-smart/TradeSmart-DotNet-SDK/issues).
- Security issues: [SECURITY.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/SECURITY.md).
- Account and API access: `support@tradesmartonline.in`.
- Contributing: [CONTRIBUTING.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/CONTRIBUTING.md).

## Licence

Apache License 2.0, see [LICENSE](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/LICENSE)
and [NOTICE](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/NOTICE).
Copyright (c) 2026 TradeSmart Fintech Securities Limited.

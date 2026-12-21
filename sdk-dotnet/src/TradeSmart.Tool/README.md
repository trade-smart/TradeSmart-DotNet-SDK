# TradeSmart.Tool

The login command of the [TradeSmart SDK for .NET](https://www.nuget.org/packages/TradeSmart): log in to
the TradeSmart API V2 once a day in your browser and save the day's access token, so that
`TradeSmart.FromEnv()` in your program finds it. One login serves every TradeSmart SDK on the machine
(Python, JavaScript, Java, .NET, Go and Rust read the same saved login).

Run it without installing anything (`dnx` comes with the .NET 10 SDK and later; the tool runs on
.NET 10 or any newer runtime):

```bash
dnx TradeSmart.Tool login        # log in (the default command)
dnx TradeSmart.Tool token-path   # print where the token file is
dnx TradeSmart.Tool logout       # delete the saved login (--forget-keys: the saved keys too)
dnx TradeSmart.Tool --help       # every option
dnx TradeSmart.Tool login --sandbox   # TradeSmart's sandbox (test environment): its own files, never your live login
```

Or install it once and call it `tradesmart`:

```bash
dotnet tool install --global TradeSmart.Tool
tradesmart login
```

- **`login`** asks for what it does not have (Client ID, App Key, and the Secret Key without echo),
  opens the TradeSmart login page in your browser, receives the redirect on
  `http://127.0.0.1:8080/callback` (register that as the Redirect URL of your API app), checks that the
  token belongs to your Client ID and saves it, owner-only. Without a browser it prints the URL and asks
  you to paste the code. The token is valid until the next 06:00 IST.
- **`token-path`** prints the path of the token file (`TRADESMART_TOKEN_FILE`, else the per-user
  default; with `--sandbox`: `TRADESMART_SANDBOX_TOKEN_FILE`, else `sandbox-token.json`).
- **`logout`** deletes the saved login.
- **`--sandbox`** (with any command) uses TradeSmart's sandbox, a test environment TradeSmart enables on
  request: its own login page, `sandbox-token.json` and `sandbox-credentials.json`, and the
  `TRADESMART_SANDBOX_*` variables; it never reads, saves over or removes your live login. See
  [the sandbox](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/sandbox.md).

It never prints or logs the token, the Secret Key, the checksum or the code. Exit codes: `0` success,
`1` the login failed or was cancelled, `2` a usage or configuration error.

Every option, the saved files and logging in from Docker:
[the login command](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/docs/login.md).
Source, issues and the library's documentation:
[TradeSmart-DotNet-SDK](https://github.com/trade-smart/TradeSmart-DotNet-SDK). Licence: Apache-2.0.

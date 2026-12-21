# Your first order in 10 minutes

A step-by-step path with the TradeSmart SDK for .NET: get API access, add the package, log in, make
a first call, find an instrument, and place, check, modify and cancel one order.

Trading involves real money. Every code block that places, modifies or cancels an order changes your
real account: run those only on the sandbox (or a test account), or with prices far from the market as
shown here.
Blocks that only read are marked "read-only". Every C# block on this page is a whole program: paste
it into the `Program.cs` of a console project (`dotnet new console`) that references the package.

> **Try it in the sandbox first?** TradeSmart runs a sandbox, a test environment that is not your live
> account. Get sandbox access (it replaces step 1), log in with `dnx TradeSmart.Tool login --sandbox`
> (instead of step 3), and build each client with
> `TradeSmart.FromEnv(new ClientConfig { Environment = TradeSmartEnvironment.Sandbox })`; the other steps
> then work unchanged. Check that `client.Environment` prints `Sandbox` before step 6. See
> [The sandbox](sandbox.md).

## 1. Get API access

No TradeSmart account yet? [Open one online](https://signup.tradesmartonline.in/?utm_source=DotNetSDK&utm_medium=Organic&utm_campaign=SDK_Open_Demat&utm_content=getting_started&channel=Organic&platform=web) first.

You need a TradeSmart trading account and an **API application** that you create yourself on the
TradeSmart web platform. For personal use this is self-service, free and immediate. It is a one-time
step in your browser, not in code.

1. Log in at <https://web.tradesmartonline.in> with your user ID, password and two-factor code, then
   open the **API Dashboard** (profile menu, **Tools**, **API**, or <https://web.tradesmartonline.in/api>).
2. Fill in **Generate New API Key**: a **Name** for your app, the **Primary IP Address** (the public
   static IP of the machine that will run your code), an optional secondary IP, and the **Redirect
   URL**. For a login on your own computer use `http://127.0.0.1:8080/callback`. Tick the API terms
   and press **Generate API Key**.
3. TradeSmart requires a registered static IP. A server with a fixed IP is best; home connections
   often change theirs. Requests from other IPs may be refused.
4. The dashboard then lists **App ID** and **Secret Key** under **Active Credentials**.

| Credential | What it is | Keep it |
| --- | --- | --- |
| **Client ID** | Your TradeSmart trading account id | Not secret |
| **App Key** | Identifies your app on the login page. The dashboard calls it "App ID"; the API and this SDK call it the App Key | Private: do not publish it |
| **Secret Key** | Proves that the token request comes from you | Secret: never share it, never put it in code |

If a key leaks, remove the app on the API Dashboard and create a new one.

## 2. Add the SDK

You need **.NET 10 or newer** (10 and 11 are tested), on Windows, Linux or macOS:

```bash
dotnet new console -n MyTrader
cd MyTrader
dotnet add package TradeSmart
```

The package depends on `Microsoft.Extensions.Logging.Abstractions` only. Check the install
(read-only):

```csharp
using TradeSmartOnline.Sdk;

Console.WriteLine(SdkVersion.Version); // 2.3.0
```

## 3. Log in once a day

TradeSmart access tokens are valid until the **next 06:00 IST**, so you log in once per trading day,
on the machine that will trade.

Log in with the SDK's login command, a .NET tool you run without installing anything:

```bash
dnx TradeSmart.Tool login
```

The command asks for your Client ID, App Key and Secret Key, opens the TradeSmart login page in your
browser and saves the token in a file readable only by you (see [The login command](login.md) for
who else can read it on Windows): `%APPDATA%\tradesmart\token.json` on
Windows, `~/.config/tradesmart/token.json` on Linux and macOS, or the path in
`TRADESMART_TOKEN_FILE`. `TradeSmart.FromEnv()` finds it. It also saves your App Key and Secret Key
(not encrypted, readable only by you) so the next day's login asks only for the browser step; every
option, the saved keys and Docker: [The login command](login.md).

The TradeSmart SDKs share one saved login, so the login command of any of them serves .NET too:

| SDK | Command |
| --- | --- |
| .NET | `dnx TradeSmart.Tool login` (or `tradesmart login` after `dotnet tool install --global TradeSmart.Tool`) |
| Python | `python -m tradesmart login` |
| JavaScript | `npx tradesmart login` |
| Java | `java -jar tradesmart-<version>.jar login` |
| Go | `go run github.com/trade-smart/TradeSmart-Go-SDK/v2/cmd/tradesmart@<version> login` (or `tradesmart login` after `go install`) |
| Rust | `tradesmart login` (after `cargo install tradesmart-cli`) |

Other ways to supply credentials:

- Set `TRADESMART_CLIENT_ID` and `TRADESMART_ACCESS_TOKEN` in the environment (both are needed).
- Log in from your own code with the App Key, Secret Key and the one-time code
  ([Your own login flow](#your-own-login-flow)).

### Your own login flow

A web application that other people log into sends the browser to `LoginUrl()`; TradeSmart then
redirects to your Redirect URL with a single-use `code`, which `GenerateSession()` exchanges for a
token (never retried; the code is spent after one try).

```csharp
using TradeSmartOnline.Sdk;

var options = new TradeSmartOptions
{
    AppKey = "YOUR_APP_KEY",
    SecretKey = Environment.GetEnvironmentVariable("TRADESMART_SECRET_KEY"),
};
using var client = new TradeSmart("YOUR_CLIENT_ID", options);
Console.WriteLine("Open this address in a browser: " + client.LoginUrl());
// ... the user logs in; your Redirect URL handler receives ?code=... ...
string code = "THE_CODE_FROM_THE_REDIRECT";
AccessToken token = client.GenerateSession(code); // stored on the client; also returned
Console.WriteLine(token); // the token itself is masked
```

Tokens and keys are masked everywhere they could be printed (`ToString()`, exception messages and
logs). Never commit them.

## 4. Your first call

Read-only:

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Models;

using var client = TradeSmart.FromEnv(); // the saved login, or the TRADESMART_* variables
UserDetails profile = client.Profile();
Console.WriteLine($"Logged in as {profile.Uname} ({profile.UserId})");
Limits margins = client.Margins();
Console.WriteLine($"Cash: {margins.Cash}");
```

Prices and money are `decimal` values, never `double`. Fields TradeSmart did not send are `null`, and
lists are never `null`. Every REST method has an `Async` twin (`ProfileAsync`, `MarginsAsync`) returning a
`Task`.

## 5. Find an instrument

An instrument is identified by its exchange and its **token** (a string such as `"3045"`). Search by
text, or read the whole script master ([Instruments](instruments.md)). Read-only:

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;

using var client = TradeSmart.FromEnv();
var matches = client.SearchInstruments("SBIN");
foreach (var m in matches.Take(5))
{
    Console.WriteLine($"{m.Exchange} {m.Tradingsymbol} token {m.Token}");
}

var sbin = matches.FirstOrDefault(m => m.Exchange == "NSE" && m.Tradingsymbol == "SBIN-EQ");
if (sbin?.Token is { } token)
{
    var quote = client.Quote(Exchange.NSE, token);
    Console.WriteLine($"Last price {quote.LastPrice}, tick {sbin.TickSize}");
}
```

## 6. Place your first order, safely

**This places a real order.** Use the sandbox (or a test account). The order below is a one-share LIMIT buy at a price
far below the market, so it should rest unfilled. TradeSmart does not accept MARKET orders from the
API. Prices must be on the instrument's tick grid: `Prices.RoundToTick` rounds a price to it.

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

using var client = TradeSmart.FromEnv();
// A test account only, and a price far from the market.
decimal price = Prices.RoundToTick(250.03m, 0.05m);
string tag = "first-order-0001"; // unique per order; sent as `remarks`, returned on the order
var order = new PlaceOrderParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "SBIN-EQ",
    Quantity = 1,
    TransactionType = TransactionType.BUY,
    Product = Product.CNC,
    OrderType = OrderType.LIMIT,
    Price = price,
    Tag = tag,
};
try
{
    string orderId = client.PlaceOrder(order);
    Console.WriteLine($"Accepted: order id {orderId} (accepted is not filled)");
}
catch (OrderRejectedException e)
{
    Console.Error.WriteLine("Rejected: " + e.Emsg); // definite: nothing was placed
}
catch (OrderStatusUnknownException)
{
    // It may exist. Look for the tag in Orders(); never send the order again.
    int found = client.Orders().Count(o => o.Tag == tag);
    Console.Error.WriteLine($"Outcome unknown; orders with this tag: {found}");
}
```

`PlaceOrder` returns the order id only when TradeSmart accepted the request. It is never retried, and
an unclear outcome (a timeout after sending, a dropped connection, an unreadable answer) throws
`OrderStatusUnknownException`: see [Orders](orders.md#recovery-tag-every-order-never-resend-blindly).

## 7. Check the status

The order's row in today's order book (`Orders()`, one row per order) holds its current status
(read-only):

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;

using var client = TradeSmart.FromEnv();
OrderStatus[] final = [OrderStatus.COMPLETE, OrderStatus.CANCELED, OrderStatus.REJECTED];
string orderId = "THE_ORDER_ID";
var row = client.Orders().FirstOrDefault(o => o.OrderId == orderId);
if (row is null)
{
    Console.WriteLine("Not in the order book yet; look again in a moment");
}
else
{
    bool done = row.Status is { } status && final.Contains(status);
    Console.WriteLine($"{row.Status}{(done ? " (final)" : "")}, filled {row.FilledQuantity}");
}

foreach (var entry in client.OrderHistory(orderId))
{
    Console.WriteLine($"  history: {entry.Status} {entry.RejectReason}");
}
```

## 8. Modify, then cancel

`ModifyOrder` needs the order's exchange, symbol, quantity, price, type and product again. **This
changes a real order** (a test account only).

```csharp
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Params;

using var client = TradeSmart.FromEnv();
string orderId = "THE_ORDER_ID";
client.ModifyOrder(orderId, new ModifyOrderParams
{
    Exchange = Exchange.NSE,
    Tradingsymbol = "SBIN-EQ",
    Quantity = 1,
    Price = "250.10", // still far from the market
    OrderType = OrderType.LIMIT,
    Product = Product.CNC,
    Tag = "first-order-0001",
});
client.CancelOrder(orderId); // cancel it by id
```

## 9. Watch order updates live

Instead of polling `Orders()`, subscribe to order updates on the stream ([Streaming](streaming.md)):

```csharp
using TradeSmartOnline.Sdk.Streaming;

using var stream = TradeSmartStream.FromEnv();
stream.OrderUpdate += (_, update) =>
    Console.WriteLine($"{update.OrderId} {update.Status} {update.Tag}"); // on the SDK's callback thread
await stream.StartAsync(); // returns once connected
await stream.SubscribeOrdersAsync();
await Task.Delay(TimeSpan.FromSeconds(30));
await stream.StopAsync();
```

In the sandbox, build the stream with `TradeSmartStream.FromClient(client)` from your sandbox client, or
pass it the same config: a bare `FromEnv()` gives a production stream unless
`TRADESMART_ENVIRONMENT=sandbox` is set where it runs. `stream.Environment` tells you which.

## 10. If something goes wrong

| What you see | What it means and what to do |
| --- | --- |
| `ConfigurationException` mentioning a login | No saved login and no token in the environment: log in (step 3) |
| `AuthenticationException` | The token is missing, expired (tokens end at 06:00 IST) or refused: log in again |
| `RequestValidationException` | A parameter is wrong; nothing was sent. `Errors` lists the wire keys, never the values |
| `OrderRejectedException` | TradeSmart refused the order; `Emsg` says why. Definite: nothing was placed |
| `OrderStatusUnknownException` | The order may exist. Find it by its tag in `Orders()`; do not resend |
| `NetworkException`, `RequestTimeoutException` before sending | Nothing was sent; reads are retried for you, a write may be tried again by you |
| `OperationCanceledException` | Your `CancellationToken` was cancelled ([Threads, UI programs and cancellation](threads-and-cancellation.md)); on an order call the order may exist: treat it like `OrderStatusUnknownException` |
| Refused from an IP address | The static IP registered on the API Dashboard differs from the machine's public IP |

More: [Errors](errors.md).

## Next steps

- [Orders](orders.md): every order call, validation, GTT, OCO, sliced orders, recovery.
- [Streaming](streaming.md): live prices, order updates and live option chains.
- [Instruments](instruments.md): the script master, quotes and candles.
- [Threads, UI programs and cancellation](threads-and-cancellation.md): WinForms, WPF, timeouts.
- [Configuration](configuration.md): settings, environment variables, rate limits and retries.
- [Examples](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples).

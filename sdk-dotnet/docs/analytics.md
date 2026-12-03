# Option analytics

Read-only helpers for option traders. None of them places or changes an order. The snippets use the
usings of the [guide's introduction](README.md#about-the-code-on-these-pages) and name the
`TradeSmartOnline.Sdk.Analytics` (and `TradeSmartOnline.Sdk.Greeks`) namespace themselves.

| Method | What you get |
| --- | --- |
| `stream.OptionChain(exchange, symbol, parameters?)` | A [live option chain](#live-option-chain) on `TradeSmartStream`: rows, PCR and max pain kept current by ticks, with no REST requests |
| `client.OptionChainSnapshot(exchange, tradingSymbol, strikePrice, count = 25)` | Quotes for the contracts around a strike, with PCR and max pain |
| `client.Buildup(exchange, token)` | Long or short buildup, unwinding or covering, from price and open-interest changes |
| `Analytics.Pcr`, `MaxPain`, `ClassifyBuildup`, `BuildupFromSnapshot` in `TradeSmartOnline.Sdk.Analytics` | The same arithmetic as static functions, on data you already hold |

Each client method also has an `Async` form taking a `CancellationToken`. Every value is exact: the
put-call ratio, payouts, strikes and changes are `decimal`, never `double`. The put-call ratio is
divided as the Python SDK's decimal context does (28 significant digits, half-even), so it matches
Python digit for digit for ratios of 0.1 and above ([Deviations](deviations.md#greeks-and-analytics)).

> Max pain, PCR and buildup are indicators, not signals to trade.

## Live option chain

To **watch** an option chain, open it on the stream. Its contracts come from the script master and
its prices, open interest, bid and ask from touchline ticks, so building, reading, recentring,
reconnecting and closing a chain **send no REST request**. Its `Snapshot()` is an
`OptionChainSnapshot`, so PCR and max pain below work on it unchanged. `NIFTY` is the script
master's `Symbol` of the series and `NSE|26000` a placeholder key for its underlying index:

```csharp
using TradeSmartOnline.Sdk.Analytics;

await using var live = TradeSmartStream.FromEnv();
await live.StartAsync(cancellationToken);
var parameters = new OptionChainParams { Underlying = "NSE|26000", Count = 10, AutoRecenter = true };
await using LiveOptionChain chain = await live.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, cancellationToken);
await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken); // ticks arrive on their own
OptionChainSnapshot snapshot = chain.Snapshot();
MaxPain? pain = snapshot.MaxPain();
Console.WriteLine($"PCR {snapshot.Pcr()}, max pain {pain?.Strike.ToString() ?? "-"}");
```

The window is `Count` listed strikes on each side of the centre (1 to 50, default 25), CE and PE:
4 × `Count` contracts, at most 200, plus the underlying. The parameters, the window, the rows'
`Bid`, `Ask`, `PreviousOpenInterest` and `UpdatedAt`, recentring (`Recenter`, `AutoRecenter`), the
`Updated` event, the subscription limit and closing are in
[Streaming: live option chains](streaming.md#live-option-chains). A runnable program is
[`examples/LiveOptionChainExample`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples/LiveOptionChainExample).

### Live Greeks, buildup, PCR and max pain from the stream

A live chain carries prices, not Greeks: compute them yourself with
`OptionPricing.GreeksFromPrice(...)` ([Option Greeks](greeks.md#pure-functions-optionpricing)) from
the chain's rows and the stream's price of the underlying future. The same loop can classify each
row's buildup with `Analytics.ClassifyBuildup(priceChange, oiChange)` from the row's own fields
(price change `LastPrice - Close`, OI change `OpenInterest - PreviousOpenInterest`: both against the
previous day, the basis of `Analytics.BuildupFromSnapshot`), and read the chain-wide PCR and max pain
from `chain.Snapshot()`. Nothing here sends a REST request. `client.OptionGreeks()` makes the Greeks
choices for you on each call; here they are yours:

- **Underlying.** Black-76 needs the **future with the chain's expiry** (for a weekly series
  without one, bring a later future to the chain's expiry with the carry formula in
  [Which model and which underlying](greeks.md#which-model-and-which-underlying)). Subscribe it on
  the stream with `SubscribeTouchline`; the index or spot price is not the forward.
- **Expiry instant.** `chain.Expiry` is a `DateOnly`; use the exchange's close on that date in IST
  (NFO and BFO 15:30, CDS and BCD 12:30, MCX 23:30;
  [Expiry time and units](greeks.md#expiry-time-and-units)), not midnight.
- **Option price.** The last price can be old in a quiet strike; the mid of bid and ask (when both
  are known) is often the better input. Pass the tick size (the script master's `TickSize`) so a
  price within half a tick of intrinsic gives `price_at_or_below_intrinsic`.
- **Types.** A row's numbers are `decimal?` (`LastPrice`, `Bid` and `Ask` may be `null`) and
  `stream.Snapshot(key)` holds wire text (`"lp"` is the last price, a `string`), while
  `GreeksFromPrice` takes `double?` prices (`null` gives `no_price`, as does a price of `0`) and
  `double` strike, years and rate, and returns `double?` Greeks (`null` when not computable).
- **Rate.** `OptionPricing.DefaultRate` (0.065) below; use your own (see
  [Rate, dividend yield and prices](greeks.md#rate-dividend-yield-and-prices-optiongreeksparams)).
- **Statuses.** Check `Status` as for `OptionGreeks()` ([`Status`](greeks.md#status)): `no_price`
  and `price_at_or_below_intrinsic` (no IV) are normal for deep in-the-money or stale strikes.
- **Window only.** PCR and max pain cover only the chain's window (4 × `Count` contracts), not the
  whole series.
- **Cost.** Each call solves for the IV. A chain of `Count = 25` is 100 contracts and a busy one
  ticks many times a second, so recompute on a timer (below) rather than in `Updated` for every
  tick.

*Illustrative: `NFO|YOUR_FUTURE_TOKEN` stands for the future of the chain's expiry (its token from the
script master), `NSE|26000` for the index:*

```csharp
using System.Globalization;
using TradeSmartOnline.Sdk.Analytics;
using TradeSmartOnline.Sdk.Greeks;

const string Future = "NFO|YOUR_FUTURE_TOKEN"; // the future with the chain's expiry
double rate = OptionPricing.DefaultRate; // your rate
double tickSize = 0.05; // the options' TickSize from the script master
var ist = TimeSpan.FromHours(5.5);

await using var live = TradeSmartStream.FromEnv();
await live.StartAsync(cancellationToken);
await live.SubscribeTouchlineAsync(Future, cancellationToken);
var parameters = new OptionChainParams { Underlying = "NSE|26000", Count = 10 };
await using LiveOptionChain chain = await live.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, cancellationToken);
// NFO closes at 15:30 IST on the expiry date.
var close = new DateTimeOffset(chain.Expiry.ToDateTime(new TimeOnly(15, 30)), ist);
using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1)); // recompute once a second, not on every tick
while (await timer.WaitForNextTickAsync(cancellationToken))
{
    // Wire text, null until the first tick; null gives "no_price".
    string? lp = live.Snapshot(Future)?.GetValueOrDefault("lp");
    double? underlying = lp is null ? null : double.Parse(lp, CultureInfo.InvariantCulture);
    double years = (close - DateTimeOffset.UtcNow).TotalDays / 365.0;
    foreach (ChainRow row in chain.Rows())
    {
        decimal? price = row.Bid > 0 && row.Ask > 0 ? (row.Bid + row.Ask) / 2 : row.LastPrice; // the mid when known
        Greeks g = OptionPricing.GreeksFromPrice(
            (double?)price, underlying, (double)row.Strike, years, rate, row.OptionType,
            "black76", dividendYield: 0, tickSize: tickSize); // the dividend yield is used by "bsm" only
        // Buildup against the previous day; a missing value gives null and NEUTRAL.
        Buildup buildup = Analytics.ClassifyBuildup(row.LastPrice - row.Close, row.OpenInterest - row.PreviousOpenInterest);
        Console.WriteLine($"{row.Strike} {row.OptionType} {g.Status} {g.Iv} {g.Delta} {g.Theta} {buildup}");
    }

    OptionChainSnapshot snapshot = chain.Snapshot(); // the chain's window only
    MaxPain? pain = snapshot.MaxPain(); // null when no row has open interest
    Console.WriteLine($"PCR {snapshot.Pcr()}, max pain {pain?.Strike.ToString() ?? "-"}");
}
```

C#'s lifted operators do the `null` handling here: `row.LastPrice - row.Close` is `null` when either
is, and `ClassifyBuildup` reads `null` as `NEUTRAL`. To react to a tick instead, handle the chain's
`Updated` event (it gets the changed `ChainRow`) and recompute only that row, at most every so often
per contract.

## Chain snapshot, PCR and max pain

`OptionChainSnapshot` is the one-off read. It calls `OptionChain()` and then one `Quote()` per
contract: **1 + 4 × `count` requests**, one `GetOptionChain` and up to 4 × `count` `GetQuotes`
(**101 requests at the default `count` 25**). The SDK limits `GetOptionChain` to 5 calls a second
and 60 a minute and the quotes to 100 a second and 1,000 a minute, to protect the service
([Configuration](configuration.md#rate-limits-and-retries)). Keep `count` small and never poll it in
a loop: to watch a chain use the [live option chain](#live-option-chain). The blocking form sends the
quotes one after another, the `Async` form at most 10 at a time. `count` is the number of strikes on
each side of the strike price (1 to 50, default 25; outside that, `RequestValidationException` and
nothing is sent). The strike is a `PriceInput`, as for `OptionChain`: a `decimal`, decimal text sent
with its own digits (`"24000"`), an integer or a `double`. Symbols below are placeholders.

```csharp
using TradeSmartOnline.Sdk.Analytics;

OptionChainSnapshot snapshot = client.OptionChainSnapshot(Exchange.NFO, "YOUR_NFO_OPTION_SYMBOL", "24000", count: 10);
Console.WriteLine($"{snapshot.Rows.Count} contracts; unquoted: {string.Join(", ", snapshot.Missing)}");
foreach (ChainRow row in snapshot.Rows)
{
    Console.WriteLine($"{row.Strike} {row.OptionType} oi={row.OpenInterest}");
}

Console.WriteLine($"PCR by open interest: {snapshot.Pcr()}");
Console.WriteLine($"PCR by volume: {snapshot.Pcr("volume")}");

if (snapshot.MaxPain() is { } pain)
{
    Console.WriteLine($"max pain strike: {pain.Strike}");
    foreach ((decimal strike, decimal payout) in pain.Payouts)
    {
        Console.WriteLine($"{strike} {payout}");
    }
}
```

- `Rows` are sorted by strike, then CE before PE. Each `ChainRow` has `Strike`, `OptionType`,
  `Tradingsymbol`, `Token`, and `LastPrice`, `OpenInterest`, `Volume`, `Close` (each a `decimal?`).
  A snapshot leaves `Bid`, `Ask`, `PreviousOpenInterest` and `UpdatedAt` `null` (a live chain fills
  them). `FetchedAt` is when the snapshot was taken (in IST); `Exchange` is the upper-case code.
- A contract whose quote fails for that contract alone (`ApiException` itself for a `Not_Ok` reply,
  `NotFoundException`, `ResponseParseException`), or that has no token, no strike or an option type
  other than CE or PE, is listed in `Missing` (by its trading symbol, else its token, else
  `"<strike> <type>"`), not in `Rows`. Any other error (a lost session, a rate limit, the network) is
  thrown; in the `Async` form it also cancels the quotes in flight, and no further quote is sent.
  Arguments `OptionChain()` would refuse are refused before anything is sent.
- **PCR** (`Pcr()`, `Pcr("oi")`, `Pcr("volume")`) is the sum of put over the sum of call open
  interest (or volume); `null` when the call total is zero. A missing value counts as zero; only the
  exact upper-case option types `CE` and `PE` count. Any other `by` is an `ArgumentException`.
- **Max pain** (`MaxPain()`) is the strike that minimises the total payout to option buyers; a tie
  goes to the lowest strike. `Payouts` maps each candidate strike to its total, in strike order
  (numerically equal strikes such as `24000` and `24000.00` are one key). `null` when no row has an
  open-interest value.

The record's `Pcr()` and `MaxPain()` call the same functions of `Analytics` on its `Rows`.

## Static functions: `Analytics`

```csharp
using TradeSmartOnline.Sdk.Analytics;

ChainRow[] rows =
[
    new(100m, "CE", "X100CE", "1", null, 200m, 5m, null, null, null, null, null),
    new(100m, "PE", "X100PE", "2", null, 300m, 7m, null, null, null, null, null),
];

Console.WriteLine(Analytics.Pcr(rows)); // 1.5
Console.WriteLine(Analytics.MaxPain(rows)?.Strike); // 100

Console.WriteLine(Analytics.ClassifyBuildup(1.5m, 200m) == Buildup.LONG_BUILDUP); // True
Console.WriteLine(Analytics.ClassifyBuildup(1.5, double.NaN)); // NEUTRAL: a double change works too

// From a stream Snapshot(key) (wire keys lp, c, oi, poi)
var tick = new Dictionary<string, string> { ["lp"] = "101.5", ["c"] = "100", ["oi"] = "1200", ["poi"] = "1000" };
BuildupReading reading = Analytics.BuildupFromSnapshot(tick);
Console.WriteLine($"{reading.State} {reading.PriceChange} {reading.OiChange}");
```

| Function | Returns |
| --- | --- |
| `Analytics.Pcr(rows, by = "oi")` | `decimal?` |
| `Analytics.MaxPain(rows)` | `MaxPain` (`Strike`, `Payouts`) or `null` |
| `Analytics.ClassifyBuildup(priceChange, oiChange)` | `Buildup`; both `decimal?`, or both of another number type (`double`, `int`, ...; a NaN or infinite change is `NEUTRAL`) |
| `Analytics.BuildupFromSnapshot(snapshot)` | `BuildupReading`, from an `IReadOnlyDictionary<string, string>` of wire keys (`lp`, `c`, `oi`, `poi`): the stream's `Snapshot(key)` as it is; or from an `IReadOnlyDictionary<string, object?>` whose values are numbers or text (a `bool` counts as missing) |

The class is called `Analytics`, like its namespace `TradeSmartOnline.Sdk.Analytics`: with
`using TradeSmartOnline.Sdk.Analytics;` your code writes `Analytics.Pcr(...)`, as above.

## Buildup

`client.Buildup(exchange, token)` makes two calls, `Quote()` and `HistoricalData()` for today in IST
(1-minute candles from 00:00 IST to now), and classifies the move:

| Price change | Open-interest change | `State` |
| --- | --- | --- |
| up | up | `LONG_BUILDUP` |
| up | down | `SHORT_COVERING` |
| down | up | `SHORT_BUILDUP` |
| down | down | `LONG_UNWINDING` |
| either change zero or missing | | `NEUTRAL` |

The result is a `BuildupReading` with `State`, `PriceChange` (the last price minus the previous
close, `lp − c`), `OiChange` (the sum of the day's minute-candle `intoi` values: the change since the
open) and `Basis` (`since_open`). REST has no previous-day open interest; for the full-day view use the
stream's `Snapshot(key)` with `Analytics.BuildupFromSnapshot`, whose basis is
`previous_close_and_previous_oi`. A missing piece is `null` and the state `NEUTRAL`. `Snapshot(key)`
is `null` until the key's first tick arrives, and passing that `null` to `BuildupFromSnapshot` throws
`ArgumentNullException`: skip the reading until the snapshot is there (or pass an empty dictionary,
which reads as all missing, `NEUTRAL`).

```csharp
using TradeSmartOnline.Sdk.Analytics;

BuildupReading reading = await client.BuildupAsync(Exchange.NFO, "YOUR_TOKEN", cancellationToken);
Console.WriteLine($"{reading.State} {reading.PriceChange} {reading.OiChange} {reading.Basis}");
```

## Decimal inputs

Snapshot values are read with the same strict grammar as prices: ASCII digits, no `_` separators, an
exponent within ±1000, surrounding white space ignored; `NaN` and `Infinity` are not numbers. A value
that does not parse, a number beyond the range of `decimal` (`1e300`, as text or as a `double`), or a
change beyond that range counts as missing ([Deviations](deviations.md#prices-numbers-and-times);
Python reads such a number as a value: [Deviations](deviations.md#greeks-and-analytics)).

`BuildupFromSnapshot` picks its overload by the dictionary's exact type, because
`IReadOnlyDictionary<,>` does not convert between dictionaries of different value types (`TValue` is
invariant): an `IReadOnlyDictionary<string, string>` (the stream's `Snapshot(key)`, a
`Dictionary<string, string>`) takes the text overload, and a `Dictionary<string, object?>` the
other. A `Dictionary<string, object>` (declared without the `?`) also binds to it; with nullable
enabled that draws a nullable warning (CS8620), which is an error in a project that treats warnings
as errors: declare it `Dictionary<string, object?>`. A dictionary of any other value type, such as
`Dictionary<string, double>` or `Dictionary<string, JsonElement>`, matches neither overload: copy its
values into a `Dictionary<string, object?>` first.

A runnable program:
[`examples/Analytics`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples/Analytics).

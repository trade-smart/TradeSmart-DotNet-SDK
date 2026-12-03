# Option Greeks

Two ways to get implied volatility (IV), delta, gamma, theta, vega and rho. The snippets use the
usings of the [guide's introduction](README.md#about-the-code-on-these-pages) and name the
`TradeSmartOnline.Sdk.Greeks` namespace themselves.

| What | Where | Network |
| --- | --- | --- |
| `client.OptionGreeks(exchange, tradingSymbol, options?)` and `OptionGreeksAsync` | `TradeSmart` | reads the script master and quotes |
| `OptionPricing.Black76`, `BlackScholes`, `ImpliedVolatility`, `GreeksFromPrice` | `TradeSmartOnline.Sdk.Greeks` | none: pure functions |

Neither places or changes an order.

> **The Greeks are estimates.** The SDK computes them with standard option-pricing models from the
> prices TradeSmart gives you. They are **not** exchange values, they can differ from the numbers
> other platforms show (a different rate, dividend, expiry time or future), and they must not be the
> only basis for a risk decision.

## `OptionGreeks()`

Symbols below are placeholders; copy a real option trading symbol from `client.SearchInstruments()`
or the script master.

```csharp
using TradeSmartOnline.Sdk.Greeks;

OptionGreeks g = client.OptionGreeks(Exchange.NFO, "YOUR_NFO_OPTION_SYMBOL");
Console.WriteLine($"{g.Status} iv={g.Iv} delta={g.Delta} gamma={g.Gamma}");
Console.WriteLine($"theta={g.Theta} vega={g.Vega} rho={g.Rho}");
Console.WriteLine($"{g.Model} on {g.UnderlyingTradingsymbol} at {g.Forward}");
Console.WriteLine($"years to expiry: {g.YearsToExpiry}, expiry {g.Expiry}");
```

The result (`OptionGreeks`, a record) holds the Greeks and every input the SDK used (the option
price, the underlying price, `Forward`, `Rate`, `DividendYield`, the `Expiry` instant and
`CalculatedAt`), so a number can be explained. The SDK fetches what you do not supply: the script
master (downloaded or reused as by `Instruments()`, parsed once per file version) and at most two
`Quote()` calls (the future's first, then the option's). The exchange is an `Exchange` member or its
code as text in any case; the trading symbol may be in any case.

`OptionGreeksAsync` does the same steps without blocking a thread; both forms take a
`CancellationToken` that stops the download and the quotes.

### Rate, dividend yield and prices: `OptionGreeksParams`

| Property | Default | Used by |
| --- | --- | --- |
| `Rate` (`double?`) | `0.065` (6.5 % a year), `OptionPricing.DefaultRate` | both models, and the carry below |
| `DividendYield` (`double?`) | `0`, `OptionPricing.DefaultDividendYield` | the spot model (`SpotPrice`) and the carry for a future of another expiry |
| `OptionPrice` (`PriceInput?`) | quoted | the option's price instead of its last traded price |
| `UnderlyingPrice` (`PriceInput?`) | the selected future, quoted | Black-76 on this future's price |
| `SpotPrice` (`PriceInput?`) | not used | Black-Scholes-Merton on this spot price |
| `ExpiryTime` (`string?`) | the exchange's close | the expiry time, `HH:MM` or `HH:MM:SS` in IST |

Both rates are annual, continuously compounded numbers (`0.065` is 6.5 %). Pass them on each call;
nothing is stored on the client. A price is a `decimal`, decimal text, a `long`, an `int` or a
`double` (a `PriceInput`); a NaN or infinite `double` counts as no price. Building the record checks
nothing: the call refuses a non-finite rate or dividend yield, price text that is not a decimal
number, and `SpotPrice` together with `UnderlyingPrice`, with an `ArgumentException` naming the
setting, before anything is read or requested.

```csharp
using TradeSmartOnline.Sdk.Greeks;

var options = new OptionGreeksParams
{
    Rate = 0.07,
    DividendYield = 0.012,
    SpotPrice = "24500", // Black-Scholes-Merton on this spot price
};
OptionGreeks g = await client.OptionGreeksAsync(Exchange.NFO, "YOUR_NFO_OPTION_SYMBOL", options, cancellationToken);
Console.WriteLine($"{g.Model} {g.Iv}");
```

### Which model and which underlying

- **Default: Black-76 on the underlying future.** The SDK finds the future in the script master and
  quotes it. It prefers the future with the same expiry as the option, else the nearest later one,
  else the nearest earlier one. On NFO, BFO, CDS and BCD a future of a different expiry is brought to
  the option's expiry with `forward = F × e^(−(rate − dividendYield) × (Tf − To))`; the result's
  `Forward` is that adjusted price and `SameExpiryFuture` is `false`. **Set `DividendYield` for
  these options** (for an index option, the index's dividend yield; for a currency option, the
  foreign currency's interest rate), or pass `UnderlyingPrice` with your own forward for the
  option's expiry.
- **MCX: no carry.** An MCX option is on the future itself, so `Forward` is that future's quoted
  price.
- **`UnderlyingPrice`:** you give the future's price; no future is selected and no carry applied
  (`SameExpiryFuture` is `null`).
- **`SpotPrice`:** Black-Scholes-Merton on that spot price, with `DividendYield`.
- **`OptionPrice`:** overrides the option's last traded price.

After the expiry instant the option itself is not quoted: the result is status `expired`, from the
underlying. If the future's quote is then refused for that contract, the result is `no_price`.

### Expiry time and units

Time to expiry runs to the exchange's closing instant on the expiry date, in IST: NFO and BFO 15:30,
CDS and BCD 12:30, MCX 23:30. Set `ExpiryTime = "17:00"` to use another time, and for any exchange
not in that list. Time is calendar time in years of 365 days.

| Value | Unit |
| --- | --- |
| `Iv` | a fraction (`0.18` is 18 %) |
| `Theta` | price change per calendar day |
| `Vega` | price change per 0.01 of volatility (one volatility point) |
| `Rho` | price change per 0.01 of the rate (one percent) |
| `Delta`, `Gamma` | per unit move of the underlying price |

The Greeks are `double?`: a value that cannot be computed is `null`, never `NaN` or an infinity.
They are the one place in the SDK where numbers are `double`: a Greek is model mathematics, not a
price on the wire.

### `Status`

`Status` is always set, and so is `YearsToExpiry`. Check it before using the numbers.

| `Status` | Meaning |
| --- | --- |
| `ok` | Normal result. |
| `near_expiry` | Under 30 minutes to expiry (`OptionPricing.NearExpiryYears`): valid but unstable. |
| `expired` | The expiry instant has passed. Not an error: `Price` is the intrinsic value, `Iv` is `null`, `Delta` is the at-expiry delta and the other Greeks are `0`. |
| `price_at_or_below_intrinsic` | The price is at or below intrinsic value (within half a tick), or no volatility up to 500 % reproduces it. `Iv` is `null`; the Greeks are the at-expiry ones. |
| `no_price` | The option or its underlying has no last price. Every value is `null`. Retry when the market is open, or pass `OptionPrice` / `UnderlyingPrice`. |

### Errors

- `ArgumentException` before anything is read or sent: an exchange that is not one of `Exchange`'s
  members, a non-finite rate or dividend yield, price text that is not a decimal or
  `default(PriceInput)`, an `ExpiryTime` that is not `HH:MM` or `HH:MM:SS`, or `SpotPrice` with
  `UnderlyingPrice` (`ArgumentNullException` for a `null` trading symbol).
- `ArgumentException` after the script master is read: an option not in it, a malformed row, no
  usable future, or an exchange with no known close and no `ExpiryTime`; after the quotes, a rate or
  dividend yield so large that a discount or carry factor overflows a `double` (parameter name `rate`
  or `dividendYield`), or an option row whose strike is not positive (`strike`).
- A `TradeSmartException` (or a subclass) when the script-master download or a quote fails, as those
  calls fail. A quote with no last price is not an error: it gives `no_price`.
- `OperationCanceledException` when your token cancels the call.

No message carries a price.

## Pure functions: `OptionPricing`

`TradeSmartOnline.Sdk.Greeks.OptionPricing` holds static functions on `double`. They make no
request. Each refuses an invalid argument with an `ArgumentException` that names the parameter (never
a price), and answers instead where the table says:

- `Black76` and `BlackScholes` refuse a forward or spot, strike or volatility that is not positive
  and finite.
- `ImpliedVolatility` refuses an underlying or strike that is not positive and finite, but answers
  `null` for an option price that is not positive or not finite.
- `GreeksFromPrice` refuses a strike that is not positive and finite, but answers `no_price` for a
  missing (`null`), non-positive or non-finite option price or underlying (a non-finite tick size is
  refused).
- All of them refuse an unknown option type and, where the function takes one, an unknown model; a
  rate, `years` or dividend yield that is not finite; and an absurd finite rate or dividend yield
  whose discount factor (`exp(−rate · years)`) overflows a `double`.

```csharp
using TradeSmartOnline.Sdk.Greeks;

// A call on a future at 24000, strike 24000, 30 days, 6.5 % rate, 18 % volatility.
Greeks g = OptionPricing.Black76(24000, 24000, 30 / 365.0, 0.065, 0.18, "CE");
Console.WriteLine($"{g.Price} {g.Delta} {g.Status}");

// The volatility that reproduces a traded price (null when there is none).
double? iv = OptionPricing.ImpliedVolatility(g.Price ?? 0, 24000, 24000, 30 / 365.0, 0.065, "CE");
Console.WriteLine(iv);

// Everything from a traded price, with the expiry-day rules and a status.
Greeks r = OptionPricing.GreeksFromPrice(310.5, 24000.0, 24000, 30 / 365.0, 0.065, "CE", "black76", 0.0, 0.05);
Console.WriteLine($"{r.Status} {r.Iv}");
```

| Function | Returns |
| --- | --- |
| `Black76(forward, strike, years, rate, volatility, optionType)` | `Greeks`: price and Greeks on a future's price |
| `BlackScholes(spot, strike, years, rate, volatility, optionType, dividendYield = 0)` | `Greeks`: Black-Scholes-Merton on spot, with a continuous dividend yield |
| `ImpliedVolatility(optionPrice, underlying, strike, years, rate, optionType, model = "black76", dividendYield = 0)` | `double?`: the volatility (0.01 % to 500 %), or `null` |
| `GreeksFromPrice(optionPrice, underlying, strike, years, rate, optionType, model = "black76", dividendYield = 0, tickSize = 0)` | `Greeks` with the `Status` rules of the table above; `optionPrice` and `underlying` are `double?` and may be `null` |

`optionType` is `CE`/`CALL` or `PE`/`PUT` and `model` is `black76` (the default) or `bsm`, in any
letter case. `years <= 0` gives the at-expiry result (`expired`). Inside the formulas the time to
expiry is floored at one minute (`OptionPricing.MinYears`); `YearsToExpiry` reports the real value.

The record is called `Greeks`, like its namespace `TradeSmartOnline.Sdk.Greeks` (the contract's and
the other SDKs' name). With `using TradeSmartOnline.Sdk.Greeks;` your code writes `Greeks`, as above;
code inside a `TradeSmartOnline.Sdk.*` namespace of its own writes `Greeks.Greeks`.

To compute Greeks continuously from a live option chain and the stream's price of the future, see
[Live Greeks, buildup, PCR and max pain from the stream](analytics.md#live-greeks-buildup-pcr-and-max-pain-from-the-stream).

The numbers agree with the Python SDK's within the shared conformance vectors' tolerances. A
runnable program:
[`examples/Greeks`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/sdk-dotnet/examples/Greeks).

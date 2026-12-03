# Instruments and market data

Finding instruments, the script master, quotes, candles, option chains and the account reads. Every
call on this page is a read: it changes nothing, and a read that fails on the network is retried
for you. `client` is a `TradeSmart`; the usings are those of the
[guide's introduction](README.md#about-the-code-on-these-pages).

## Identify an instrument

An instrument is identified by its exchange (`Exchange.NSE`, `Exchange.NFO`, ...) and its **token**,
a `string` such as `"3045"` (never a number: tokens keep every digit). Orders name it by its trading
symbol (`"SBIN-EQ"`), market data and the stream by its token.

### Search

```csharp
foreach (ScripMatch m in client.SearchInstruments("RELIANCE").Take(5))
{
    Console.WriteLine($"{m.Exchange} {m.Tradingsymbol} token={m.Token} lot={m.LotSize} tick={m.TickSize}");
}
```

## Script master

TradeSmart publishes one instrument file per exchange (the _script master_).

```csharp
IReadOnlyList<IReadOnlyDictionary<string, string>> rows = client.Instruments(Exchange.NFO);
Console.WriteLine(rows.Count == 0 ? "no rows" : string.Join(", ", rows[0].Keys)); // the file's own column names
string file = client.DownloadInstruments(Exchange.NFO, new DownloadInstrumentsParams { DestDir = "./data" });
Console.WriteLine(file); // ./data/NFO_symbols.txt
```

- **The column layout is not documented by TradeSmart**, so a row is a read-only
  `IReadOnlyDictionary<string, string>` keyed by the file's own header cells, every value a trimmed
  string. Look at the keys once and filter with LINQ.
- **Freshness.** `Instruments(exchange)` downloads the file into a per-user cache folder
  (`%LOCALAPPDATA%\tradesmart\Cache` on Windows; `$XDG_CACHE_HOME/tradesmart`, else
  `~/.cache/tradesmart` on Linux and macOS; set `InstrumentsDir` in the configuration to use another
  folder) and reuses it until TradeSmart's next daily refresh: a cached file is fresh if it was
  written at or after the most recent refresh time (`ScriptMasterRefreshTime`, 07:00 IST by
  default). No request is made while the file is fresh. The files and folder are the same as the
  Java and JavaScript SDKs', so the SDKs share them.
- **A file the server has not regenerated yet** (weekends, holidays, a late refresh) is not
  downloaded on every call: at most every `ScriptMasterRecheckMinutes` (15) the SDK asks the server
  whether a newer file exists and keeps the cached file if not. During a TradeSmart outage such a
  re-check fails; the SDK returns the cached file and logs one Warning. A first download, or
  `Force = true`, still throws.
- **A download is a single attempt**, never retried, always on a fresh connection, and it never
  follows a redirect.
- **Timeouts.** The connect timeout covers opening the connection and `ReadTimeout` the wait for the
  response headers; then `ReadTimeout` is the longest pause **between two parts of the body**, not a
  limit on the whole download, so a large file on a slow line still completes.
- `DownloadInstruments(exchange, parameters)` only downloads and returns the file's path.
- A cached file that is not valid UTF-8 text or a valid script master (a damaged download, a damaged
  zip) throws `ResponseParseException`; delete it and call again. A text file that would unzip to
  more than 512 MiB is refused the same way and nothing is saved.
- **Size limit.** A download is read up to `MaxResponseBytes` (64 MiB; a real file's zip is a few
  MB). A longer one saves nothing: a first or forced download throws `NetworkException`, while a
  re-check of a cached file keeps that file and logs a Warning, as for any other network error
  ([Deviations](deviations.md#size-limits)).
- The rows are parsed once per file: later `Instruments()` calls return the same read-only list (the
  one the client's Greeks and sliced orders look contracts up in; a stream parses its own copy for
  its live chains) until the file changes. Still, build your symbol-to-token map once a day before
  the market opens, not inside your trading loop.
- **Several calls at once** (threads, or `Instruments`, `OptionGreeks` and `PlaceSlicedOrder`
  together, or a client and a stream) that find the file stale download it once: the others wait for
  that download and then use its file.

```csharp
// The token of one NFO contract, from the script master's own columns.
var rows = await client.InstrumentsAsync(Exchange.NFO);
var row = rows.FirstOrDefault(r => r.GetValueOrDefault("TradingSymbol") == "YOUR_NFO_SYMBOL");
Console.WriteLine(row?.GetValueOrDefault("Token") ?? "not found");
```

## Quotes and security information

```csharp
Quote quote = client.Quote(Exchange.NSE, "3045");
Console.WriteLine($"{quote.Tradingsymbol} {quote.LastPrice} {quote.High} {quote.Low} {quote.Volume}");
SecurityInfo info = client.SecurityInfo(Exchange.NSE, "3045");
Console.WriteLine($"{info.Tradingsymbol} lot={info.LotSize} tick={info.TickSize}");
```

`Quote` carries the last price and the day's values; `SecurityInfo` the contract's static details
(lot size, tick size, ISIN and more; fields the model does not name are in `Extra`).

## Candles

```csharp
DateTimeOffset now = DateTimeOffset.UtcNow;
IReadOnlyList<Candle> candles = client.HistoricalData(Exchange.NSE, "3045", new HistoricalDataParams
{
    From = now.AddHours(-3),
    To = now,
    Interval = "5",
});
foreach (Candle c in candles.Take(3))
{
    Console.WriteLine($"{c.Time} {c.Into} {c.Inth} {c.Intl} {c.Intc}");
}

TimeZoneInfo ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
DateOnly todayInIndia = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ist).DateTime);
IReadOnlyList<DailyCandle> daily = client.DailyHistory(Exchange.NSE, "SBIN-EQ", new DateOnly(2026, 1, 1), todayInIndia);
Console.WriteLine(daily.Count);
```

- `HistoricalData(exchange, token, parameters)`: intraday candles, newest first; `Interval` is the
  number of minutes as text: `"1"`, `"3"`, `"5"`, `"10"`, `"15"`, `"30"`, `"60"`, `"120"` or `"240"`
  (TradeSmart's default is 1). `Into`, `Inth`, `Intl`, `Intc` and `Intv` are open, high, low, close
  and volume. Without parameters the server's default window and interval apply.
- `DailyHistory(exchange, tradingSymbol, from, to)`: daily candles; both dates are required.
- **Time inputs** are a `TimeInput`, which converts implicitly from a `DateTimeOffset` (an instant; a
  fraction of a second is dropped), a `DateOnly` (**00:00 IST** that day), a `long` of epoch seconds,
  and a `DateTime` of kind `Utc`. So `To = todayInIndia` ends at midnight and excludes today's
  session; pass `DateTimeOffset.UtcNow` to include it. Take "today" in IST, as above: outside India
  the machine's own date can be another day. (The time zone id `"Asia/Kolkata"` works on Windows too
  on .NET 6 and newer.)
- **A `DateTime` of kind `Local` or `Unspecified` is never guessed** (`DateTime.Now`,
  `new DateTime(2026, 11, 30)`): the call that receives it throws `RequestValidationException` for
  the field `time` and sends nothing. On a trader's PC the machine's time zone is a silent source of
  a 5.5-hour error; pass a `DateTimeOffset` or a `DateOnly`.
- TradeSmart's history windows: NSE and BSE 360 days, MCX 70 days, NFO, BFO, CDS and BCD 65 days.
- Responses carry times as `DateTimeOffset`: epoch values at `+00:00`, TradeSmart's IST text at
  `+05:30`.

## Option chain

```csharp
// The symbol is a placeholder: take a real one from search or the script master.
IReadOnlyList<OptionContract> chain = client.OptionChain(Exchange.NFO, "YOUR_NFO_SYMBOL", 24000, 5);
foreach (OptionContract c in chain)
{
    Console.WriteLine($"{c.Tradingsymbol} {c.OptionType} {c.StrikePrice} {c.Token}");
}
```

`OptionChain(exchange, tradingSymbol, strikePrice, count)` returns `count` strikes on each side of
`strikePrice`. The strike is a `PriceInput` (a `decimal`, a `string`, a `long` or a `double`, sent as
in [Orders: prices](orders.md#prices-and-quantities)). `count` must be 1 to 50: outside that it is a
`RequestValidationException` (field `cnt`) and nothing is sent. The SDK limits `GetOptionChain` to 5
calls a second and 60 a minute to protect the service
([Configuration](configuration.md#rate-limits-and-retries)); to watch a chain, open a
[live option chain](streaming.md#live-option-chains) on the stream instead, which sends no REST
request.
For quotes of every contract around a strike with PCR and max pain, see `OptionChainSnapshot` in
[Option analytics](analytics.md#chain-snapshot-pcr-and-max-pain); for IV and Greeks,
[Option Greeks](greeks.md).

## Account reads

```csharp
UserDetails profile = client.Profile();
Limits limits = client.Margins();
IReadOnlyList<Position> positions = client.Positions();
IReadOnlyList<Holding> holdings = client.Holdings(new HoldingsParams { Product = Product.CNC });
IReadOnlyList<Order> orders = client.Orders();
IReadOnlyList<Trade> trades = client.Trades();
Console.WriteLine($"{profile.UserId}: cash {limits.Cash}, {positions.Count} positions, {holdings.Count} holdings, "
    + $"{orders.Count} orders, {trades.Count} trades");
foreach (Position p in positions.Where(p => p.NetQuantity != 0))
{
    Console.WriteLine($"{p.Tradingsymbol} {p.NetQuantity} @ {p.Netavgprc}, realised {p.RealizedPnl}");
}
```

An empty book is an empty list, never an error. Every model keeps the whole wire object in `Raw` (wire
key to value, numbers as their exact text) and the keys it does not name in `Extra`.

# Deviations from the Python reference

Every TradeSmart SDK follows one shared behaviour contract, and the Python SDK is its reference
implementation. The .NET SDK passes the same conformance vectors. Where .NET makes an exact copy
impossible, unsafe or un-idiomatic, it differs on purpose; this page lists every such difference with
its reason. None of them weakens the order-safety rules: an order is sent at most once, and an unclear
outcome is always reported.

## Shape of the API

- **One client and one stream class.** Python has `TradeSmart` and `AsyncTradeSmart`, and two stream
  classes. .NET has `TradeSmart` and `TradeSmartStream`, each with a blocking and an `Async` form of
  every method, the usual .NET pattern (the contract allows it). The stream's events, async handlers
  and `ReadAllAsync` cover both Python stream classes.
- **Names** are the contract's in PascalCase (`place_order` is `PlaceOrder`), exceptions end in
  `Exception` (`ApiException`, not `APIError`), and where Python raises `ValueError` or `TypeError`
  .NET throws `ArgumentException`.
- **Enum members keep the contract's spelling**: `Exchange.NSE`, `Product.MIS`, `OrderType.SL_M`,
  `GttAlertType.CHANGE_PERCENT_ABOVE`, `StreamState.CONNECTED`, not .NET's `Nse` or `SlM`. They are the
  exchange's vocabulary that traders know, and every TradeSmart SDK spells them so.
- **Open enums are `readonly record struct`s**, not C# `enum`s, so a value TradeSmart adds later is
  kept (`IsKnown` false) instead of failing. A string converts to one implicitly (`OrderType o =
  "LMT";`); a `null` string throws `ArgumentNullException`.
- **Optional parameters are one parameters record** per method (`new PlaceOrderParams { ... }`) instead
  of keyword arguments. Its properties are not C# `required`, so a missing value is the contract's
  `RequestValidationException` naming the wire key, raised by the call with nothing sent. A parameters
  record's `ToString()` shows its type and the names of the properties that are set, never a price,
  symbol or id (Python's keyword arguments have no such object).
- **Cancellation is a `CancellationToken`** on every method, blocking forms included, and a cancelled
  call throws `OperationCanceledException`, the .NET counterpart of Python's `KeyboardInterrupt` /
  `asyncio.CancelledError` passing through
  ([Threads, UI programs and cancellation](threads-and-cancellation.md)). For an order cancelled after
  the request was handed over, the time on its `unknown` outcome line is measured from that hand-over,
  in both forms.
- **The login command is a .NET tool of its own**, the NuGet package `TradeSmart.Tool` (command
  `tradesmart`, run without installing as `dnx TradeSmart.Tool login`; [The login command](login.md)),
  not a module of the library as Python's `python -m tradesmart`: a .NET library package cannot also be
  a command, and a program that uses the SDK never loads the command's code. Its assembly is
  `TradeSmart.Tool.dll`, not `tradesmart.dll`, which beside `TradeSmart.dll` would be the same file on
  Windows and macOS. Its messages name it `dnx TradeSmart.Tool`.
- **The login command's small differences** (the Java SDK's too): `--port` takes ASCII digits only
  (Python's `int()` takes other digits as well), a pasted `code=abc#frag` gives the code `abc`, and
  `--help` is one text for every command.
- **`Greeks` and `Analytics` share their namespace's name**: the record `Greeks` is in
  `TradeSmartOnline.Sdk.Greeks` and the class `Analytics` in `TradeSmartOnline.Sdk.Analytics`, the
  contract's and the other SDKs' names. Code with the `using` directive writes `Greeks` and
  `Analytics.Pcr(...)`; only code inside a `TradeSmartOnline.Sdk.*` namespace of its own needs
  `Greeks.Greeks` or `Analytics.Analytics` ([Reference](reference.md#namespaces)).

## Connections and HTTP

- **`MaxKeepaliveConnections` is validated and kept but not applied.** .NET's `SocketsHttpHandler` has
  no separate cap on idle connections; `MaxConnections` and `KeepaliveExpiry` apply per client.
- **Proxies come from the system default proxy** (`HttpClient.DefaultProxy`: the Windows Internet
  Options, `HTTPS_PROXY` on Linux and macOS). There is no proxy setting, because the contract has none.
- **No injected HTTP handler.** Python accepts your own `httpx` client. .NET accepts no
  `HttpMessageHandler`: a handler chain can follow redirects or resend a request the SDK cannot see,
  and could not take the SDK's order-safety settings. Proxies are covered by the system proxy, and
  tests by the seams in [Testing your code](testing.md). Custom TLS settings are not offered.
- **Order requests reuse warm connections and are sent at most once.** .NET's handler can transparently
  resend a request on a pooled connection that turns out closed. A state-changing request's body can
  be written only once, so such a resend fails before any byte goes out and the call reports an unknown
  outcome instead of sending the order twice; it is never sent with `Expect: 100-continue`.
- **Pooled connections are renewed every 10 minutes.** Python's `httpx` client keeps a connection until
  it idles out, so a busy process never looks the API host up again. .NET retires each connection
  after 10 minutes, between requests only, so a long-lived client follows a DNS change
  ([Configuration: Connections](configuration.md#connections)).
- **A response containing a lone UTF-16 surrogate escape** (`"\ud800"` with no pair) is a parse error
  rather than text kept as is.
- **Response bodies are limited to `MaxResponseBytes`** (64 MiB by default); Python reads a body of any
  size. See [Size limits](#size-limits).
- **`Retry-After`** (read on an HTTP 429 only) must be a plain number of seconds in the strict decimal
  grammar of [Prices, numbers and times](#prices-numbers-and-times); an HTTP date or anything else is ignored and the normal back-off applies. Python reads
  it with `float()`, which accepts a little more. `RetryAfter` is a `TimeSpan?`.

## Prices, numbers and times

- **`decimal` holds 28-29 significant digits** and magnitudes up to about 7.9 × 10²⁸; Python's
  `Decimal` is unbounded. A response number `decimal` cannot hold exactly (too large, or too many
  digits) is treated as a field that does not parse: the typed value is `null` and the original text
  stays in `Raw`. A price input beyond that range or precision (a `double` included) is refused with
  `RequestValidationException`, type `decimal_parsing`, never rounded.
- **A `double` price is sent as its shortest round-trip text**, as Python's `repr` (`0.1 + 0.2` is
  `0.30000000000000004`; round with `Prices.RoundToTick`), with two differences: an integral `double`
  is sent without a fraction (`2000.0` is `2000`, Python `2000.0`), and `-0.0` is sent as `0`.
- **`Prices.RoundToTick` never returns a negative zero**: a negative price that rounds to zero is
  `0.00`, where Python writes `-0.00` (`decimal` keeps no sign on zero).
- **The decimal grammar is stricter** for `string` prices and for numbers in responses: ASCII digits
  only, no `_` separators (`"2_000"` is refused), an exponent within ±1000 (the JavaScript and Java
  SDKs' grammar). Python's `Decimal` accepts more.
- **A `char` passed as a price** converts through C#'s implicit `char`-to-`int` conversion, so `'5'`
  is the number 53: pass a `string` or a number.
- **A blank text price on a market order type** (`"  "` with `MARKET` or `SL_M`) is refused with
  `RequestValidationException`; Python sends it as price `0`. An unset price is still sent as `0`.
  (The Java SDK does the same.)
- **Time inputs**: a `DateTime` of kind `Local` or `Unspecified` (.NET's naive time, `DateTime.Now`) is
  refused with `RequestValidationException` on the field `time` and nothing is sent; Python refuses a
  naive `datetime` the same way, and .NET adds `Local` because on a trader's PC the machine's time zone
  is a silent source of a 5.5-hour error. A `DateTime` you convert to a `DateTimeOffset` yourself
  before the call is an instant and cannot be refused. `AccessToken.Of` refuses the same two kinds.
- **`HistoricalDataParams.Interval` is a `string`** (`"5"`); Python also takes an `int`.
- **IST timestamps in responses** are parsed more narrowly than Python's `strptime`: ASCII digits,
  exactly one space between date and time. Text outside that shape is a field that does not parse,
  handled by the contract's field rules (a lenient field becomes `null` with the text kept in `Raw`).
  The Java SDK does the same.
- **Model records compare by content, and `Raw` is part of it.** A typed `decimal` property compares by
  value (`1.5m == 1.50m`), but `Raw` keeps each JSON number as its exact text, so the same row sent
  once as `2.50` and once as `2.5` parses to two records that are not equal (Python's models compare
  equal there). Compare the properties you care about, not whole records.

## Configuration

- **Settings are typed properties.** An `int` setting cannot receive `2.0` at compile time.
  `ClientConfig.FromDictionary` takes the contract's snake_case names with untyped values and checks
  them as Python does, with three differences: a `decimal` is accepted for a number setting, an
  integer setting is limited to the `int` range, and `HH:MM` takes ASCII digits only.
- **A configuration is validated when a client or stream receives it**, not when the record is built:
  an object initializer cannot run checks. `ClientConfig.Validate()` checks one yourself.
- **Environment values** (and `APPDATA`, `XDG_CONFIG_HOME`) that hold only whitespace count as unset;
  Python treats only an empty value so.
- **The sandbox setting is a nullable enum.** The contract's `environment` setting is
  `ClientConfig.Environment`, a `TradeSmartEnvironment?` (`Production` or `Sandbox`; `null` is "not
  set"), not text. `ClientConfig.FromDictionary` takes the contract's key `environment` as the text
  `production` or `sandbox` (or a `TradeSmartEnvironment`). A client or stream reports it as
  `Environment`, and a stream built with `TradeSmartStream.FromClient(client, options)` whose
  configuration names the other environment than the client's is a `ConfigurationException`. The
  sandbox's login command is `dnx TradeSmart.Tool login --sandbox`.

## The saved login

- **The token file's owner is not compared on Linux and macOS.** The SDK checks the file's permission
  bits on the opened file (it must not be open to group or others), but .NET has no API for a file's
  owning user. The gap: a process running as root (in a container, say) would accept a private file
  that another user placed there. Windows is not checked, as the contract allows. The same holds for
  the login command's saved keys file (`credentials.json`): its mode is checked, its owner is not.
- **On Windows the token file and the saved keys file get an owner-only access list** when the SDK or
  the login command writes them: full control for you (and for the owner of new files, when that
  differs, as for an elevated process), no other entry, nothing inherited from the folder, as the
  Java SDK does. Python leaves both files with the folder's permissions, which under `%APPDATA%` are
  private but elsewhere (a `--token-file` or `TRADESMART_TOKEN_FILE` outside your profile) may let
  other users of the computer read them. Reading does not check the access list. The access list is
  part of creating the file, so when it cannot be set (the process's user cannot be looked up, or
  the file system or share refuses it) the save fails and nothing is written; Java logs a warning
  and writes the file without it.
- **An existing folder open to others is dealt with on save** (Linux and macOS; the login command
  is what saves): the SDK's own folder (the default location's `tradesmart` folder, as used without
  `TRADESMART_TOKEN_FILE`) loses its group and other bits, keeping yours, setgid and sticky, and the
  command prints one line saying so. Any other folder, or the SDK's folder when it is a symbolic
  link, is never changed: when group or others can write to it (and so replace the saved files) the
  command prints one warning asking you to `chmod 700` it. A folder that cannot be changed (owned by
  another user) or whose mode cannot be read gets a warning and the save goes on. Python only creates
  a new folder `0700`. The Java SDK does the same for its own folder but warns about any other folder
  that group or others can access at all; .NET warns only when they can write to it, since reading
  or listing the folder reveals nothing (the files are `0600`).
- **An empty file, a file that is not a regular file, or one over 64 KiB is refused unread** (the
  token file and the saved keys file; a real one is under 1 KiB), with "is empty or not a regular
  file" or "is too large (over 65536 bytes)" and the hint to delete it and log in again. A FIFO or a
  device has no length, so `TRADESMART_TOKEN_FILE` pointing at one is refused without being opened
  (opening a FIFO would wait for a writer, and `/dev/zero` never ends), as the Java SDK refuses a
  file that is not regular. Python reads whatever the path holds; an empty file is "not valid JSON"
  there.
- **A saved token that cannot be sent** (characters an HTTP header cannot carry) is refused when the
  file is read, with the login hint; Python refuses it when the client is created. The outcome is the
  same: log in again.

## Errors and responses

- **`Request()` returns JSON numbers as their exact text** (a `string`), as the models' `Raw` does:
  `decimal` cannot hold every JSON number and mixed number types would be unpredictable. A JSON number
  and a string with the same digits therefore look alike in the result.
- **`Request()` payload values** are `string`, `decimal`, integer types, `bool`, and dictionaries or
  lists of them. A `double`, a `float`, a `null`, an open-enum value (pass its `Wire` text) or a typed
  list such as `int[]` or `List<int>` (use `object?[]` or `List<object?>`) is an `ArgumentException`
  before anything is sent.
- **A response that fails to parse into a model** gives a `ResponseParseException` whose `Body` is the
  whole redacted response (at most 2,000 characters) and whose `HttpStatus` is the real status; Python
  shows the redacted failing item and no status. When a protected field fails, the message lists the
  protected keys only, and a non-object item in a list of objects is named by the list's key without
  its index.
- **A lenient list field that fails to parse is an empty list**, not `null` as in Python (lists are
  never `null`): for example `Holding.Instruments` (`exch_tsym`), `Gtt.OcoTriggers` (`oivariable`) or
  child orders. An absent list and one that failed look the same; the failure logs a WARNING, and
  `Raw.ContainsKey("<key>")` tells whether the server sent the field.
- **The "unknown shapes" log** of IST timestamps has no final "50 shapes logged" line.
- **The order id on an outcome line** (`PlaceOrder accepted order_id=...`) is written only when it is
  visible ASCII, whether the server acknowledged it or your payload carried it; otherwise the line
  shows `-`, so a line break in an id cannot forge a log line. Python writes the id as received.

## Size limits

The contract states no size limit, and Python has none. The .NET SDK, like the Java SDK, sets them so
that a damaged or hostile response (or a proxy that rewrites one) cannot exhaust memory:

- **Response bodies: `MaxResponseBytes`, 64 MiB by default** (`67108864`; REST replies and
  script-master downloads; the largest real responses are a few MB; at most 2,147,483,590). The body
  is read into one buffer that grows as bytes arrive and is counted as it arrives; a longer one is
  abandoned at once (when the server announces a longer `Content-Length`, before any of it is read)
  and its connection closed, so no more than the limit plus one byte is held. On a state-changing
  call (an order, GTT or OCO write) the request may already have been executed, so the outcome is
  unknown: `OrderStatusUnknownException`, never resent. On a read it is a `NetworkException` that is
  not retried (the same body would come again). Both messages name the setting and its value
  (`the response body exceeded max_response_bytes (67108864 bytes)`), never the body. A script-master
  download over the limit saves nothing; a failed re-check of a cached file keeps that file, as for
  any other network error.
- **The script master's text file: 512 MiB unzipped** (an NFO file is tens of MB); a larger one is
  refused with `ResponseParseException` and nothing is saved.
- **The token file and the saved keys: 64 KiB** each; see [The saved login](#the-saved-login).

## Script master

- **The default cache folder** is `%LOCALAPPDATA%\tradesmart\Cache` on Windows and
  `$XDG_CACHE_HOME/tradesmart` (else `~/.cache/tradesmart`) on Linux and macOS, the same as the
  JavaScript and Java SDKs, so the files are shared with them.
- **The field length limit counts UTF-16 code units**, as .NET strings do; Python counts code points,
  so a field of characters outside the Basic Multilingual Plane reaches the limit sooner.
- **A file that cannot be saved** throws `IOException` or `UnauthorizedAccessException` (Python raises
  `OSError`).
- **One download per file at a time.** Concurrent calls that find the same file stale (in one
  process, a client and a stream included) wait for one download instead of each sending their own,
  as in the Java SDK; Python and JavaScript download once per caller. The contract does not say.
- **`Instruments()` returns the same read-only list** for one version of the file (it is parsed once
  and kept with the index the Greeks and sliced orders use); Python parses the file again and returns
  a new list on every call.

## Sliced orders

- **A cancelled sliced order** passes the `OperationCanceledException` through unchanged and puts the
  order ids placed and the partial result in its `Exception.Data` (keys `SlicedOrderData.NoteKey`,
  `SlicedOrderData.SlicedResultKey`); Python attaches a note to the exception. Await the task to keep them:
  `.Wait()` and `.Result` throw an `AggregateException` with a new exception, without them. Bound a sliced order with
  `CancelAfter` on its token: `Task.WaitAsync(timeout)` does not stop the slices.

## Streams

- **Events are raised on an SDK thread** (`tradesmart-callbacks`), never on your UI thread; WinForms
  and WPF programs marshal them with `BeginInvoke` / `Dispatcher.InvokeAsync`. The SDK does not marshal
  for you: a busy UI thread would stall the stream's delivery.
- **An exception from a `StateChanged` handler is only logged**, as one from an `Error` handler; other
  handlers' exceptions go to `Error`.
- **The blocking `Stop()` never abandons a running handler** after its timeout as the async close does;
  it returns, and the handler (on a background thread) may finish later.
- **Subscribing before `Start()` is allowed**: the keys are sent on connect (the Java SDK refuses).
- **Subscribing is refused once a close has started**, not only once the stream is `CLOSED` (Python's
  async stream).
- **One stream class, two log levels for the messages a stop leaves undelivered**: with a
  `MessageAsync` handler they are counted in one Warning (the contract's async stream); with event
  handlers only, in one Debug line (its sync stream). The text is the sync stream's: "stream stopped:
  N received messages were not delivered to the callbacks (M order/position updates)".
- **An inbound message is capped at 1 MiB**, fixed: a larger one is not read, a Warning gives its size,
  and the connection is dropped and reconnected (Python's WebSocket library has the same default
  limit; there is no setting).
- **A close frame without a status code is logged as a normal close (code 1000)**, with the hint about a
  second stream of the login, where the other SDKs log `WebSocket connection lost; reconnecting`:
  .NET's `ClientWebSocket` reports both as 1000.

## Greeks and analytics

- **`Analytics.ClassifyBuildup` has a `decimal?` overload and a generic one** for any other number
  type (`ClassifyBuildup<T>` with `T : struct, INumber<T>`, nullable or not), where the contract takes
  one function of "Decimal, integer or float". A plain `double?` overload beside the `decimal?` one
  would make a call with integer literals ambiguous; the generic one infers `T` from the arguments
  (`int` for `5, -3`, `double` for `1.5, 200.0` or `1.5, 200`), so the two changes need a common
  type, and a call with a literal `null` and a `double` needs a typed null (`(double?)null`). A NaN
  or infinite change is `NEUTRAL`, as in the contract.
- **`Analytics.BuildupFromSnapshot` has two overloads**: an `IReadOnlyDictionary<string, string>`,
  the type the stream's `Snapshot(key)` returns, so a stream snapshot goes in as it is, and an
  `IReadOnlyDictionary<string, object?>` for values that are numbers or text (Python's plain `dict`):
  a `decimal` is used as it is, another number is read from its invariant text (a `double` from its
  shortest round-trip text, as Python's `str(float)`), and a `bool` or `null` counts as missing.
  `BuildupFromSnapshot(null)` with a literal `null` does not compile (two overloads match); a `null`
  of either dictionary type throws `ArgumentNullException`. In both overloads a number `decimal`
  cannot hold exactly (beyond its range, such as `1e300` as text or as a `double`, or with more
  significant digits than it keeps) counts as missing, so its change is `null` and the state
  `NEUTRAL`; Python reads it as a value and classifies by its sign.
- **A put-call ratio below 0.1 keeps fewer digits** than Python's: `decimal` holds 28 decimal places,
  so `1 / 30` is `0.0333333333333333333333333333` where Python has one more 3. Ratios of 0.1 and above
  match digit for digit. Sums and products of inputs with 29 or more significant digits can keep one
  digit more than Python's 28.
- **`OptionChainSnapshot.Missing` names a contract with neither a trading symbol nor a token by its
  strike in plain decimal text** (`1000 CE`); the Python reference prints a large strike in scientific
  form (`1E+3 CE`).

## The offline broker

- **Two drills cannot be exact over real sockets.** The broker is a real loopback server and its
  clients are built with the public constructor, so a drill can only cut a connection, not reach into
  the client's transport.
  - `Drills.TimeoutAfterSend()`: the call takes effect, then the connection is reset with no reply. An
    order gets `OrderStatusUnknownException` at once, as the contract says. A read is retried (the drill
    fires once, so the retry succeeds); with `MaxRetries = 0` it gets `NetworkException`, not
    `RequestTimeoutException` (a real read timeout would make every such test wait the client's
    `ReadTimeout`).
  - `Drills.ConnectError()`: the broker learns the endpoint only once the request has arrived, so it
    neither records nor applies the call and resets the connection. A read is retried (the retry
    succeeds); with `MaxRetries = 0` it gets `NetworkException`, as the contract says. An **order gets
    `OrderStatusUnknownException`** (it reached the socket), not the contract's `NetworkException`: the
    safe side, and no order is booked.
- **`Drills.RateLimit(retryAfter)` sends `Retry-After` in whole seconds, rounded up**; the Python
  broker sends a fractional value. The SDK reads only a plain number of seconds
  ([Connections and HTTP](#connections-and-http)).
- **`Instrument.InstrumentType`** is the Python broker's `instrument` field: C# does not allow a
  member named like its type.

## Live option chains

- **No matching contract, or an expiry already past,** is an `ArgumentException` whose message names
  the symbol you passed (the contract's chain message), although other messages never repeat symbols.
- **`OptionChain` works before `Start()`**: the window is subscribed on connect.
- **A window that would go over 1,000 subscriptions** throws `SubscriptionLimitException` from
  `OptionChain`.
- **A chain disposed from its own first `Updated`** (while `OptionChain` is still creating it) is
  returned closed, with no further updates; `OptionChain` throws "closed" only when the stream
  itself closed the chain first (also when the handler disposes it after that). The Python and Java
  SDKs currently throw "closed" also when the handler disposed the chain first.

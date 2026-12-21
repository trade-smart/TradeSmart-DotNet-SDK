# Architecture

How the TradeSmart SDK for .NET is built, for contributors and for anyone who wants to know what runs
when they call it.

## One contract, several SDKs

TradeSmart's SDKs for Python, JavaScript, Java, .NET, Go and Rust follow one language-neutral behaviour
contract, with shared conformance vectors (inputs and expected outputs as JSON) and test fixtures.
The Python SDK is the reference. The .NET SDK runs every vector file of the contract, the required
level and the recommended one, in its own test suite (the few cases C# cannot express are pinned with
their reasons); where .NET differs on purpose, [Deviations](deviations.md) says how and why.

## Dependencies

One runtime dependency, `Microsoft.Extensions.Logging.Abstractions`; everything else is the .NET base
library: `HttpClient` over `SocketsHttpHandler` for REST, `ClientWebSocket` for the stream,
`System.Text.Json`'s low-level `Utf8JsonReader` for reading JSON (no reflection, no
`JsonSerializer`), `System.IO.Compression` for the script master. The library is marked
AOT-compatible and trimming-safe.

## Layers

- **Public surface** (`TradeSmartOnline.Sdk` and its sub-namespaces): the client, the stream, the
  parameters records, the generated models and open enums, the exceptions.
- **A sans-I/O core** (internal types): building requests (the `jData` encoder, which escapes exactly
  as the contract says and checks every byte against the shared vectors), reading JSON with numbers
  kept as their exact text until a field converts them, classifying answers (the per-endpoint success
  words), the retry decision, the rate limiters, the order outcome log, the slicing planner, the
  redaction of secrets, time conversion and validation. These are plain functions shared by the
  blocking and the `Async` forms, which differ only in how they wait.
- **A call engine** runs every REST method: check the token, validate, wait for the rate limiter,
  wait for a free connection, send, classify, retry a read, log an order's outcome.
- **Transport**: one `HttpClient` per client over the SDK's own `SocketsHttpHandler`: no redirects,
  no cookies, HTTP/1.1 exactly, a connection cap with a timed wait in front of it, the contract's
  timeouts applied by the SDK, pooled connections renewed every 10 minutes, and every body read into
  one buffer up to `MaxResponseBytes`. The blocking forms use the synchronous `HttpClient.Send`, so
  they never wait on a `Task`.
- **Stream engine**: a reader thread that only parses and queues, a dispatcher thread that runs your
  handlers, a state machine, heartbeats, reconnects with back-off, resubscription, per-instrument
  snapshots, the backlog merge rule, and the live option chains fed from touchline messages.
- **Derived reads and pure functions**: `OptionGreeks`, `OptionChainSnapshot` and `Buildup` are built
  on the client's own `Quote`, `OptionChain` and `HistoricalData` calls and the script master, through
  the same call engine; the Greeks (`double`) and analytics (`decimal`) functions under them need no
  network.
- **The offline broker** (`TradeSmartOnline.Sdk.Testing`): a loopback HTTP and WebSocket server in
  the same package, which real clients and streams talk to in your tests ([Testing your
  code](testing.md)).

## Order safety

- A state-changing request is **sent at most once**. It is never retried by the SDK, never re-sent
  by the HTTP handler (its body can be written only once, so a hidden re-send on a reused connection
  fails before any byte goes out and the call reports an unknown outcome), never sent with
  `Expect: 100-continue`, and never follows a redirect. Orders keep using warm pooled connections:
  this was proven with loopback tests that reset and close connections at the worst moments.
- An ambiguous outcome is `OrderStatusUnknownException`, decided by the exact success word of each
  endpoint, never guessed.
- Every response body is parsed whatever the HTTP status: the `stat` and `emsg` fields decide.

## Models

The response records and open enums are generated from the contract's machine-readable model file
by a small .NET program in `scripts/`, never edited by hand; a test fails when the generated code is
stale. A generated parser per model applies the contract's field types, leniency rules and protected
keys.

## Packaging

The library package, `TradeSmart`, for `net10.0` (it runs on .NET 10 and newer), with XML
documentation, symbols (`.snupkg`) and the public API tracked by an analyzer, so an accidental API
change fails the build. The login command is a second package, the .NET tool `TradeSmart.Tool`
([The login command](login.md)), versioned and released with the library; a program that uses the
SDK needs only `TradeSmart`. Every restore is locked to the committed `packages.lock.json` files and
nuget.org, and a release attests both packages, their assemblies and a CycloneDX SBOM of each
([how to verify one](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/SECURITY.md#verifying-a-release)).

## Testing

xUnit v3 on Microsoft.Testing.Platform, in Docker, with no network but loopback. Unit tests,
conformance tests over the shared vectors, integration tests against loopback HTTP and WebSocket
servers, the wire text of a representative set of calls under Hindi (`hi-IN`), German (`de-DE`) and
Arabic (`ar-SA`) cultures in every run, the whole suite again under `hi-IN` and `de-DE` before a merge
or a release, a coverage floor that only rises, a compile check of every C# block of this guide, and a
scan of every public file for secrets and private material ([Testing your code](testing.md)).

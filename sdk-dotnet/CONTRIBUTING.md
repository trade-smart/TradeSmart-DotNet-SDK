# Contributing to the .NET SDK

Thanks for helping. The SDK lives in `sdk-dotnet/`. It implements the behaviour contract in
`specifications/`, the same one the
[Python](https://github.com/trade-smart/TradeSmart-Python-SDK),
[JavaScript](https://github.com/trade-smart/TradeSmart-JavaScript-SDK) and
[Java](https://github.com/trade-smart/TradeSmart-Java-SDK) SDKs follow, and passes the same
conformance vectors.

**Everything runs in Docker from `sdk-dotnet/`.** Never install the .NET SDK or packages on your
computer for this project. The NuGet packages live in a named Docker volume, filled by the `deps`
service (the only build service with a network); the test services run without a network (loopback
only) and never restore (`--no-restore`). In Git Bash on Windows, prefix the commands with
`MSYS_NO_PATHCONV=1`.

`global.json` pins the SDK with `rollForward` `disable`, so outside Docker the examples and any build
from source need exactly the .NET SDK `global.json` names (10.0.404): a newer patch or feature band
is refused ("A compatible .NET SDK was not found"). The Docker images hold exactly that SDK, and CI
and the release workflow check it first (`sh scripts/sdk-version-check.sh`).

Packages come from nuget.org only (`nuget.config`), and every project restores from its committed
`packages.lock.json`: every restore is locked and fails if a lock file would change. After you change
a package (`Directory.Packages.props` or a project's references), `docker compose run --rm deps` writes
the new lock files; commit them with the change.

```bash
docker compose build                                              # once, and after Dockerfile changes
docker compose run --rm deps                                      # once, and after package changes (fills the NuGet volume)
docker compose run --rm dev sh -c "dotnet format --verify-no-changes && dotnet format tests/TradeSmart.LiveTests --verify-no-changes && dotnet format tests/TradeSmart.AotSmoke --verify-no-changes"
                                                                  # format and style check: the solution, the live suite and the AOT smoke test (dotnet format fixes)
docker compose run --rm dev sh -c "dotnet build -c Release --no-restore && dotnet build tests/TradeSmart.LiveTests -c Release --no-restore"
                                                                  # analyzers, nullable, AOT and public-API checks as errors; builds the examples and the live suite
docker compose run --rm dev sh -c "rm -f TestResults/tradesmart.cobertura.xml && dotnet test -c Release --no-restore --coverage --coverage-output-format cobertura --coverage-output tradesmart.cobertura.xml && dotnet msbuild tests/TradeSmart.Tests -t:CoverageFloor -p:Configuration=Release -nologo"
                                                                  # unit, conformance and integration tests with coverage, then the coverage floor
docker compose run --rm dev dotnet test tests/TradeSmart.LiveTests -c Release --no-restore
                                                                  # the live suite's offline tests (every live test skipped)
docker compose run --rm dev sh -c "dotnet publish tests/TradeSmart.AotSmoke -c Release --no-restore -o tests/TradeSmart.AotSmoke/bin/aot && tests/TradeSmart.AotSmoke/bin/aot/TradeSmart.AotSmoke"
                                                                  # the Native AOT smoke test: publish with PublishAot, run, prints ok (about 40 s)
docker compose run --rm dotnet11 dotnet test -c Release --no-restore   # the same build on the .NET 11 runtime
docker compose run --rm dev dotnet test -c Release --no-restore -- --culture hi-IN
docker compose run --rm dev dotnet test -c Release --no-restore -- --culture de-DE
                                                                  # the whole suite under a Hindi and a German culture
docker compose run --rm dev dotnet pack -c Release --no-restore   # both packages, in src/TradeSmart*/bin/Release
docker compose run --rm deps sh scripts/sbom.sh                   # each package's CycloneDX SBOM (needs nuget.org)
docker compose run --rm dev sh scripts/package-check.sh           # both packages' files, nuspecs, symbols, dependency floor and SBOMs
docker compose run --rm dev sh scripts/release-assets.sh          # the files a release attests, in bin/release/
```

**`dev` and `dotnet11` build into the same `bin/` and `obj/` folders:** run them one after the
other, never at the same time.

**One test class, or several** (xUnit v3 on Microsoft.Testing.Platform: the options go after `--`,
and `--filter-class` takes a pattern and may be repeated):

```bash
docker compose run --rm dev dotnet test -c Release --no-restore -- --filter-class '*.DocsCompileTests'
docker compose run --rm dev dotnet test -c Release --no-restore -- --filter-class '*.SignupLinkTests' --filter-class '*.PublicTextTests'
```

`--filter-method '*.Name'` selects single test methods the same way.

**The coverage floor** (`TradeSmartCoverageFloor` in `Directory.Build.props`) is the line coverage
of `TradeSmart.dll` when it was set, rounded down. The test line above deletes the old report, runs
the tests with coverage, then the `CoverageFloor` target fails below the floor or on a report older
than the built library. Raise the floor with the coverage; never lower it.

**The read-only live suite** (`tests/TradeSmart.LiveTests`) talks to the real service and is opt-in:
every live test is skipped, with the reason, unless `TRADESMART_LIVE_TESTS=1`. It is not a project of
`TradeSmart.slnx`, so no solution-level command runs it (`deps` restores it, and the format, build and
offline-test lines above name it), and of the compose services only `live` receives that variable
from your shell. It only reads (a scan in the main suite fails on any method that places, changes
or cancels an order, GTT or OCO, signs in, or sends an arbitrary endpoint), runs serially and
refuses parallel execution, and skips (never fails) when the market is closed, the account is empty or a contract is missing. Log in first with
the `login` service (`docker compose run --rm --service-ports login --client-id <ID>`, after building
the tool as the header of `compose.yaml` shows; the saved login is shared through a Docker volume with
the other SDKs' login commands), then:

```bash
docker compose run --rm -e TRADESMART_LIVE_TESTS=1 live dotnet test tests/TradeSmart.LiveTests -c Release
```

The `dev` line above for the live suite never receives the variable: it reports every live test as
skipped and runs only the suite's offline tests. What a live run observed (response shapes and
latencies, never values, account ids only as whether they match) goes to the git-ignored
`.live-results/` folder.

## Gates before a change is done

1. The format line above passes (the solution, the live suite and the AOT smoke test).
2. The build line above passes (warnings are errors; it also builds every example and the live suite).
3. The test line above passes on `dev`, coverage floor included, and so do the live suite's offline
   line and the Native AOT smoke test (`tests/TradeSmart.AotSmoke`: a small program using the library,
   published with `PublishAot`, so a trimming or AOT warning fails it, and run).
4. Before a merge: `dotnet test` on `dotnet11` too, and the whole suite under the `hi-IN` and `de-DE`
   cultures (the two `--culture` lines above), so no wire text depends on the machine's locale.
5. Before a release: everything above, and also `dotnet pack`, `scripts/sbom.sh` (on `deps`),
   `scripts/package-check.sh` and `scripts/release-assets.sh` on `dev`;
   then three checks of the login command by hand, which need a person at a real terminal, on Windows
   (Windows Terminal and the classic console) and on Linux: Ctrl-C at the no-echo Secret Key prompt
   prints "Cancelled.", exits `1` and leaves the terminal echoing; Ctrl-C while it waits for the
   redirect prints "Cancelled.", exits `1` and sends or saves nothing; and a real browser launch opens
   the login page (with no usable browser the command falls back to the paste prompt). The CI's
   Windows jobs must pass. They also run the two Windows access-list tests of the token and saved-keys
   files by name (they skip on Linux and macOS), with `--fail-skips on --minimum-expected-tests 2
   --output Detailed`, so a skipped or missing test fails the job and its log names both as passed.
   In the release commit, remove "(unreleased)" from `README.md` and `repo-root/README.md` and date
   the `CHANGELOG.md` entry (`scripts/package-check.sh --release` refuses the package otherwise), and
   move the lines of `src/TradeSmart/PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt`.
6. If you changed `specifications/`, the behaviour contract shared with the other SDKs, say so in the
   pull request: the change must hold for those SDKs too.

The default test run allows no network except loopback and points the saved login and cache folders
at an empty temporary folder. Tests that would talk to TradeSmart are opt-in, read-only, and never
part of a default run; tests that place orders must never use a funded account.

## Rules

- **Only what the documentation specifies.** Never invent endpoints, fields or behaviour; the contract
  in `specifications/sdk-behaviour.md` is the source of truth, and the Python SDK decides where it is
  silent. A deliberate difference goes into `docs/deviations.md` with its reason.
- **Orders are never retried, and sent at most once.** `PlaceOrder`, `PlaceMultiOrder`, `ModifyOrder`,
  `CancelOrder`, `ExitSNOOrder`, `GenAcsTok`, the GTT, OCO and iceberg writes. An ambiguous outcome is
  `OrderStatusUnknownException`. Never follow a redirect; never send `Expect: 100-continue`.
- **No `double` on the money path.** Prices, money and volumes are `decimal`; no number in a response
  is read through a `double`; wire text always uses `CultureInfo.InvariantCulture`.
- **Never log or store secrets.** Tokens, secret keys, checksums and codes never appear in a log, an
  exception or a fixture. Tests use synthetic values only; no real account id anywhere. Logging goes
  through `ILogger` only (the `LoggerMessage` source generator); the library never writes to the
  console.
- **Models are generated.** Edit `specifications/models.json`, then regenerate:

  ```bash
  docker compose run --rm dev dotnet run --property:PublishAot=false --property:NuGetAudit=false scripts/GenModels.cs -- ../specifications/models.json src/TradeSmart
  ```

  Never edit a `*.g.cs` file by hand; a test fails when the generated code is stale.
- **The public API is tracked.** A new public member needs XML documentation and a line in
  `src/TradeSmart/PublicAPI.Unshipped.txt`, or the build fails.
- **Documentation is tested.** Every fenced `csharp` block in `README.md` and `docs/` must compile
  (`DocsCompileTests`); a block that cannot (a WinForms form, a third-party logging library) is marked
  `<!-- no-compile -->` on the line before it, and the number of such blocks is pinned in the test.
  `README.md` is the NuGet page: absolute links only. Every example in `examples/` is a project of
  `TradeSmart.slnx`, built by the build. Examples that place orders are marked for a test account, are
  a dry run without `--place`, carry a `Tag`, and use a LIMIT price far from the market; never
  MARKET.
- No other broker's name in any file, and nothing shaped like a token (`PublicTextTests`).
- One runtime dependency, `Microsoft.Extensions.Logging.Abstractions` (a test fails on any other).

## Pull requests

- Keep changes focused and explain the reason for them.
- Add or update tests, the docs and `CHANGELOG.md`.

Report security issues privately as described in
[SECURITY.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/SECURITY.md).

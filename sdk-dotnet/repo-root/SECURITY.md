# Security policy

## Reporting a vulnerability

Please report security problems privately. Do not open a public issue or pull request.

- Use GitHub private vulnerability reporting: open the **Security** tab of
  [trade-smart/TradeSmart-DotNet-SDK](https://github.com/trade-smart/TradeSmart-DotNet-SDK) and choose
  **Report a vulnerability**.
- Or email TradeSmart at `support@tradesmartonline.in`.

Never send credentials by any channel.

We will acknowledge your report, investigate, and coordinate a fix and disclosure with you.

## Supported versions

| Version | Supported |
| ------- | --------- |
| 2.x     | Yes       |

## Verifying a release

Each release is built and published by this repository's release workflow, which attests the build
provenance of what it publishes and attaches those files to the GitHub Release: both packages and the
symbols package, the assemblies inside them, and a CycloneDX SBOM of each package (`*.cdx.json`, the
runtime dependencies). Check a file with the [GitHub CLI](https://cli.github.com/);
`--signer-workflow` makes sure the release workflow itself attested it, not another workflow:

```bash
gh attestation verify TradeSmart.2.2.0.nupkg --repo trade-smart/TradeSmart-DotNet-SDK --signer-workflow trade-smart/TradeSmart-DotNet-SDK/.github/workflows/dotnet-release.yml
```

nuget.org adds its own repository signature to every package it serves, which changes the package's
bytes but not the assemblies inside it. For a package downloaded from nuget.org, verify the assembly:

```bash
unzip -p tradesmart.2.2.0.nupkg lib/net10.0/TradeSmart.dll > TradeSmart.dll
gh attestation verify TradeSmart.dll --repo trade-smart/TradeSmart-DotNet-SDK --signer-workflow trade-smart/TradeSmart-DotNet-SDK/.github/workflows/dotnet-release.yml
```

(The login command: `tools/net10.0/any/TradeSmart.Tool.dll` of the `TradeSmart.Tool` package.)

### How the release workflow is split

The jobs run in this order, each only after the ones before it pass:

1. `tag` and the `verify` jobs check the tag against the project version and run the tests.
2. `build` restores the locked packages, packs both packages, writes the SBOMs, checks the packages
   and collects the files above. It runs all the build code (package build targets, the SBOM tool)
   and holds no credential: it can read the repository and nothing else. It passes the files on as a
   workflow artifact, with their SHA-256 list as a job output.
3. `publish` waits for a maintainer's approval. It is the only job that can request the GitHub OIDC
   token that nuget.org Trusted Publishing exchanges for a short-lived push key, and it runs no build
   code: no checkout, no restore, no build, no third-party tool. It checks that the artifact holds
   exactly the expected files with the SHA-256 values `build` listed, attests those files, and pushes
   the two packages.
4. `release-assets` attaches the attested files to the GitHub Release. It is the only job that can
   write to the repository, and it builds nothing.

A re-run of `publish` or `release-assets` on its own reuses the files `build` made, so the
attested, pushed and attached bytes stay the same. A re-run of `build` packs again. If a package
version is already on nuget.org from an earlier attempt, `publish` fails and nothing is attached
automatically, so files that may differ from the pushed ones never reach the Release.

## What not to include

Never send real credentials in a report, issue, or log excerpt. This includes access tokens, secret
keys, app keys, checksums, auth codes, and passwords. Redact them and describe the problem with
synthetic values instead.

## If your App Key or Secret Key leaks

You can replace them yourself, straight away:

1. Remove the app on the API Dashboard (<https://web.tradesmartonline.in/api>).
2. Create a new one. It gets a new App ID (App Key) and Secret Key.
3. Update your environment variables with the new keys.
4. Log in again.

Contact `support@tradesmartonline.in` if you need help. More on the API Dashboard:
[API access and login](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/docs/api-access.md).

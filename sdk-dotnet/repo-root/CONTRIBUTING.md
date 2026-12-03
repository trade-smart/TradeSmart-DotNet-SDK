# Contributing

Thanks for helping improve the TradeSmart SDK for .NET. The SDK lives in `sdk-dotnet/`; its
contributing guide has the setup, test and style instructions:
[sdk-dotnet/CONTRIBUTING.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/CONTRIBUTING.md).
Everything runs in Docker.

The behaviour contract, conformance vectors and test fixtures live at the root in
[`specifications/`](https://github.com/trade-smart/TradeSmart-DotNet-SDK/tree/main/specifications).
SDKs for other languages use the same contract, so keep it free of language-specific code.

## Pull requests

- Keep changes focused and explain the reason for them.
- Add or update tests, and update the docs and the CHANGELOG.
- Make sure the CI checks pass.
- No Developer Certificate of Origin sign-off is required.

## Never commit credentials

Do not commit tokens, secret keys, app keys, checksums, auth codes, or `.env` files. Tests and fixtures
must use synthetic values only. Report security issues privately as described in
[SECURITY.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/SECURITY.md).

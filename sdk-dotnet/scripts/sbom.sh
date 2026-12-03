#!/bin/sh
# Writes the CycloneDX SBOM (JSON) of each package beside it:
#   src/TradeSmart/bin/Release/TradeSmart.<version>.cdx.json            the library and its runtime dependencies
#   src/TradeSmart.Tool/bin/Release/TradeSmart.Tool.<version>.cdx.json  the tool, the library it carries and their
#                                                                       runtime dependencies
# Build-only packages (the public-API analyzers, the trimming tasks) are left out. The CycloneDX tool is pinned in
# dotnet-tools.json. It reads the restored projects (it restores nothing itself) and looks each package up on nuget.org
# (licence, hashes), so it needs a network: run it in `deps` (the only compose service with one) or on a CI runner,
# after the restore:
#   docker compose run --rm deps sh scripts/sbom.sh
# scripts/package-check.sh checks both files (--release requires them); the release workflow attests them and attaches
# them to the GitHub Release (scripts/release-assets.sh).
set -eu

VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -n 1)
if [ -z "$VERSION" ]; then
  echo "sbom: no <Version> in Directory.Build.props (run from sdk-dotnet/)" >&2
  exit 1
fi

dotnet tool restore
dotnet tool run dotnet-CycloneDX src/TradeSmart/TradeSmart.csproj --output src/TradeSmart/bin/Release --filename "TradeSmart.$VERSION.cdx.json" --output-format Json --exclude-dev --disable-package-restore --no-serial-number --set-name TradeSmart --set-version "$VERSION" --set-type Library --set-nuget-purl
dotnet tool run dotnet-CycloneDX src/TradeSmart.Tool/TradeSmart.Tool.csproj --output src/TradeSmart.Tool/bin/Release --filename "TradeSmart.Tool.$VERSION.cdx.json" --output-format Json --exclude-dev --disable-package-restore --no-serial-number --recursive --include-project-references --set-nuget-purl --set-name TradeSmart.Tool --set-version "$VERSION" --set-type Application
echo "sbom: src/TradeSmart/bin/Release/TradeSmart.$VERSION.cdx.json and src/TradeSmart.Tool/bin/Release/TradeSmart.Tool.$VERSION.cdx.json"

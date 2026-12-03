#!/bin/sh
# Collects the files the release attests, pushes and attaches to the GitHub Release into bin/release/ (build output:
# git-ignored, never exported):
#   TradeSmart.<version>.nupkg, TradeSmart.<version>.snupkg, TradeSmart.Tool.<version>.nupkg
#       both packages and the library's symbols, exactly as packed: the release pushes these bytes. nuget.org adds its
#       repository signature to every .nupkg it serves, so a package downloaded from nuget.org no longer has these bytes.
#   TradeSmart.dll, TradeSmart.Tool.dll
#       the assemblies inside them (lib/net10.0/ and the tool folder; the tool's copy of TradeSmart.dll is the same file,
#       which scripts/package-check.sh checks). Repository signing leaves them unchanged, so the assembly of a package
#       downloaded from nuget.org verifies against its attestation.
#   TradeSmart.<version>.cdx.json, TradeSmart.Tool.<version>.cdx.json
#       the CycloneDX SBOMs (scripts/sbom.sh).
# Run after `dotnet pack`, scripts/sbom.sh and scripts/package-check.sh:
#   docker compose run --rm dev sh scripts/release-assets.sh
# The zip files are read with Perl's core IO::Uncompress::Unzip (the .NET SDK image has no unzip).
set -eu

VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -n 1)
if [ -z "$VERSION" ]; then
  echo "release-assets: no <Version> in Directory.Build.props (run from sdk-dotnet/)" >&2
  exit 1
fi
LIB=src/TradeSmart/bin/Release
TOOL=src/TradeSmart.Tool/bin/Release
OUT=bin/release

# extract <zip> <entry>: the entry's bytes on standard output.
extract() {
  perl -MIO::Uncompress::Unzip=unzip -e 'unzip($ARGV[0] => "-", Name => $ARGV[1]) or die "no $ARGV[1] in $ARGV[0]\n"' "$1" "$2"
}

rm -rf "$OUT"
mkdir -p "$OUT"
for file in "$LIB/TradeSmart.$VERSION.nupkg" "$LIB/TradeSmart.$VERSION.snupkg" "$TOOL/TradeSmart.Tool.$VERSION.nupkg" \
  "$LIB/TradeSmart.$VERSION.cdx.json" "$TOOL/TradeSmart.Tool.$VERSION.cdx.json"; do
  if [ ! -f "$file" ]; then
    echo "release-assets: no $file (pack, then scripts/sbom.sh, first)" >&2
    exit 1
  fi
  cp "$file" "$OUT/"
done
extract "$LIB/TradeSmart.$VERSION.nupkg" lib/net10.0/TradeSmart.dll > "$OUT/TradeSmart.dll"
extract "$TOOL/TradeSmart.Tool.$VERSION.nupkg" tools/net10.0/any/TradeSmart.Tool.dll > "$OUT/TradeSmart.Tool.dll"

count=$(ls "$OUT" | grep -c .)
if [ "$count" -ne 7 ]; then
  echo "release-assets: expected 7 files in $OUT/, found $count" >&2
  exit 1
fi
echo "release-assets: $OUT/ (SHA-256):"
(cd "$OUT" && sha256sum -- *)

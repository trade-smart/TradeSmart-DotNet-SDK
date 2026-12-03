#!/bin/sh
# Checks the packed TradeSmart and TradeSmart.Tool packages before they are published. TradeSmart: the .nupkg holds only
# the library, its XML documentation, the README, the icon and the licence files; the .nuspec has the package metadata
# and exactly one dependency group (net10.0) with only Microsoft.Extensions.Logging.Abstractions; the symbols package
# (.snupkg) exists and holds the PDB; package validation is on (EnablePackageValidation, run by `dotnet pack`, which
# fails on an error).
# The tool package (TradeSmart.Tool) declares the one command `tradesmart` (DotnetToolSettings.xml), the package type
# DotnetTool and no dependencies, its tool folder holds only the tool, TradeSmart.dll (the very bytes of the library
# package's) and that library's runtime closure, its runtimeconfig rolls forward to a newer major runtime (rollForward
# Major), and its nuget.org page has a README and the project URL of the tool project.
# The SBOMs (scripts/sbom.sh, CycloneDX JSON beside each package): each describes its package and version and lists
# exactly the runtime closure at the versions the project's packages.lock.json resolved (a skip when absent; --release
# requires them).
# The release text: the package README and repo-root/README.md must not say "(unreleased)" and the CHANGELOG's top entry
# must be this version, dated (a skip without --release: the word stays until the release commit).
#
# Both packages: the repository URL, the commit they were built from (the nuspec's repository commit) and SourceLink
# (every PDB maps the sources to raw.githubusercontent.com at that commit); the logging dependency is a floor (a
# minimum version, never an exact pin or a range) at the version Directory.Packages.props pins.
#
# Runs inside the dev container (no network) after packing:
#   docker compose run --rm dev dotnet pack -c Release --no-restore
#   docker compose run --rm dev sh scripts/package-check.sh
# Prints one line per check (ok / skip / FAIL) and exits non-zero on any failure. The commit and SourceLink need a git
# checkout the build can read (a clone of the public repository; a worktree's .git file points outside the container):
# without one they print "skip". With --release (the release workflow, dotnet-release.yml) they are required, and the
# commit must equal $GITHUB_SHA when that is set. An optional argument names another folder holding the packages
# (default src/TradeSmart/bin/Release), a second one the tool package's folder (default
# src/TradeSmart.Tool/bin/Release). The zip files are read with Perl's core IO::Uncompress::Unzip (the .NET SDK image
# has no unzip).
set -u

RELEASE=0
if [ "${1:-}" = "--release" ]; then
  RELEASE=1
  shift
fi

FOLDER=${1:-src/TradeSmart/bin/Release}
PROJECT=src/TradeSmart/TradeSmart.csproj
LIBRARY=src/TradeSmart/bin/Release/net10.0/TradeSmart.dll
failures=0

ok() { echo "ok:   $*"; }
skip() { echo "skip: $*"; }
fail() {
  echo "FAIL: $*"
  failures=$((failures + 1))
}

# The version every project builds (Directory.Build.props).
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -n 1)
if [ -z "$VERSION" ]; then
  echo "FAIL: no <Version> in Directory.Build.props (run from sdk-dotnet/)"
  exit 1
fi

NUPKG=$FOLDER/TradeSmart.$VERSION.nupkg
SNUPKG=$FOLDER/TradeSmart.$VERSION.snupkg

work=$(mktemp -d) || exit 2
trap 'rm -rf "$work"' EXIT

# entries <zip>: the zip's entry names, one per line.
entries() {
  perl -MIO::Uncompress::Unzip -e '
    my $zip = IO::Uncompress::Unzip->new($ARGV[0]) or die "not a zip: $ARGV[0]\n";
    my $status;
    for ($status = 1; $status > 0; $status = $zip->nextStream) { print $zip->getHeaderInfo->{Name}, "\n"; }
    exit($status < 0 ? 1 : 0);
  ' "$1"
}

# extract <zip> <entry>: the entry's bytes on standard output.
extract() {
  perl -MIO::Uncompress::Unzip=unzip -e 'unzip($ARGV[0] => "-", Name => $ARGV[1]) or die "no $ARGV[1] in $ARGV[0]\n"' "$1" "$2"
}

# --- the package files

count=$(ls "$FOLDER"/TradeSmart.*.nupkg 2>/dev/null | grep -c .)
if [ ! -f "$NUPKG" ]; then
  echo "FAIL: no $NUPKG (run dotnet pack -c Release --no-restore first)"
  exit 1
fi
if [ "$count" -eq 1 ]; then
  ok "one package: $NUPKG"
else
  fail "expected one TradeSmart .nupkg in $FOLDER/, found $count (an old version left behind?)"
fi
if [ -f "$LIBRARY" ] && [ "$NUPKG" -ot "$LIBRARY" ]; then
  fail "$NUPKG is older than $LIBRARY: a stale package; pack again"
else
  ok "the package is not older than the built library"
fi

# --- the .nupkg contents

if ! entries "$NUPKG" > "$work/entries"; then
  echo "FAIL: $NUPKG is not a readable zip"
  exit 1
fi
# The packaging parts every .nupkg has, then the content the package may hold.
grep -vxE '_rels/\.rels|\[Content_Types\]\.xml|package/services/metadata/core-properties/[^/]+\.psmdcp|TradeSmart\.nuspec' \
  "$work/entries" | sort > "$work/content"
printf '%s\n' LICENSE NOTICE README.md icon.png lib/net10.0/TradeSmart.dll lib/net10.0/TradeSmart.xml | sort > "$work/expected"
if cmp -s "$work/content" "$work/expected"; then
  ok "content: lib/net10.0/TradeSmart.dll and .xml, README.md, icon.png, LICENSE, NOTICE"
else
  fail "content differs from the expected list (< found, > expected):"
  diff "$work/content" "$work/expected" | grep '^[<>]' | sed 's/^/      /'
fi
if grep -qx 'TradeSmart.nuspec' "$work/entries"; then
  ok "TradeSmart.nuspec present"
else
  fail "TradeSmart.nuspec missing"
fi

# --- the .nuspec

extract "$NUPKG" TradeSmart.nuspec > "$work/nuspec" 2>/dev/null || fail "cannot read TradeSmart.nuspec"
has() {
  if grep -qF -- "$1" "$work/nuspec"; then ok "nuspec: $2"; else fail "nuspec: $2 (no $1)"; fi
}
has "<id>TradeSmart</id>" "id TradeSmart"
has "<version>$VERSION</version>" "version $VERSION"
has '<license type="expression">Apache-2.0</license>' "licence Apache-2.0"
has "<icon>icon.png</icon>" "icon"
has "<readme>README.md</readme>" "readme"
has '<repository type="git" url="https://github.com/trade-smart/TradeSmart-DotNet-SDK"' "repository"
# The project URL as the project file sets it (both XML-escaped the same way; the link itself lives in the project).
PROJECT_URL=$(sed -n 's:.*<PackageProjectUrl>\(.*\)</PackageProjectUrl>.*:\1:p' "$PROJECT" | head -n 1)
if [ -n "$PROJECT_URL" ]; then
  has "<projectUrl>$PROJECT_URL</projectUrl>" "project URL as in $PROJECT"
else
  fail "no <PackageProjectUrl> in $PROJECT"
fi

groups=$(grep -c '<group ' "$work/nuspec")
if [ "$groups" -eq 1 ] && grep -q '<group targetFramework="net10.0">' "$work/nuspec"; then
  ok "one dependency group, net10.0"
else
  fail "expected exactly one dependency group targetFramework=\"net10.0\", found $groups: $(grep '<group ' "$work/nuspec" | tr -s ' ' | tr '\n' ' ')"
fi
deps=$(sed -n 's:.*<dependency id="\([^"]*\)".*:\1:p' "$work/nuspec" | sort | tr '\n' ' ')
if [ "$deps" = "Microsoft.Extensions.Logging.Abstractions " ]; then
  ok "one dependency: Microsoft.Extensions.Logging.Abstractions"
else
  fail "dependencies are not exactly Microsoft.Extensions.Logging.Abstractions: $deps"
fi
# The floor: a plain version is NuGet's "this or newer"; [x], [x,y] or (x,y) would pin or cap what users may run.
PINNED_LOGGING=$(sed -n 's:.*<PackageVersion Include="Microsoft.Extensions.Logging.Abstractions" Version="\([^"]*\)".*:\1:p' \
  Directory.Packages.props | head -n 1)
LOGGING=$(sed -n 's:.*<dependency id="Microsoft.Extensions.Logging.Abstractions" version="\([^"]*\)".*:\1:p' "$work/nuspec" | head -n 1)
if [ -z "$PINNED_LOGGING" ]; then
  fail "no Microsoft.Extensions.Logging.Abstractions version in Directory.Packages.props"
elif [ "$LOGGING" = "$PINNED_LOGGING" ]; then
  ok "logging dependency floor: Microsoft.Extensions.Logging.Abstractions $LOGGING or newer (as Directory.Packages.props pins)"
else
  fail "logging dependency is \"$LOGGING\", not the floor $PINNED_LOGGING of Directory.Packages.props (a range, a pin or another version)"
fi
if grep -q '<frameworkAssemblies\|<frameworkReferences' "$work/nuspec"; then
  fail "the nuspec lists framework assemblies or references"
else
  ok "no framework assemblies or references"
fi

# --- the symbols package

if [ -f "$SNUPKG" ]; then
  ok "symbols package: $SNUPKG"
  if entries "$SNUPKG" | grep -qx 'lib/net10.0/TradeSmart.pdb'; then
    ok "symbols package holds lib/net10.0/TradeSmart.pdb"
  else
    fail "lib/net10.0/TradeSmart.pdb missing from $SNUPKG"
  fi
else
  fail "no $SNUPKG (IncludeSymbols with SymbolPackageFormat snupkg)"
fi

# --- package validation (runs inside dotnet pack; this SDK has no separate validate command)

if grep -q '<EnablePackageValidation>true</EnablePackageValidation>' "$PROJECT"; then
  ok "package validation on (EnablePackageValidation in $PROJECT, run by dotnet pack)"
else
  fail "EnablePackageValidation is not true in $PROJECT"
fi

# --- the tool package (TradeSmart.Tool: the login command, `dnx TradeSmart.Tool login`)

TOOL_FOLDER=${2:-src/TradeSmart.Tool/bin/Release}
TOOL_PROJECT=src/TradeSmart.Tool/TradeSmart.Tool.csproj
TOOL_NUPKG=$TOOL_FOLDER/TradeSmart.Tool.$VERSION.nupkg
TOOL_LIBRARY=src/TradeSmart.Tool/bin/Release/net10.0/TradeSmart.Tool.dll
TOOL_DIR=tools/net10.0/any

if [ ! -f "$TOOL_NUPKG" ]; then
  fail "no $TOOL_NUPKG (run dotnet pack -c Release --no-restore first)"
else
  ok "tool package: $TOOL_NUPKG"
  tool_count=$(ls "$TOOL_FOLDER"/TradeSmart.Tool.*.nupkg 2>/dev/null | grep -c .)
  if [ "$tool_count" -eq 1 ]; then
    ok "one tool package"
  else
    fail "expected one TradeSmart.Tool .nupkg in $TOOL_FOLDER/, found $tool_count (an old version left behind?)"
  fi
  if [ -f "$TOOL_LIBRARY" ] && [ "$TOOL_NUPKG" -ot "$TOOL_LIBRARY" ]; then
    fail "$TOOL_NUPKG is older than $TOOL_LIBRARY: a stale package; pack again"
  else
    ok "the tool package is not older than the built tool"
  fi
  if entries "$TOOL_NUPKG" > "$work/tool-entries"; then
    # The tool folder holds the tool, the library and the library's own runtime closure only: no other dependency.
    grep -vxE '_rels/\.rels|\[Content_Types\]\.xml|package/services/metadata/core-properties/[^/]+\.psmdcp|TradeSmart\.Tool\.nuspec' \
      "$work/tool-entries" | sort > "$work/tool-content"
    {
      printf '%s\n' LICENSE NOTICE README.md icon.png
      for name in DotnetToolSettings.xml TradeSmart.Tool.dll TradeSmart.Tool.pdb TradeSmart.Tool.xml \
        TradeSmart.Tool.deps.json TradeSmart.Tool.runtimeconfig.json TradeSmart.dll TradeSmart.pdb TradeSmart.xml \
        Microsoft.Extensions.Logging.Abstractions.dll Microsoft.Extensions.DependencyInjection.Abstractions.dll; do
        printf '%s\n' "$TOOL_DIR/$name"
      done
    } | sort > "$work/tool-expected"
    if cmp -s "$work/tool-content" "$work/tool-expected"; then
      ok "tool content: $TOOL_DIR/ holds the tool, TradeSmart.dll and its runtime closure only"
    else
      fail "tool content differs from the expected list (< found, > expected):"
      diff "$work/tool-content" "$work/tool-expected" | grep '^[<>]' | sed 's/^/      /'
    fi
    extract "$TOOL_NUPKG" "$TOOL_DIR/DotnetToolSettings.xml" > "$work/tool-settings" 2>/dev/null \
      || fail "cannot read $TOOL_DIR/DotnetToolSettings.xml"
    if grep -qF '<Command Name="tradesmart" EntryPoint="TradeSmart.Tool.dll" Runner="dotnet" />' "$work/tool-settings"; then
      ok "DotnetToolSettings.xml: command tradesmart, entry point TradeSmart.Tool.dll"
    else
      fail "DotnetToolSettings.xml does not declare the command tradesmart with entry point TradeSmart.Tool.dll"
    fi
    if [ "$(grep -c '<Command ' "$work/tool-settings")" -eq 1 ]; then
      ok "DotnetToolSettings.xml: one command"
    else
      fail "DotnetToolSettings.xml declares more than one command"
    fi
    # Roll forward to a newer major runtime: a machine with only .NET 11 (or later) still runs the net10.0 tool.
    extract "$TOOL_NUPKG" "$TOOL_DIR/TradeSmart.Tool.runtimeconfig.json" > "$work/tool-runtimeconfig" 2>/dev/null \
      || fail "cannot read $TOOL_DIR/TradeSmart.Tool.runtimeconfig.json"
    if grep -qE '"rollForward": *"Major"' "$work/tool-runtimeconfig"; then
      ok "TradeSmart.Tool.runtimeconfig.json: rollForward Major (runs on a newer major runtime)"
    else
      fail "TradeSmart.Tool.runtimeconfig.json has no \"rollForward\": \"Major\" (<RollForward>Major</RollForward> in the tool project)"
    fi
    extract "$TOOL_NUPKG" TradeSmart.Tool.nuspec > "$work/tool-nuspec" 2>/dev/null || fail "cannot read TradeSmart.Tool.nuspec"
    tool_has() {
      if grep -qF -- "$1" "$work/tool-nuspec"; then ok "tool nuspec: $2"; else fail "tool nuspec: $2 (no $1)"; fi
    }
    tool_has "<id>TradeSmart.Tool</id>" "id TradeSmart.Tool"
    tool_has "<version>$VERSION</version>" "version $VERSION"
    tool_has '<packageType name="DotnetTool" />' "package type DotnetTool"
    tool_has '<license type="expression">Apache-2.0</license>' "licence Apache-2.0"
    tool_has '<repository type="git" url="https://github.com/trade-smart/TradeSmart-DotNet-SDK"' "repository"
    # The tool's own nuget.org page: its README (what the commands do) and a project link to the login documentation.
    tool_has "<readme>README.md</readme>" "readme"
    TOOL_PROJECT_URL=$(sed -n 's:.*<PackageProjectUrl>\(.*\)</PackageProjectUrl>.*:\1:p' "$TOOL_PROJECT" | head -n 1)
    if [ -n "$TOOL_PROJECT_URL" ]; then
      tool_has "<projectUrl>$TOOL_PROJECT_URL</projectUrl>" "project URL as in $TOOL_PROJECT"
    else
      fail "no <PackageProjectUrl> in $TOOL_PROJECT"
    fi
    # The tool carries the library's own assembly (one build): the attestation of TradeSmart.dll covers both copies.
    if extract "$NUPKG" lib/net10.0/TradeSmart.dll > "$work/lib-dll" 2>/dev/null \
      && extract "$TOOL_NUPKG" "$TOOL_DIR/TradeSmart.dll" > "$work/tool-lib-dll" 2>/dev/null \
      && cmp -s "$work/lib-dll" "$work/tool-lib-dll"; then
      ok "the tool package's TradeSmart.dll is the library's (the same bytes as lib/net10.0/TradeSmart.dll)"
    else
      fail "the tool package's TradeSmart.dll is not the library's lib/net10.0/TradeSmart.dll (pack both from one build)"
    fi
    if grep -q '<dependency \|<group \|<frameworkAssemblies\|<frameworkReferences' "$work/tool-nuspec"; then
      fail "the tool nuspec lists dependencies: $(grep -o '<dependency id="[^"]*"' "$work/tool-nuspec" | tr '\n' ' ')"
    else
      ok "tool nuspec: no dependencies (everything it runs is inside the package)"
    fi
  else
    fail "$TOOL_NUPKG is not a readable zip"
  fi
fi

# --- the commit and SourceLink (both packages)

REPOSITORY=https://github.com/trade-smart/TradeSmart-DotNet-SDK
RAW=https://raw.githubusercontent.com/trade-smart/TradeSmart-DotNet-SDK

# missing <what>: a skip without a git checkout, a failure with --release.
missing() {
  if [ "$RELEASE" -eq 1 ]; then
    fail "$1 (required with --release: pack from a git checkout of $REPOSITORY)"
  else
    skip "$1 (no git checkout visible to the build; the release workflow checks it with --release)"
  fi
}

# commit_of <nuspec>: the repository commit the nuspec names (empty when none).
commit_of() { sed -n 's:.*<repository type="git" url="[^"]*" commit="\([^"]*\)".*:\1:p' "$1" | head -n 1; }

COMMIT=$(commit_of "$work/nuspec")
TOOL_COMMIT=""
if [ -f "$work/tool-nuspec" ]; then TOOL_COMMIT=$(commit_of "$work/tool-nuspec"); fi
if [ -z "$COMMIT" ] && [ -z "$TOOL_COMMIT" ]; then
  missing "repository commit in the nuspecs"
elif ! printf '%s' "$COMMIT" | grep -qxE '[0-9a-f]{40}'; then
  fail "TradeSmart nuspec: repository commit \"$COMMIT\" is not a full commit id"
elif [ "$TOOL_COMMIT" != "$COMMIT" ]; then
  fail "the two packages name different commits: TradeSmart $COMMIT, TradeSmart.Tool ${TOOL_COMMIT:-none}"
elif [ -n "${GITHUB_SHA:-}" ] && [ "$COMMIT" != "$GITHUB_SHA" ]; then
  fail "repository commit $COMMIT is not the commit this run builds (GITHUB_SHA $GITHUB_SHA)"
else
  ok "repository commit in both nuspecs: $COMMIT${GITHUB_SHA:+ (this run's commit)}"
fi

# SourceLink: the portable PDB holds the source map as JSON text, which names the raw URL at the commit.
sourcelink() {
  # sourcelink <zip> <entry> <label>
  if ! extract "$1" "$2" > "$work/pdb" 2>/dev/null; then
    fail "$3: cannot read $2"
  elif [ -z "$COMMIT" ]; then
    missing "$3: SourceLink"
  elif grep -qaF "$RAW/$COMMIT/" "$work/pdb"; then
    ok "$3: SourceLink to $RAW/$COMMIT/"
  else
    fail "$3: no SourceLink to $RAW/$COMMIT/ in $2"
  fi
}
if [ -f "$SNUPKG" ]; then
  sourcelink "$SNUPKG" lib/net10.0/TradeSmart.pdb "TradeSmart symbols package"
fi
if [ -f "$TOOL_NUPKG" ]; then
  sourcelink "$TOOL_NUPKG" "$TOOL_DIR/TradeSmart.Tool.pdb" "TradeSmart.Tool package"
  sourcelink "$TOOL_NUPKG" "$TOOL_DIR/TradeSmart.pdb" "TradeSmart.Tool package (library)"
fi

# --- the SBOMs (scripts/sbom.sh, beside each package; it needs nuget.org, so `deps` or a runner writes them)

# sbom_problems <sbom> <lock file> <package id> <version> <components>: what is wrong, one line each (nothing: right).
# The SBOM must be CycloneDX, describe <package id> <version>, list exactly <components> (sorted names, comma-separated)
# and give each the version the project's lock file resolved (the TradeSmart project reference: <version>).
sbom_problems() {
  perl -MJSON::PP -e '
    my ($sbom, $lock, $id, $version, $expected) = @ARGV;
    sub load { my $f = shift; open(my $h, "<", $f) or die "cannot read $f\n"; local $/; return JSON::PP->new->decode(<$h>); }
    my $bom = eval { load($sbom) } or do { print "not readable JSON\n"; exit 0 };
    my $locked = eval { load($lock) } or do { print "$lock is not readable JSON\n"; exit 0 };
    my $packages = $locked->{dependencies}{"net10.0"} // {};
    print "bomFormat is not \"CycloneDX\"\n" unless ($bom->{bomFormat} // "") eq "CycloneDX";
    my $c = $bom->{metadata}{component} // {};
    print "it does not describe $id $version (pkg:nuget/$id\@$version)\n"
      unless ($c->{name} // "") eq $id && ($c->{version} // "") eq $version
        && ($c->{purl} // "") eq "pkg:nuget/$id\@$version";
    my @components = @{ $bom->{components} // [] };
    my $found = join(",", sort map { $_->{name} // "" } @components);
    print "its components are \"$found\", not \"$expected\"\n" unless $found eq $expected;
    for my $p (@components) {
      my $want = ($p->{name} // "") eq "TradeSmart" ? $version : ($packages->{ $p->{name} // "" } // {})->{resolved};
      my $have = $p->{version} // "";
      print "component $p->{name} $have is not the version $lock resolved (", ($want // "none"), ")\n"
        unless defined $want && $have eq $want;
    }
  ' "$@"
}

# sbom_check <sbom> <lock file> <package id> <components>
sbom_check() {
  if [ ! -f "$1" ]; then
    if [ "$RELEASE" -eq 1 ]; then
      fail "no SBOM $1 (run scripts/sbom.sh; required with --release)"
    else
      skip "no SBOM $1 (docker compose run --rm deps sh scripts/sbom.sh writes it; --release requires it)"
    fi
    return
  fi
  problems=$(sbom_problems "$1" "$2" "$3" "$VERSION" "$4")
  if [ -z "$problems" ]; then
    ok "SBOM $1: CycloneDX, $3 $VERSION, components $4 at the versions $2 resolved"
  else
    fail "SBOM $1:"
    printf '%s\n' "$problems" | sed 's/^/      /'
  fi
}
# The library's runtime closure: the logging abstractions and what they depend on (as the tool folder holds them).
CLOSURE=Microsoft.Extensions.DependencyInjection.Abstractions,Microsoft.Extensions.Logging.Abstractions
sbom_check "$FOLDER/TradeSmart.$VERSION.cdx.json" src/TradeSmart/packages.lock.json TradeSmart "$CLOSURE"
sbom_check "$TOOL_FOLDER/TradeSmart.Tool.$VERSION.cdx.json" src/TradeSmart.Tool/packages.lock.json TradeSmart.Tool \
  "$CLOSURE,TradeSmart"

# --- the release text: "(unreleased)" must not ship (a version on nuget.org can never be replaced)

# unreleased <file> <label> <text found>: a failure with --release; a skip otherwise (it stays until the release commit).
unreleased() {
  if [ "$RELEASE" -eq 1 ]; then
    fail "$2 still says $3: remove it (and date the CHANGELOG entry) in the release commit"
  else
    skip "$2 still says $3 (allowed before the release commit; --release fails on it)"
  fi
}
extract "$NUPKG" README.md > "$work/readme" 2>/dev/null || fail "cannot read README.md in $NUPKG"
if grep -qiF '(unreleased)' "$work/readme"; then
  unreleased "$NUPKG" "the package README" '"(unreleased)"'
else
  ok "the package README does not say \"(unreleased)\""
fi
if [ ! -f repo-root/README.md ]; then
  fail "no repo-root/README.md (run from sdk-dotnet/)"
elif grep -qiF '(unreleased)' repo-root/README.md; then
  unreleased repo-root/README.md "repo-root/README.md (the repository's front page)" '"(unreleased)"'
else
  ok "repo-root/README.md does not say \"(unreleased)\""
fi
# The CHANGELOG's top entry: `## [$VERSION] — YYYY-MM-DD`, never "unreleased" or undated.
TOP_ENTRY=$(grep -m 1 '^## \[' CHANGELOG.md 2>/dev/null)
if [ -z "$TOP_ENTRY" ]; then
  fail "CHANGELOG.md has no '## [version]' entry"
elif ! printf '%s' "$TOP_ENTRY" | grep -qF "## [$VERSION]"; then
  fail "the CHANGELOG's top entry is not $VERSION: $TOP_ENTRY"
elif printf '%s' "$TOP_ENTRY" | grep -qi 'unreleased' || ! printf '%s' "$TOP_ENTRY" | grep -qE '[0-9]{4}-[0-9]{2}-[0-9]{2}'; then
  unreleased CHANGELOG.md "the CHANGELOG's top entry ($TOP_ENTRY)" "unreleased or no date"
else
  ok "the CHANGELOG's top entry is $VERSION, dated"
fi

if [ "$failures" -eq 0 ]; then
  echo "package check passed"
  exit 0
fi
echo "package check failed: $failures problem(s)"
exit 1

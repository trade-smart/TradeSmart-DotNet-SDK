#!/bin/sh
# Fails unless the .NET SDK that `dotnet` selects here is exactly the one global.json pins.
# Run from sdk-dotnet/, before any build: in each Docker service (docker compose run --rm dev sh
# scripts/sdk-version-check.sh) and on each CI runner after setup-dotnet, so every gate and the
# release pack use the same compiler and analyzers. global.json says "rollForward": "disable",
# so `dotnet` already refuses any other SDK; this check makes the version visible in the log and
# fails with a clear message if that setting or the Docker image ever drifts.
set -eu

expected=$(sed -n 's/^[[:space:]]*"version":[[:space:]]*"\([^"]*\)".*$/\1/p' global.json | head -n 1)
if [ -z "$expected" ]; then
  echo "::error::sdk-version-check: no SDK version in global.json ($(pwd))"
  exit 1
fi

if ! actual=$(dotnet --version); then
  printf '%s\n' "$actual"
  echo "::error::sdk-version-check: dotnet --version failed; is SDK $expected installed?"
  exit 1
fi
actual=$(printf '%s' "$actual" | tr -d '\r')

if [ "$actual" != "$expected" ]; then
  echo "::error::sdk-version-check: dotnet --version is $actual, but global.json pins $expected"
  exit 1
fi
echo "sdk-version-check: SDK $actual, as global.json pins"

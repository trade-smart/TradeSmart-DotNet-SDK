# Development image for the TradeSmart .NET SDK: the official .NET SDK image, plus the C toolchain Native AOT links with.
# compose.yaml mounts the repository over /repo at run time and keeps the NuGet packages in the
# `nuget` named volume, so nothing is installed on the host and code changes need no rebuild.
#
# Each base image is pinned by digest (the multi-platform index; the exact patch tag stays in the reference and the
# runtime it holds is in the comment), so a re-push of the same tag (an OS patch) never changes the build toolchain
# unnoticed; Dependabot's docker ecosystem proposes digest updates. The SDK build argument picks one stage: sdk10
# (the default, the `dev` service) or sdk11 (the `dotnet11` service). The `dotnet11` stage adds the pinned .NET 10 SDK
# (global.json) and its targeting pack to the .NET 11 image: the same net10.0 build as `dev`, run on the .NET 11
# runtime (DOTNET_ROLL_FORWARD=Major, set as an ENV of that stage below; the image holds no .NET 10 runtime).
ARG SDK=10

# mcr.microsoft.com/dotnet/sdk:10.0.404 (runtime 10.0.15)
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS sdk10
# mcr.microsoft.com/dotnet/sdk:11.0.100 (runtime 11.0.0)
FROM mcr.microsoft.com/dotnet/sdk:11.0.100@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112 AS sdk11

FROM sdk${SDK} AS dev
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    NUGET_PACKAGES=/nuget
# Native AOT (the AOT smoke test, tests/TradeSmart.AotSmoke): the ILCompiler package (restored by `deps` into the
# NuGet volume) links with the platform's C toolchain and zlib.
RUN apt-get update \
    && apt-get install -y --no-install-recommends clang zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*
# Tests read shared vectors from ../specifications, so the SDK lives one level below /repo.
WORKDIR /repo/sdk-dotnet
CMD ["dotnet", "test", "-c", "Release", "--no-restore"]

# Built with SDK=11 (the `dotnet11` service): the dev stage above on the sdk11 base, plus the .NET 10 SDK.
FROM dev AS dotnet11
COPY --from=sdk10 /usr/share/dotnet/sdk/10.0.404 /usr/share/dotnet/sdk/10.0.404
COPY --from=sdk10 /usr/share/dotnet/sdk-manifests/10.0.100 /usr/share/dotnet/sdk-manifests/10.0.100
COPY --from=sdk10 /usr/share/dotnet/packs/Microsoft.NETCore.App.Ref/10.0.15 /usr/share/dotnet/packs/Microsoft.NETCore.App.Ref/10.0.15
COPY --from=sdk10 /usr/share/dotnet/packs/Microsoft.NETCore.App.Host.linux-x64/10.0.15 /usr/share/dotnet/packs/Microsoft.NETCore.App.Host.linux-x64/10.0.15
# The SDK and the net10.0 test app both run on the .NET 11 runtime.
ENV DOTNET_ROLL_FORWARD=Major

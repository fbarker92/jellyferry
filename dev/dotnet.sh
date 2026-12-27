#!/bin/sh
# Runs the .NET 10 SDK in Docker, so nothing has to be installed on the host.
# Example: dev/dotnet.sh test
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
exec docker run --rm -v "$root:/repo" -v jellyferry-nuget:/root/.nuget/packages -w /repo \
  -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 mcr.microsoft.com/dotnet/sdk:10.0 dotnet "$@"

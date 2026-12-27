# Source this file: uses the pinned SDK in .tools and keeps all caches inside the project.
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"; WROOT="$(cygpath -w "$ROOT")"
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_ROOT="$WROOT\\.tools\\dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_HOME="$WROOT\\.tools\\home" NUGET_PACKAGES="$WROOT\\.tools\\nuget" MSBUILDDISABLENODEREUSE=0
export PATH="$ROOT/.tools/dotnet:$PATH"

#!/usr/bin/env bash
# Builds the REAL engine code + dev/src harness against the DLLs in bin/Release/net8.0 (offline)
# and runs it. Requires: dev/setup-dotnet.sh has been run, and bin/Release/net8.0 is populated.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/.." && pwd)"
BIN="$REPO/bin/Release/net8.0"
export DOTNET_ROOT="$HERE/.dotnet/usr/lib/dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_HOME="$HERE/.dotnet-home"

[ -x "$DOTNET_ROOT/dotnet" ] || { echo "Run dev/setup-dotnet.sh first."; exit 1; }
[ -f "$BIN/Mutagen.Bethesda.Skyrim.dll" ] || { echo "bin/Release/net8.0 not populated — build on Windows first."; exit 1; }

WORK="$(mktemp -d)"; mkdir -p "$WORK/src"
cp "$REPO/Engine/PatchBuilder.cs" "$REPO/Engine/RecordResolver.cs" \
   "$REPO/Engine/RecordTypeRegistry.cs" "$REPO/Engine/RecordDiffer.cs" "$WORK/src/"
cp "$HERE/src/Stubs.cs" "$HERE/src/EngineHarness.cs" "$WORK/src/"

{
  echo '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
  echo '  <OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
  echo '  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
  echo '  <RestoreSources></RestoreSources><AssemblyName>harness</AssemblyName></PropertyGroup>'
  echo '  <ItemGroup>'
  for f in "$BIN"/*.dll; do n=$(basename "$f" .dll); [ "$n" = "SkyrimPatcherMcp" ] && continue
    echo "    <Reference Include=\"$n\"><HintPath>$f</HintPath></Reference>"; done
  echo '  </ItemGroup></Project>'
} > "$WORK/harness.csproj"
echo '<?xml version="1.0"?><configuration><packageSources><clear /></packageSources></configuration>' > "$WORK/nuget.config"

( cd "$WORK" && dotnet build -c Release -v q -nologo )
OUT="$WORK/bin/Release/net8.0"; cp -f "$BIN"/*.dll "$OUT"/ 2>/dev/null || true
dotnet "$OUT/harness.dll"

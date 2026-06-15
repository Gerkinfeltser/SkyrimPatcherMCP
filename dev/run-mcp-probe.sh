#!/usr/bin/env bash
# Builds the FULL server (all *.cs) against bin/Release/net8.0 (offline) and drives it over stdio:
# initialize, then adapt_record WITHOUT and WITH a `fields` argument. Confirms argument binding and
# that ToolGuard returns a structured error (no opaque transport failure). MO2_ROOT points at a
# nonexistent path on purpose, so both calls fail fast at MO2 discovery inside the tool body.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/.." && pwd)"
BIN="$REPO/bin/Release/net8.0"
export DOTNET_ROOT="$HERE/.dotnet/usr/lib/dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_HOME="$HERE/.dotnet-home"
export MO2_ROOT="/tmp/spm-nonexistent"

WORK="$(mktemp -d)"
cp -r "$REPO/Engine" "$REPO/Tools" "$REPO/Mo2" "$WORK/"
cp "$REPO/Program.cs" "$REPO/GameGuard.cs" "$WORK/"
# CodePages v9 shim via module initializer (test-only; never shipped)
cat > "$WORK/_Shim.cs" <<'CS'
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
internal static class _Shim {
    [ModuleInitializer]
    internal static void Init() => AssemblyLoadContext.Default.Resolving += (c, n) => {
        if (n.Name != "System.Text.Encoding.CodePages") return null;
        var root = System.Environment.GetEnvironmentVariable("DOTNET_ROOT")!;
        var dll = System.IO.Directory.GetFiles(System.IO.Path.Combine(root, "shared", "Microsoft.NETCore.App"),
            "System.Text.Encoding.CodePages.dll", System.IO.SearchOption.AllDirectories)[0];
        return c.LoadFromAssemblyPath(dll);
    };
}
CS
{
  echo '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
  echo '  <OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
  echo '  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
  echo '  <RootNamespace>SkyrimPatcherMcp</RootNamespace><AssemblyName>spmfull</AssemblyName>'
  echo '  <RestoreSources></RestoreSources></PropertyGroup>'
  echo '  <ItemGroup>'
  for f in "$BIN"/*.dll; do n=$(basename "$f" .dll); [ "$n" = "SkyrimPatcherMcp" ] && continue
    echo "    <Reference Include=\"$n\"><HintPath>$f</HintPath></Reference>"; done
  echo '  </ItemGroup></Project>'
} > "$WORK/spmfull.csproj"
echo '<?xml version="1.0"?><configuration><packageSources><clear /></packageSources></configuration>' > "$WORK/nuget.config"

( cd "$WORK" && dotnet build -c Release -v q -nologo )
OUT="$WORK/bin/Release/net8.0"; cp -f "$BIN"/*.dll "$OUT"/ 2>/dev/null || true

printf '%s\n' \
'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}' \
'{"jsonrpc":"2.0","method":"notifications/initialized"}' \
'{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"adapt_record","arguments":{"patchName":"t.esp","recordType":"armor","sourceRecord":"000800:Master.esp","targetRecords":["000801:New.esp"]}}}' \
'{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"adapt_record","arguments":{"patchName":"t.esp","recordType":"armor","sourceRecord":"000800:Master.esp","targetRecords":["000801:New.esp"],"fields":["Keywords"]}}}' \
| timeout 30 dotnet "$OUT/spmfull.dll"

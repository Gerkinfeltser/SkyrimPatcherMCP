#!/usr/bin/env bash
# Downloads the .NET 8 SDK from the Ubuntu archive (reachable in-sandbox) and extracts it into
# dev/.dotnet WITHOUT root. NuGet is not needed/used. Idempotent.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEST="$HERE/.dotnet"
TMP="$(mktemp -d)"

if [ -x "$DEST/usr/lib/dotnet/dotnet" ]; then
  echo "SDK already present at $DEST"; exit 0
fi

echo "Resolving .NET 8 SDK dependency closure..."
PKGS=$(apt-cache depends --recurse --no-recommends --no-suggests --no-conflicts \
        --no-breaks --no-replaces --no-enhances dotnet-sdk-8.0 2>/dev/null \
        | grep -E '^[a-z]' | grep -iE 'dotnet|aspnet|netstandard' \
        | grep -v source-built | grep -v dbg | sort -u)

echo "Downloading: $PKGS"
( cd "$TMP" && apt-get download $PKGS )

echo "Extracting into $DEST ..."
mkdir -p "$DEST"
for d in "$TMP"/*.deb; do dpkg-deb -x "$d" "$DEST"; done
rm -rf "$TMP"

echo "Done. Use:"
echo "  export DOTNET_ROOT=$DEST/usr/lib/dotnet"
echo "  export PATH=\$DOTNET_ROOT:\$PATH"
"$DEST/usr/lib/dotnet/dotnet" --version

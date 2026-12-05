#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PKG_DIR="$ROOT/packages/fubon"
NUPKG="$PKG_DIR/FubonNeo.2.5.0.nupkg"
ZIP_URL="https://www.fbs.com.tw/TradeAPI_SDK/fubon_binary/FubonNeo.2.5.0.nupkg.zip"
ZIP_PATH="${TMPDIR:-/tmp}/FubonNeo.2.5.0.nupkg.zip"

mkdir -p "$PKG_DIR"

if [[ ! -f "$NUPKG" ]]; then
  echo "Downloading FubonNeo 2.5.0 from Fubon..."
  curl -fsSL -o "$ZIP_PATH" "$ZIP_URL"
  unzip -o -j "$ZIP_PATH" "FubonNeo.2.5.0.nupkg" -d "$PKG_DIR" || unzip -o "$ZIP_PATH" -d "$PKG_DIR"
  rm -f "$ZIP_PATH"
fi

if [[ ! -f "$ROOT/nuget.config" ]]; then
  cp "$ROOT/nuget.config.example" "$ROOT/nuget.config"
  echo "Created nuget.config from nuget.config.example"
fi

cd "$ROOT"
dotnet restore AlgoTrader.slnx
dotnet build src/AlgoTrader.Server/AlgoTrader.Server.csproj -v q

if [[ ! -f "$NUPKG" ]]; then
  echo "FubonNeo.2.5.0.nupkg is still missing." >&2
  exit 1
fi

echo ""
echo "Fubon SDK 2.5.0 installed at: $NUPKG"
echo "Start Server and check: curl http://127.0.0.1:5188/api/session/sdk"
echo "See docs/fubon-sdk-setup.md for login."
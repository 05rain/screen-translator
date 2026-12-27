#!/usr/bin/env bash
# Builds the Windows app and zips it to dist/ScreenTranslator-win-x64.zip.
# Works on Linux, macOS or Windows (Git Bash) with the .NET 8 SDK installed.
set -euo pipefail

cd "$(dirname "$0")/.."
OUT=dist/ScreenTranslator
rm -rf "$OUT" dist/ScreenTranslator-win-x64.zip
dotnet publish src/ScreenTranslator/ScreenTranslator.csproj -c Release -o "$OUT" -p:DebugType=none
rm -f "$OUT"/*.lib "$OUT"/*.pdb
cp README.md "$OUT/说明.md"
(cd dist && zip -qr9 ScreenTranslator-win-x64.zip ScreenTranslator)
cp dist/ScreenTranslator-win-x64.zip download/public/
ls -lh dist/ScreenTranslator-win-x64.zip

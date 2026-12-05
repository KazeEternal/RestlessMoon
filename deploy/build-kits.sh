#!/usr/bin/env bash
# RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
# SPDX-License-Identifier: AGPL-3.0-or-later
# See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).
#
# Builds the three deploy kits (Linux, Raspberry Pi, Windows) and SHA256SUMS.txt.
# Usage: deploy/build-kits.sh [version] [output-dir]
#   version     e.g. 0.1.0 (default: 0.0.0-dev)
#   output-dir  where the kits go (default: artifacts)
# Used by the GitHub release workflow; also works locally (Linux, macOS, Git Bash on Windows).
set -euo pipefail

VERSION="${1:-0.0.0-dev}"
OUT="$(mkdir -p "${2:-artifacts}" && cd "${2:-artifacts}" && pwd)"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
PROJ="$ROOT/src/RestlessMoon.Server/RestlessMoon.Server.csproj"

echo "Building RestlessMoon $VERSION into $OUT"
dotnet publish "$PROJ" -c Release -o "$WORK/out-any" -p:Version="$VERSION" -p:DebugType=none -nologo
dotnet publish "$PROJ" -c Release -r win-x64 --self-contained false -o "$WORK/out-win" -p:Version="$VERSION" -p:DebugType=none -nologo

# stage <publish dir> <kit dir>: the app files a server needs, plus the license and notices.
stage() {
  mkdir -p "$2/app"
  (cd "$1" && cp -r BouncyCastle.Cryptography.dll RestlessMoon.*.dll RestlessMoon.Server.deps.json \
      RestlessMoon.Server.runtimeconfig.json RestlessMoon.Server.staticwebassets.endpoints.json \
      appsettings.json wwwroot LICENSE NOTICE.md THIRD_PARTY_NOTICES.md "$2/app/")
  cp "$1"/RestlessMoon.Server.exe "$2/app/" 2>/dev/null || true
  cp "$ROOT/LICENSE" "$ROOT/NOTICE.md" "$ROOT/THIRD_PARTY_NOTICES.md" "$2/"
}

stage "$WORK/out-any" "$WORK/lin/restlessmoon"
cp "$ROOT"/deploy/linux/* "$WORK/lin/restlessmoon/"
chmod +x "$WORK/lin/restlessmoon/install.sh"
tar -C "$WORK/lin" -czf "$OUT/restlessmoon-linux.tar.gz" restlessmoon
cp "$OUT/restlessmoon-linux.tar.gz" "$OUT/restlessmoon-raspberrypi.tar.gz"

stage "$WORK/out-win" "$WORK/win/RestlessMoon"
cp "$ROOT"/deploy/windows/* "$WORK/win/RestlessMoon/"
rm -f "$OUT/restlessmoon-windows.zip"
if command -v zip >/dev/null; then
  (cd "$WORK/win" && zip -qr "$OUT/restlessmoon-windows.zip" RestlessMoon)
else
  powershell.exe -NoProfile -Command "Compress-Archive -Path '$(cygpath -w "$WORK/win/RestlessMoon")' -DestinationPath '$(cygpath -w "$OUT/restlessmoon-windows.zip")'"
fi

(cd "$OUT" && sha256sum restlessmoon-linux.tar.gz restlessmoon-raspberrypi.tar.gz restlessmoon-windows.zip > SHA256SUMS.txt)
cat "$OUT/SHA256SUMS.txt"

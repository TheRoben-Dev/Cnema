#!/usr/bin/env bash
# Packages an exported build into the release files the in-app updater expects:
#   SavefilePocket-linux-x86_64.tar.gz (one folder, SavefilePocket/) and SHA256SUMS.
#   tools/release/package.sh <export dir with SavefilePocket.x86_64 and savefile-pocket> <version> <out dir>
set -euo pipefail
BUILD=$(realpath "$1"); VERSION="$2"; OUT=$(realpath -m "$3")
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
WORK=$(mktemp -d); trap 'rm -rf "$WORK"' EXIT
APP="$WORK/SavefilePocket"
mkdir -p "$APP" "$OUT"
cp -a "$BUILD"/. "$APP/"
cp -a "$ROOT/data/steam-art" "$APP/steam-art"
cp "$ROOT/tools/release/install.sh" "$APP/install.sh"
# Desktop integration, laid out like /usr/share so a package can copy share/ as it is:
# the desktop entry, icons and AppStream metadata (install.sh uses the same files).
L="$ROOT/data/linux"; ID=dev.theroben.savefile-pocket
install -Dm644 "$L/$ID.desktop" "$APP/share/applications/$ID.desktop"
install -Dm644 "$L/$ID.svg" "$APP/share/icons/hicolor/scalable/apps/$ID.svg"
install -Dm644 "$L/$ID.png" "$APP/share/icons/hicolor/256x256/apps/$ID.png"
install -Dm644 "$L/$ID.metainfo.xml" "$APP/share/metainfo/$ID.metainfo.xml"
cp "$ROOT/LICENSE" "$APP/LICENSE" 2>/dev/null || true
printf 'SavefilePocket %s (Linux x86_64)\n\nRun ./install.sh to install for this user, or start SavefilePocket.x86_64 from here.\nhttps://github.com/TheRoben-Dev/Cnema\n' "$VERSION" > "$APP/README.txt"
test -x "$APP/SavefilePocket.x86_64" && test -x "$APP/savefile-pocket"
test -f "$APP/share/applications/$ID.desktop" && test -f "$APP/share/metainfo/$ID.metainfo.xml"
tar -C "$WORK" -czf "$OUT/SavefilePocket-linux-x86_64.tar.gz" SavefilePocket
(cd "$OUT" && sha256sum SavefilePocket-linux-x86_64.tar.gz > SHA256SUMS)
cat "$OUT/SHA256SUMS"

#!/usr/bin/env bash
# Packages a build into the release files the installer and the in-app updater expect:
#   SavefilePocket-linux-x86_64.tar.gz (one folder, SavefilePocket/) and SHA256SUMS.
#
#   tools/release/package.sh <app dir> <version> <out dir>
#
# <app dir> holds the exported gallery (SavefilePocket.x86_64 and its data_* folder), the
# savefile-pocket program, lib/ (libmpv) and tools/ (gpu-screen-recorder, gsr-kms-server, ffmpeg).
set -euo pipefail
BUILD=$(realpath "$1"); VERSION="$2"; OUT=$(realpath -m "$3")
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
WORK=$(mktemp -d); trap 'rm -rf "$WORK"' EXIT
APP="$WORK/SavefilePocket"
mkdir -p "$APP" "$OUT"
cp -a "$BUILD"/. "$APP/"
cp -a "$ROOT/data/steam-art" "$APP/steam-art"
cp -a "$ROOT/sounds" "$APP/sounds"
cp "$ROOT/tools/release/install.sh" "$ROOT/tools/release/uninstall.sh" "$APP/"
chmod +x "$APP/install.sh" "$APP/uninstall.sh"
# Desktop integration, laid out like /usr/share: the desktop entry, icons and AppStream metadata.
L="$ROOT/data/linux"; ID=dev.theroben.savefile-pocket
install -Dm644 "$L/$ID.desktop" "$APP/share/applications/$ID.desktop"
install -Dm644 "$L/$ID.svg" "$APP/share/icons/hicolor/scalable/apps/$ID.svg"
install -Dm644 "$L/$ID.png" "$APP/share/icons/hicolor/256x256/apps/$ID.png"
install -Dm644 "$L/$ID.metainfo.xml" "$APP/share/metainfo/$ID.metainfo.xml"
# Licences: ours, and those of the separate programs and the library shipped alongside.
mkdir -p "$APP/licenses"
cp "$ROOT/../LICENSE" "$APP/licenses/LICENSE.txt"
cp "$ROOT/tools/capture/NOTICE.txt" "$APP/licenses/capture-NOTICE.txt"
cp "$ROOT/tools/capture/COPYING.GPLv3" "$APP/licenses/COPYING.GPLv3"
cp "$ROOT/tools/libmpv/NOTICE.txt" "$APP/licenses/libmpv-NOTICE.txt"
cp "$ROOT/src/Pocket.App/Assets/Fonts/Nunito-OFL.txt" "$APP/licenses/Nunito-OFL.txt"
cp "$ROOT/CHANGELOG.md" "$APP/CHANGELOG.md"
cat > "$APP/README.txt" <<TXT
Savefile Pocket $VERSION (Linux x86_64)

Install:    ./install.sh        (in Desktop Mode: open this folder in a terminal, or double-click install.sh and choose "Run in Konsole")
Uninstall:  ./uninstall.sh      (your clips, screenshots and settings stay)

After installing, find Savefile Pocket in your Steam library under Non-Steam, or in the app menu.
Updates arrive in the app itself.

https://github.com/TheRoben-Dev/Cnema
TXT
for f in SavefilePocket.x86_64 savefile-pocket tools/gpu-screen-recorder tools/gsr-kms-server tools/ffmpeg; do
  test -x "$APP/$f" || { echo "missing from the build: $f" >&2; exit 1; }
done
test -f "$APP/lib/libmpv.so.2" || { echo "missing from the build: lib/libmpv.so.2" >&2; exit 1; }
tar -C "$WORK" -czf "$OUT/SavefilePocket-linux-x86_64.tar.gz" SavefilePocket
(cd "$OUT" && sha256sum SavefilePocket-linux-x86_64.tar.gz > SHA256SUMS)
cat "$OUT/SHA256SUMS"
ls -la "$OUT/SavefilePocket-linux-x86_64.tar.gz"

#!/usr/bin/env bash
# Puts the Windows release folder together and zips it the way the in-app updater expects:
#   SavefilePocket-windows-x86_64.zip (one folder, SavefilePocket/), added to SHA256SUMS in <out dir>.
# The unpacked folder stays in <out dir>/../windows/SavefilePocket for the installer (windows/pocket.iss).
#
#   tools/release/package-windows.sh <export dir> <version> <out dir>
#
# <export dir> holds SavefilePocket.exe with its data_* folder, libmpv-2.dll and tools/ffmpeg.exe.
set -euo pipefail
BUILD=$(realpath "$1"); VERSION="$2"; OUT=$(realpath -m "$3")
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
STAGE="$OUT/../windows"
APP="$STAGE/SavefilePocket"
rm -rf "$APP"
mkdir -p "$APP" "$OUT"
cp -a "$BUILD"/. "$APP/"
cp -a "$ROOT/data/steam-art" "$APP/steam-art"
cp -a "$ROOT/sounds" "$APP/sounds"
mkdir -p "$APP/licenses"
cp "$ROOT/../LICENSE" "$APP/licenses/LICENSE.txt"
cp "$ROOT/tools/capture/COPYING.GPLv3" "$APP/licenses/COPYING.GPLv3"
cp "$ROOT/tools/libmpv/NOTICE.txt" "$APP/licenses/libmpv-NOTICE.txt"
cp "$ROOT/src/Pocket.App/Assets/Fonts/Nunito-OFL.txt" "$APP/licenses/Nunito-OFL.txt"
cp "$ROOT/CHANGELOG.md" "$APP/CHANGELOG.md"
cat > "$APP/licenses/ffmpeg-NOTICE.txt" <<'TXT'
tools/ffmpeg.exe is a separate program from the FFmpeg project (https://ffmpeg.org), licensed under the
GNU GPL version 3 or later (COPYING.GPLv3). It is an unmodified static build from
https://github.com/eugeneware/ffmpeg-static (release b6.1.1). You may replace it with any other build.
TXT
cat > "$APP/README.txt" <<TXT
Savefile Pocket $VERSION (Windows x86_64)

Start SavefilePocket.exe. The folder can stay wherever you put it; updates arrive in the app itself.
Clips are recorded by Savefile, the desktop app (0.58.0 or newer):
https://github.com/TheRoben-Dev/Cnema-releases/releases/latest
Without it, Savefile Pocket is a gallery for the clips and screenshots you already have.

https://github.com/TheRoben-Dev/Cnema
TXT
sed -i 's/$/\r/' "$APP/README.txt" "$APP/licenses/ffmpeg-NOTICE.txt"
for f in SavefilePocket.exe libmpv-2.dll tools/ffmpeg.exe; do
  test -f "$APP/$f" || { echo "missing from the build: $f" >&2; exit 1; }
done
ls -d "$APP"/data_* >/dev/null
ZIP="$OUT/SavefilePocket-windows-x86_64.zip"
rm -f "$ZIP"
(cd "$STAGE" && zip -qr -9 "$ZIP" SavefilePocket)
(cd "$OUT" && sha256sum SavefilePocket-windows-x86_64.zip >> SHA256SUMS)
cat "$OUT/SHA256SUMS"
ls -la "$ZIP"

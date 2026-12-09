#!/usr/bin/env bash
# UI smoke test: a fake $HOME with a made-up library (generated clips and screenshots), then drives
# the gallery with scripted controller and keyboard input (--smoke) under Xvfb and saves a
# screenshot per step. Clips play through libmpv, thumbnails and trims go through ffmpeg, so the
# whole gallery is exercised end to end. Nothing here touches the clipping service.
#
#   tools/smoke/run-ui-smoke.sh <godot-mono-editor | exported SavefilePocket.x86_64> <out-dir>
#
# SMOKE_DRIVER=opengl3 to test the GLX path instead of EGL (opengl3_es, the default on Linux).
# SMOKE_LIBMPV=lib/libmpv.so.2 to require that libmpv was loaded from a path ending that way.
# SMOKE_ONLY=<prefix> to run only the steps whose names start with it.
# SMOKE_FFMPEG=<ffmpeg> to generate the sample library with (default: ffmpeg on PATH).
set -euo pipefail
GODOT=$(realpath "$1")
OUT=$(realpath -m "$2")
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# The made-up library needs a full ffmpeg (lavfi sources); the bundled one is a small build.
FFMPEG=${SMOKE_FFMPEG:-ffmpeg}

# Every XDG dir inside the fake home: CI runners set XDG_CONFIG_HOME.
export HOME="$WORK/home" XDG_RUNTIME_DIR="$WORK/run"
export XDG_CONFIG_HOME="$HOME/.config" XDG_DATA_HOME="$HOME/.local/share" XDG_CACHE_HOME="$HOME/.cache"
unset XDG_VIDEOS_DIR XDG_PICTURES_DIR
mkdir -p "$HOME" "$XDG_RUNTIME_DIR" "$OUT"
chmod 700 "$XDG_RUNTIME_DIR"

# The library: a few games, clips of different lengths and looks, some screenshots.
clip() {  # game, name, seconds, source filter, tone
  mkdir -p "$HOME/Videos/Savefile/$1"
  "$FFMPEG" -v error -f lavfi -i "$4,format=yuv420p" -f lavfi -i "sine=frequency=$5:sample_rate=48000" \
    -t "$3" -c:v mpeg4 -q:v 5 -g 30 -c:a aac -b:a 96k -movflags +faststart "$HOME/Videos/Savefile/$1/$2.mp4"
}
shot() {  # game, name, source filter
  mkdir -p "$HOME/Pictures/Savefile/$1"
  "$FFMPEG" -v error -f lavfi -i "$3" -frames:v 1 "$HOME/Pictures/Savefile/$1/$2.png"
}
clip "Hades II"        "Hades II 2026-12-06 21-14-03"        12 "testsrc2=size=1280x800:rate=30" 330
clip "Hades II"        "Hades II 2026-12-07 19-02-44"         8 "mandelbrot=size=1280x800:rate=30" 440
clip "Balatro"         "Balatro 2026-12-05 23-40-10"         10 "life=size=320x200:rate=30:mold=10:ratio=0.3:death_color=#2b2440:life_color=#8e6bff,scale=1280:800:flags=neighbor" 262
clip "Balatro"         "Balatro 2026-12-07 22-11-59"          6 "smptehdbars=size=1280x720:rate=30" 392
clip "Vampire Survivors" "Vampire Survivors 2026-12-01 18-30-00" 15 "cellauto=size=1280x800:rate=30:rule=110" 294
clip "Stardew Valley"  "Stardew Valley 2026-11-28 20-05-31"   9 "gradients=size=1280x800:rate=30:speed=0.02" 349
clip "Stardew Valley"  "Stardew Valley 2026-12-08 09-12-00"  20 "testsrc=size=1280x800:rate=30" 523
clip "Hollow Knight"   "Hollow Knight 2026-12-03 16-45-21"    7 "rgbtestsrc=size=1280x800:rate=30" 196
clip "Hollow Knight"   "Hollow Knight 2026-12-04 17-01-09"   11 "mandelbrot=size=1280x800:rate=30:start_scale=1.2" 587
shot "Hades II"        "Hades II 2026-12-07 19-05-12"        "mandelbrot=size=1280x800:start_scale=0.4"
shot "Balatro"         "Balatro 2026-12-05 23-44-00"         "smptehdbars=size=1280x800"
shot "Stardew Valley"  "Stardew Valley 2026-12-08 09-20-41"  "testsrc2=size=1280x800"
# Covers as Steam keeps them: one game by its remembered app id, one found by its name.
cover() {  # <app id> <picture source>
  mkdir -p "$HOME/.local/share/Steam/appcache/librarycache/$1/0a1b2c"
  "$FFMPEG" -v error -f lavfi -i "$2" -frames:v 1 "$HOME/.local/share/Steam/appcache/librarycache/$1/0a1b2c/library_600x900.jpg"
}
cover 367520 "gradients=size=600x900"
echo 367520 > "$HOME/Videos/Savefile/Hollow Knight/.steam-app"
cover 413150 "mandelbrot=size=600x900"
mkdir -p "$HOME/.local/share/Steam/steamapps"
printf '"AppState"\n{\n\t"appid"\t"413150"\n\t"name"\t"Stardew Valley"\n}\n' > "$HOME/.local/share/Steam/steamapps/appmanifest_413150.acf"
shot "Hollow Knight"   "Hollow Knight 2026-12-03 16-50-02"   "gradients=size=1920x1080"
shot "Hollow Knight"   "Hollow Knight 2026-12-04 17-08-30"   "rgbtestsrc=size=1280x800"

# A stand-in LocalSend receiver for the "Send to a device" steps.
LS_PORT=$((20000 + RANDOM % 20000)); LS_OUT="$WORK/localsend"
python3 "$ROOT/tools/smoke/fake-localsend.py" "$LS_PORT" "$LS_OUT" ${SMOKE_LOCALSEND_MULTICAST:+--multicast} > "$WORK/localsend.log" 2>&1 &
LS_PID=$!
trap 'kill $LS_PID 2>/dev/null || true; rm -rf "$WORK"' EXIT
[ -n "${SMOKE_LOCALSEND_MULTICAST:-}" ] || export SAVEFILE_POCKET_LOCALSEND_PEER="127.0.0.1:$LS_PORT"

cd "$ROOT/src/Pocket.App"
PROJECT=(--path .)
[ "$(basename "$GODOT")" = "SavefilePocket.x86_64" ] && PROJECT=()  # exported build: project is embedded
set +e
timeout 600 xvfb-run -a -s "-screen 0 1280x800x24" "$GODOT" "${PROJECT[@]}" --rendering-driver "${SMOKE_DRIVER:-opengl3_es}" \
  -- --windowed --smoke "$OUT" 2>&1 | tee "$OUT/godot.log"
code=${PIPESTATUS[0]}
set -e
cp "$XDG_DATA_HOME"/savefile-pocket/logs/app.log "$OUT/app.log" 2>/dev/null || true
if grep -qE "Unhandled exception|System\.[A-Za-z.]*Exception|smoke: step .* failed" "$OUT/godot.log"; then
  echo "::error::exceptions or failed steps during the UI smoke test (see godot.log)"
  exit 1
fi
if [ -z "${SMOKE_ONLY:-}" ] && ! grep -q "decoder: " "$OUT/app.log" 2>/dev/null; then
  echo "::error::nothing played during the UI smoke test (see app.log)"
  exit 1
fi
case "${SMOKE_ONLY:-send}" in send*)
  cat "$WORK/localsend.log"
  if ! ls "$LS_OUT"/*.mp4 >/dev/null 2>&1; then
    echo "::error::the clip sent with LocalSend never arrived at the stand-in receiver"
    exit 1
  fi ;;
esac
# SMOKE_LIBMPV=<path suffix>: fail unless playback used that libmpv (the bundled one, say).
if [ -n "${SMOKE_LIBMPV:-}" ] && ! grep -q "from [^ ]*${SMOKE_LIBMPV}[ ,]" "$OUT/app.log"; then
  echo "::error::playback did not use ${SMOKE_LIBMPV}: $(grep -o 'mpv .* from [^,]*' "$OUT/app.log" | head -1)"
  exit 1
fi
shots=$(ls "$OUT"/*.png 2>/dev/null | wc -l)
echo "exit=$code screenshots=$shots"
[ "$code" -eq 0 ] && { [ -n "${SMOKE_ONLY:-}" ] || [ "$shots" -ge 40 ]; }

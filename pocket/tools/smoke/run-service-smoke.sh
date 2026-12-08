#!/usr/bin/env bash
# Clipping service smoke test: starts the service in a fake $HOME with a stand-in recorder
# (tools/smoke/fake-recorder: CI has no GPU or screen to capture), asks it for a clip and a
# screenshot the way a bind press does, and checks that real files come out.
#
#   tools/smoke/run-service-smoke.sh <savefile-pocket program> [<tools dir with ffmpeg>]
set -euo pipefail
CLI=$(realpath "$1")
TOOLS=${2:+$(realpath "$2")}
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
WORK=$(mktemp -d)
export HOME="$WORK/home" XDG_RUNTIME_DIR="$WORK/run"
export XDG_CONFIG_HOME="$HOME/.config" XDG_DATA_HOME="$HOME/.local/share" XDG_CACHE_HOME="$HOME/.cache"
unset XDG_VIDEOS_DIR XDG_PICTURES_DIR
mkdir -p "$HOME" "$XDG_RUNTIME_DIR"; chmod 700 "$XDG_RUNTIME_DIR"
export SAVEFILE_POCKET_RECORDER="$ROOT/tools/smoke/fake-recorder/gpu-screen-recorder" SAVEFILE_POCKET_RECORDER_GRANTED=1
[ -n "$TOOLS" ] && export SAVEFILE_POCKET_TOOLS="$TOOLS"
mkdir -p "$XDG_CONFIG_HOME/savefile-pocket"
printf '{"ClipSeconds":15,"SaveSound":false}\n' > "$XDG_CONFIG_HOME/savefile-pocket/settings.json"

"$CLI" version
"$CLI" service > "$WORK/service.out" 2>&1 &
PID=$!
cleanup() { kill "$PID" 2>/dev/null || true; wait "$PID" 2>/dev/null || true; rm -rf "$WORK"; }
trap cleanup EXIT
state=""
for _ in $(seq 1 40); do
  state=$("$CLI" status --json 2>/dev/null | sed -n 's/.*"State": *"\([a-z]*\)".*/\1/p' || true)
  [ "$state" = "recording" ] && break
  sleep 0.5
done
if [ "$state" != "recording" ]; then
  echo "::error::the service never started recording (state: ${state:-none})"
  "$CLI" status || true
  cat "$WORK/service.out" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log 2>/dev/null || true
  exit 1
fi
"$CLI" status
sleep 4   # something in the buffer to save
clip=$("$CLI" clip)
echo "clip: $clip"
test -s "$clip" || { echo "::error::no clip was saved"; cat "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1; }
case "$clip" in "$HOME/Videos/Savefile/"*.mp4) ;; *) echo "::error::the clip went to an unexpected place: $clip"; exit 1 ;; esac
shot=$("$CLI" screenshot)
echo "screenshot: $shot"
test -s "$shot" || { echo "::error::no screenshot was saved"; cat "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1; }
"$CLI" status --json | grep -q '"ClipsSaved": *1' || { echo "::error::the service didn't count the clip"; "$CLI" status --json; exit 1; }
kill -TERM "$PID"; wait "$PID" || true
if "$CLI" status --json | grep -q '"State": *"recording"'; then echo "::error::the service didn't stop"; exit 1; fi
echo "service smoke test passed"

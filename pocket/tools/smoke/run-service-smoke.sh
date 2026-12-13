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
export PATH="$ROOT/tools/smoke/fake-recorder:$PATH" FAKE_GSR_FAIL_K=hevc SAVEFILE_POCKET_RECORDER="$ROOT/tools/smoke/fake-recorder/gpu-screen-recorder" SAVEFILE_POCKET_RECORDER_GRANTED=1
[ -n "$TOOLS" ] && export SAVEFILE_POCKET_TOOLS="$TOOLS"
mkdir -p "$XDG_CONFIG_HOME/savefile-pocket"
printf '{"ClipSeconds":15,"SaveSound":false}\n' > "$XDG_CONFIG_HOME/savefile-pocket/settings.json"

# Like a handheld at boot: the service is up before any screen is, with a stale WAYLAND_DISPLAY from an older
# session and the socket file a crashed desktop left behind. Then Game Mode's gamescope appears.
export FAKE_GSR_NEED_WAYLAND=gamescope-0 WAYLAND_DISPLAY=wayland-0
unset DISPLAY
: > "$XDG_RUNTIME_DIR/wayland-0"
"$CLI" version
"$CLI" service > "$WORK/service.out" 2>&1 &
PID=$!
COMP=""
cleanup() { kill "$PID" $COMP 2>/dev/null || true; wait "$PID" 2>/dev/null || true; [ -n "${SMOKE_KEEP_LOG:-}" ] && grep -i "screenshot" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; rm -rf "$WORK"; }
trap cleanup EXIT
sleep 3
if ! "$CLI" status --json | grep -q "Waiting for the screen"; then
  echo "::error::with no screen up, the service should wait for one"; "$CLI" status --json; cat "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1
fi
python3 -c 'import socket, sys, time
s = socket.socket(socket.AF_UNIX); s.bind(sys.argv[1]); s.listen(16)
while True:
    c, _ = s.accept(); c.close()' "$XDG_RUNTIME_DIR/gamescope-0" &
COMP=$!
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
# A screen capture that never answers (Game Mode on some handhelds): the screenshot comes out of the clip buffer instead.
touch "$XDG_RUNTIME_DIR/fake-gsr-shot-hang"
sleep 2
shot2=$("$CLI" screenshot)
echo "screenshot from the buffer: $shot2"
test -s "$shot2" && [ "$shot2" != "$shot" ] || { echo "::error::no screenshot came out of the clip buffer"; cat "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1; }
grep -q "screenshots come from the clip buffer" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log || { echo "::error::the buffer fallback wasn't used"; exit 1; }
rm -f "$XDG_RUNTIME_DIR/fake-gsr-shot-hang"
# Game Mode: gamescope itself is asked for the picture first.
touch "$XDG_RUNTIME_DIR/fake-gamescopectl-ok"
sleep 1
shot3=$("$CLI" screenshot)
echo "screenshot from gamescope: $shot3"
test -s "$shot3" && grep -q "(from gamescope)" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log || { echo "::error::no screenshot came from gamescope"; tail -20 "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1; }
rm -f "$XDG_RUNTIME_DIR/fake-gamescopectl-ok"
"$CLI" status --json | grep -q '"ClipsSaved": *1,' || { echo "::error::the service didn't count the clip"; "$CLI" status --json; exit 1; }
# Settings changed while it runs: the recorder restarts with them.
printf '{"ClipSeconds":30,"Fps":30,"Quality":"low","SaveSound":false}\n' > "$XDG_CONFIG_HOME/savefile-pocket/settings.json"
wait_recording() {  # <what the log must contain>
  for _ in $(seq 1 80); do
    if grep -q -- "$1" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log && "$CLI" status --json | grep -q '"State": *"recording"'; then return 0; fi
    sleep 0.5
  done
  echo "::error::the recorder didn't come back after a settings change ($1)"; "$CLI" status --json; tail -20 "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1
}
wait_recording "-f 30 .*-r 30 "
sleep 3
clip=$("$CLI" clip); test -s "$clip" || { echo "::error::no clip after a settings change"; exit 1; }
# A format this "device" can't encode: clipping carries on with the standard settings and says so.
printf '{"ClipSeconds":30,"Codec":"hevc","SaveSound":false}\n' > "$XDG_CONFIG_HOME/savefile-pocket/settings.json"
wait_recording "standard settings"
"$CLI" status --json | grep -q "standard ones for now" || { echo "::error::the fallback isn't explained in the status"; "$CLI" status --json; exit 1; }
sleep 3
clip=$("$CLI" clip); test -s "$clip" || { echo "::error::no clip in the fallback"; exit 1; }
# Back to something that works: the user's settings again.
printf '{"ClipSeconds":60,"SaveSound":false}\n' > "$XDG_CONFIG_HOME/savefile-pocket/settings.json"
wait_recording "-k h264 .*-r 60 "
if "$CLI" status --json | grep -q "standard ones for now"; then echo "::error::the fallback note stayed"; exit 1; fi
# A recorder that goes quiet without exiting (after a suspend): it is restarted.
sleep 6
touch "$XDG_RUNTIME_DIR/fake-gsr-stall"
for _ in $(seq 1 80); do
  grep -q "stopped reporting frames" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log && break
  sleep 0.5
done
rm -f "$XDG_RUNTIME_DIR/fake-gsr-stall"
grep -q "stopped reporting frames" "$XDG_DATA_HOME"/savefile-pocket/logs/service.log || { echo "::error::a silent recorder wasn't noticed"; tail -20 "$XDG_DATA_HOME"/savefile-pocket/logs/service.log; exit 1; }
sleep 4
"$CLI" status --json | grep -q '"State": *"recording"' || { echo "::error::the recorder didn't come back after going quiet"; "$CLI" status --json; exit 1; }
kill -TERM "$PID"; wait "$PID" || true
if "$CLI" status --json | grep -q '"State": *"recording"'; then echo "::error::the service didn't stop"; exit 1; fi
echo "service smoke test passed"

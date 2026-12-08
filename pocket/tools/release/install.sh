#!/usr/bin/env bash
# Installs Savefile Pocket for this user. Run it from the unpacked release folder:
#
#   ./install.sh
#
# It copies the app to ~/Applications/SavefilePocket, adds a menu entry, starts the clipping
# service (and makes it start with the device), and adds Savefile Pocket to Steam so it opens in
# Game Mode. One step asks for your password, once: it lets the recorder read the screen in Game
# Mode and lets clip binds see keyboard keys. Run it again any time to repair an install; updates
# happen in the app.
#
#   --no-setup        skip the password step (finish it later in the app: Settings, Clipping)
#   --no-steam        don't add the Steam shortcut
#   --restart-steam   close Steam to add the shortcut, then start it again
set -euo pipefail
SRC=$(cd "$(dirname "$0")" && pwd)
DEST="${SAVEFILE_POCKET_INSTALL_DIR:-$HOME/Applications/SavefilePocket}"
ID=dev.theroben.savefile-pocket
SETUP=1; STEAM=1; RESTART=0
for a in "$@"; do
  case "$a" in
    --no-setup) SETUP=0 ;;
    --no-steam) STEAM=0 ;;
    --restart-steam) RESTART=1 ;;
    -h|--help) sed -n '2,15p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Unknown option: $a" >&2; exit 2 ;;
  esac
done

if [ "$(id -u)" = 0 ]; then
  echo "Run this as yourself, not with sudo: Savefile Pocket installs into your own home folder." >&2
  exit 1
fi
test -x "$SRC/SavefilePocket.x86_64" && test -x "$SRC/savefile-pocket" || {
  echo "Run install.sh from the unpacked Savefile Pocket folder (the one with SavefilePocket.x86_64 in it)." >&2
  exit 1
}

mkdir -p "$(dirname "$DEST")"
if [ "$SRC" != "$DEST" ]; then
  # The gallery and the service of an older copy let go of their files first.
  if [ -x "$DEST/savefile-pocket" ]; then
    systemctl --user stop savefile-pocket.service 2>/dev/null || true
  fi
  rm -rf "$DEST.installing"
  cp -a "$SRC" "$DEST.installing"
  rm -rf "$DEST"
  mv "$DEST.installing" "$DEST"
fi
chmod +x "$DEST/SavefilePocket.x86_64" "$DEST/savefile-pocket" "$DEST"/tools/* 2>/dev/null || true
echo "Savefile Pocket is in $DEST"

# Menu entry and icons (the files in share/, with the program path pointed at this copy).
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
APPS="$DATA/applications"
mkdir -p "$APPS"
sed -e "s|^Exec=savefile-pocket.*|Exec=\"$DEST/SavefilePocket.x86_64\"|" -e "s|^TryExec=.*|TryExec=$DEST/SavefilePocket.x86_64|" \
  "$DEST/share/applications/$ID.desktop" > "$APPS/$ID.desktop"
install -Dm644 "$DEST/share/icons/hicolor/scalable/apps/$ID.svg" "$DATA/icons/hicolor/scalable/apps/$ID.svg"
install -Dm644 "$DEST/share/icons/hicolor/256x256/apps/$ID.png" "$DATA/icons/hicolor/256x256/apps/$ID.png"
install -Dm644 "$DEST/share/metainfo/$ID.metainfo.xml" "$DATA/metainfo/$ID.metainfo.xml"
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$DATA/icons/hicolor" 2>/dev/null || true
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APPS" 2>/dev/null || true

# The clipping service, and the one-time permission.
if [ "$SETUP" = 1 ]; then
  "$DEST/savefile-pocket" install || echo "The clipping service isn't set up yet. Open Savefile Pocket: Settings, Clipping shows what's missing."
else
  "$DEST/savefile-pocket" install --no-setup || true
fi

# Steam shortcut, so the gallery opens from Game Mode.
if [ "$STEAM" = 1 ]; then
  if [ "$RESTART" = 1 ]; then
    "$DEST/savefile-pocket" steam-add --restart || true
  else
    "$DEST/savefile-pocket" steam-add || echo "Add it to Steam later from Savefile Pocket: Settings, About, Add to Steam."
  fi
fi

echo
echo "Done. Open Savefile Pocket from your Steam library (Non-Steam) or the app menu."

#!/usr/bin/env bash
# Installs SavefilePocket for this user: ~/Applications/SavefilePocket, a menu entry and
# (when Steam is closed, or with --restart-steam) a Steam shortcut with SavefilePocket's art.
# Run from the unpacked release folder:  ./install.sh   (re-run to repair; updates happen in-app)
# The menu entry, icons and AppStream data are the files shipped in share/ (also what a system
# package installs); only the program path in the menu entry is changed to this install.
set -euo pipefail
SRC=$(cd "$(dirname "$0")" && pwd)
DEST="${SAVEFILE_POCKET_INSTALL_DIR:-$HOME/Applications/SavefilePocket}"
ID=dev.theroben.savefile-pocket
mkdir -p "$(dirname "$DEST")"
if [ "$SRC" != "$DEST" ]; then
  rm -rf "$DEST.installing"
  cp -a "$SRC" "$DEST.installing"
  rm -rf "$DEST"
  mv "$DEST.installing" "$DEST"
fi
chmod +x "$DEST/SavefilePocket.x86_64" "$DEST/savefile-pocket"
if ! "$DEST/savefile-pocket" probe >/dev/null 2>&1; then
  echo "Note: the playback engine didn't pass its self-check. Run $DEST/savefile-pocket probe for details."
fi

DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
APPS="$DATA/applications"
mkdir -p "$APPS"
rm -f "$APPS/savefile-pocket.desktop"   # the entry older installers wrote
if [ -f "$DEST/share/applications/$ID.desktop" ]; then
  # Exec/TryExec point at this copy (the shipped file says `savefile-pocket`, for a package on PATH).
  sed -e "s|^Exec=savefile-pocket |Exec=\"$DEST/SavefilePocket.x86_64\" |" -e "s|^TryExec=.*|TryExec=$DEST/SavefilePocket.x86_64|" \
    "$DEST/share/applications/$ID.desktop" > "$APPS/$ID.desktop"
  install -Dm644 "$DEST/share/icons/hicolor/scalable/apps/$ID.svg" "$DATA/icons/hicolor/scalable/apps/$ID.svg"
  install -Dm644 "$DEST/share/icons/hicolor/256x256/apps/$ID.png" "$DATA/icons/hicolor/256x256/apps/$ID.png"
  install -Dm644 "$DEST/share/metainfo/$ID.metainfo.xml" "$DATA/metainfo/$ID.metainfo.xml"
  command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q -t "$DATA/icons/hicolor" 2>/dev/null || true
else
  # A release from before 0.12.1 being repaired by a newer script: the old generated entry.
  cat > "$APPS/$ID.desktop" <<DESK
[Desktop Entry]
Type=Application
Name=SavefilePocket
Comment=Controller-first media hub
Exec="$DEST/SavefilePocket.x86_64"
Icon=$DEST/steam-art/icon.png
Terminal=false
Categories=AudioVideo;Video;Player;
Keywords=movies;tv;music;jellyfin;plex;
DESK
fi
command -v update-desktop-database >/dev/null && update-desktop-database "$APPS" || true

echo "Installed to $DEST"
if [ "${1:-}" = "--restart-steam" ]; then
  "$DEST/savefile-pocket" steam-add --restart || true
else
  "$DEST/savefile-pocket" steam-add || echo "Add SavefilePocket to Steam later from SavefilePocket → Settings → Updates, or run: $DEST/install.sh --restart-steam"
fi

#!/usr/bin/env bash
# Removes Savefile Pocket: the clipping service, the menu entry and the app folder. Your clips,
# screenshots and settings stay where they are. (The Steam shortcut is yours to remove in Steam.)
set -euo pipefail
DEST="${SAVEFILE_POCKET_INSTALL_DIR:-$HOME/Applications/SavefilePocket}"
ID=dev.theroben.savefile-pocket
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
if [ -x "$DEST/savefile-pocket" ]; then
  "$DEST/savefile-pocket" uninstall || true
fi
rm -f "$DATA/applications/$ID.desktop" "$DATA/icons/hicolor/scalable/apps/$ID.svg" "$DATA/icons/hicolor/256x256/apps/$ID.png" "$DATA/metainfo/$ID.metainfo.xml"
# Only ever the two folders this installer made.
case "$DEST" in
  */SavefilePocket) rm -rf "$DEST" "$DEST.previous" ;;
  *) echo "Left $DEST alone (unexpected name); delete it yourself." ;;
esac
echo "Savefile Pocket is removed. Clips, screenshots and settings were left alone."
rm -rf "$DATA/savefile-pocket/recorder"
if [ -e /etc/udev/rules.d/70-savefile-pocket.rules ] || [ -d /var/lib/savefile-pocket ]; then
  echo "The one-time permission step left two small things that need sudo to delete:"
  echo "  sudo rm -rf /etc/udev/rules.d/70-savefile-pocket.rules /var/lib/savefile-pocket"
fi

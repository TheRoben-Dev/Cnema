# Linux packaging

The Linux tarball (`Savefile-v<version>-linux-x64.tar.gz`) unpacks to a `Cnema/` folder:

| File | What it is |
| --- | --- |
| `Cnema` | the program (the name stays for updater compatibility) |
| `savefile` | launcher script; put this one on PATH |
| `share/applications/savefile.desktop` | menu entry (`Exec=savefile %U`, `Icon=savefile`) |
| `share/icons/hicolor/scalable/apps/savefile.svg` | scalable icon |
| `share/metainfo/dev.theroben.Savefile.metainfo.xml` | AppStream metadata (app id `dev.theroben.Savefile`) |

## Distribution packages (pacman and others)

- Install the folder somewhere like `/opt/savefile`, link `/usr/bin/savefile` to `/opt/savefile/savefile`, and copy
  the `share/` files to `/usr/share/`.
- Create the empty file `/usr/share/savefile/packaged` (or set `SAVEFILE_PACKAGED=1`). Savefile then hides its own
  updater, never downloads or replaces its files, says "Updates are handled by your system" in Settings, and writes
  `Exec=savefile --background` into the login item.
- Dependencies: `libvlc` with the base plugins, `ffmpeg`, and `gpu-screen-recorder` for clipping on Wayland and in
  gamescope (Steam Game Mode). Without it, Savefile says which package to install instead of recording a black screen.
- `pactl` (from `libpulse`/`pipewire-pulse`) lists sound devices in Settings.

## Keyboard shortcuts on Wayland

Apps can't grab keys on Wayland. Savefile asks the desktop through the GlobalShortcuts portal (KDE Plasma 6 asks once
to confirm). Where that portal is missing, bind these commands in the system's keyboard settings; they reach the copy
that is running, even in the tray, and exit non-zero when none is:

```
savefile --save-clip
savefile --bookmark
savefile --toggle-session
savefile --toggle-clipping
```

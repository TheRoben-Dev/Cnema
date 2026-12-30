# Savefile Pocket

Savefile for gaming handhelds: Steam Deck, ROG Ally, Legion Go and friends, on SteamOS, Bazzite and similar,
or on Windows. A separate, lighter app beside the main Savefile. On Linux it does its own clipping; on Windows
the desktop app does that part.

- **Clips in Game Mode.** A small background service keeps the last 15 seconds to 5 minutes of your game
  ready, with game sound and, if you like, your microphone. Press your combo and it becomes a clip.
- **Screenshots** with their own combo, taken by gamescope itself in Game Mode.
- **Binds from a controller or the keyboard.** Back buttons and paddles (Steam Deck L4 to R5, ROG Ally M1 and M2, and others) are read straight from the controller, so they work as a bind even when they are set to nothing in Steam.
- **A gallery made for a controller**: watch, favourite, rename, trim and delete, straight from your Steam
  library, no Desktop Mode needed.
- **Send to a device** with LocalSend: a clip goes straight to a phone or computer on the same Wi-Fi.
- **Export or back up** to a folder or to your own server over SFTP, only while the gallery is open.
- **Nothing extra runs while you play**: only the recorder. The gallery stands still when a game is in front.
- English and Swedish. Updates itself.

## Install on Windows

Run `SavefilePocket-windows-x64-setup.exe` from the newest `pocket-v…` release, or unzip
`SavefilePocket-windows-x86_64.zip` anywhere and start `SavefilePocket.exe`. It isn't signed, so SmartScreen
asks once (More info, Run anyway). For clips, install
[Savefile](https://github.com/TheRoben-Dev/Cnema-releases/releases/latest) 0.58.0 or newer as well.

There is no clipping service of its own on Windows. Pocket talks to desktop Savefile over a named pipe
(`savefile-pocket-<user>`, only for the same user; one line of JSON each way, see
`src/Pocket.Core/Capture/DesktopApp.cs`). Savefile records, listens for the buttons and takes the screenshots.
Its capture settings, clips folder, stars and titles show up in Pocket and can be changed there. The buttons,
the rumble and the screenshots folder are Pocket's. Savefile's Settings, Clipping has a switch to turn the link off.

What Windows does differently: back buttons aren't passed on by Windows, so map them to a key such as F13;
combos are read through XInput, so a controller that isn't an Xbox one needs Steam Input or its maker's app.

## Install on SteamOS and other Linux

In Desktop Mode, download `SavefilePocket-linux-x86_64.tar.gz` from the newest `pocket-v…` release, extract
it and run `install.sh` from the folder (double-click, "Run in Konsole"). It installs into
`~/Applications/SavefilePocket`, adds the clipping service and a Steam shortcut, and asks once for your
password so the recorder may read the screen in Game Mode. `uninstall.sh` removes it again; clips,
screenshots and settings stay.

## How it is put together

| Part | What |
| --- | --- |
| `src/Pocket.App` | The gallery: Godot 4.7 (.NET), UI in code, video through a bundled libmpv |
| `src/Pocket.Service` | `savefile-pocket`: the clipping service and command line, native (no runtime) |
| `src/Pocket.Core` | Settings, library, binds, updater, Steam shortcut: shared by both |
| `tools/capture` | Builds the bundled gpu-screen-recorder (GPL-3.0, its own program) and ffmpeg |
| `tools/libmpv` | Builds the bundled libmpv in the Steam Runtime |
| `tools/smoke` | Scripted controller run of the whole gallery, and a service test with a stand-in recorder |
| `tools/release` | Packaging, `install.sh`, `uninstall.sh`, the Windows installer (`windows/pocket.iss`) |

`savefile-pocket status`, `clip`, `screenshot`, `setup --check` and `steam-add` are there for troubleshooting.

To try the Windows arrangement on Linux, start desktop Savefile with `SAVEFILE_HANDHELD_LINK=1` and the gallery with
`SAVEFILE_POCKET_DESKTOP=1`, or run the smoke test with `SMOKE_DESKTOP="<command that starts Savefile>"`.

CI (`.github/workflows/pocket.yml`) builds everything, runs the tests and publishes each green run as a
test build tagged `pocket-v<version>-test.<run>`. These never touch the main app's releases.

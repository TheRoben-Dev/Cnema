using Godot;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>Windows: the Clipping page, for capture that is done by the desktop app, Savefile.</summary>
public partial class SettingsScreen
{
    private DesktopState _shownFor;

    /// <summary>This copy is an installed app that Steam could start.</summary>
    private bool InstalledForSteam => DesktopApp.Used
        ? File.Exists(SteamSetup.Shortcut(App.Updater.InstallDir).Exe)
        : ServiceLink.Cli(App.Updater) != null;

    private void ClippingDesktop()
    {
        Head("Clipping", "Savefile, the desktop app, quietly remembers the last moments of your game. Press your clip button and they become a clip.");
        var svc = App.Service;
        var (text, color) = svc.Summary();
        var st = svc.Status;
        _shownFor = svc.Desktop;
        var detail = svc.Desktop switch
        {
            DesktopState.Linked when st is { Error.Length: > 0 } => Loc.T(st.Error),
            DesktopState.Linked when st is { State: "blocked" } => Loc.T("Savefile has Savefile Pocket switched off. Turn it on there, under Settings, Clipping."),
            DesktopState.Linked when st is { State: "recording" } => Loc.F("Savefile {0}. Controllers seen: {1}.", st.Version, st.Pads)
                + (st.Game.Length > 0 ? "  " + Loc.T("Playing:") + " " + st.Game : "") + (st.Detail.Length > 0 ? "\n" + st.Detail : ""),
            DesktopState.Linked => Loc.F("Savefile {0} is running.", st?.Version ?? ""),
            DesktopState.Starting => Loc.T("Savefile is starting. This takes a few seconds."),
            DesktopState.TooOld => Loc.F("Savefile Pocket needs Savefile {0} or newer. Open Savefile and let it update.", DesktopApp.NeededVersion),
            DesktopState.Stopped => Loc.T("Press to start it. It stays in the tray, out of the way."),
            DesktopState.Missing => Loc.T("Clipping on Windows is done by Savefile, the desktop app, and it isn't on this computer. The gallery works without it."),
            _ => "",
        };
        _statusRow = Link("Status", detail, () =>
        {
            switch (svc.Desktop)
            {
                case DesktopState.Stopped:
                    if (svc.StartDesktop())
                    {
                        App.Toast("Starting Savefile…");
                    }
                    else
                    {
                        App.Error("Savefile couldn't be started.");
                    }
                    break;
                case DesktopState.TooOld or DesktopState.Linked:
                    OpenSavefile();
                    break;
                case DesktopState.Missing:
                    OS.ShellOpen(DesktopApp.DownloadPage);
                    break;
            }
            svc.Poke();
        }, "How Savefile is doing right now.", Loc.T(text), color);
        if (svc.Desktop == DesktopState.Missing)
        {
            Do("Get Savefile", () => OS.ShellOpen(DesktopApp.DownloadPage), "Opens the download page in your browser.");
            return;
        }
        Switch("Start Savefile with the gallery", S.StartDesktop, (s, v) => s with { StartDesktop = v }, "If it isn't running yet. It starts in the tray, without its window.");
        if (svc.Desktop != DesktopState.Linked || st is { State: "blocked" })
        {
            Note("The clip settings show up here when Savefile is running.");
            return;
        }
        Note("These are Savefile's own settings: changing them here changes them there too.");
        Switch("Clip my games", S.Clipping, (s, v) => s with { Clipping = v }, "Off: nothing is recorded and the clip button does nothing. Screenshots still work.");
        Pick("Clip length", Offer(S.ClipSeconds, v => Loc.F("{0} seconds", v), (15, "15 seconds"), (30, "30 seconds"), (60, "1 minute"), (90, "1.5 minutes"), (120, "2 minutes"), (180, "3 minutes"), (300, "5 minutes"), (600, "10 minutes")),
            S.ClipSeconds.ToString(), (s, v) => s with { ClipSeconds = int.Parse(v) }, "How far back a clip reaches.", ShowPaneSoon);
        Pick("Quality", Offer(S.BitrateMbps, v => v + " Mbps", (4, "4 Mbps"), (6, "6 Mbps"), (8, "8 Mbps"), (12, "12 Mbps"), (16, "16 Mbps"), (24, "24 Mbps"), (35, "35 Mbps"), (50, "50 Mbps")),
            S.BitrateMbps.ToString(), (s, v) => s with { BitrateMbps = int.Parse(v) }, "Higher looks better and makes bigger files. 12 is good for 1080p.", ShowPaneSoon);
        Pick("Frames per second", Offer(S.Fps, v => v.ToString(), (30, "30"), (60, "60")), S.Fps.ToString(), (s, v) => s with { Fps = int.Parse(v) },
            "60 is smooth. 30 is gentler on the battery.");
        Pick("Picture size", Offer(S.Height, v => v + "p", (0, "Same as the screen"), (720, "720p"), (1080, "1080p"), (1440, "1440p")), S.Height.ToString(), (s, v) => s with { Height = int.Parse(v) },
            "Smaller than the screen saves space. Bigger than the screen gains nothing.");
        Pick("Video format", [("h264", "H.264"), ("hevc", "HEVC"), ("av1", "AV1")], S.Codec, (s, v) => s with { Codec = v },
            "H.264 plays everywhere. HEVC and AV1 make smaller files, if this device's chip can encode them.");
        Switch("Lighter on battery", S.BatterySaver, (s, v) => s with { BatterySaver = v },
            "On battery, clips are recorded at 30 frames a second and a lower quality. Plugging in or unplugging restarts the recorder, which empties what it had ready.");
        Note(Loc.F("With these choices a clip is about {0}.", Fmt.Size(S.BitrateMbps * 1_000_000L / 8 * S.ClipSeconds)));
        Sub("Try it");
        Do("Save a test clip now", () => Try("clip"), "Saves what was just on screen, as the clip button would.");
        Do("Take a test screenshot", () => Try("screenshot"));
        Do("Open Savefile", OpenSavefile, "Its window has more settings: which screen, which microphone, a camera.");
    }

    /// <summary>The usual choices, plus the value Savefile has now if that is none of them.</summary>
    private static (string, string)[] Offer(int now, Func<int, string> name, params (int Value, string Label)[] usual) =>
        (usual.Any(u => u.Value == now) ? usual : [.. usual.Append((now, name(now))).OrderBy(u => u.Item1)]).Select(u => (u.Item1.ToString(), u.Item2)).ToArray();

    private async void OpenSavefile()
    {
        var answer = await App.Service.Command("show", 3000);
        if (answer != null || !IsInstanceValid(this))
        {
            return;
        }
        if (App.Service.DesktopExe is not { } exe)
        {
            App.Error("Savefile didn't answer.");
            return;
        }
        // Not running, or too old to be asked: starting it again shows the window of the one that runs.
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            App.Error("Savefile couldn't be started.");
        }
    }

    private void AddAndRestartSteam() => App.Busy(Loc.T("Restarting Steam"), (_, _) => Task.Run(() =>
    {
        if (!SteamSetup.CloseSteam(App.Paths.Home, TimeSpan.FromSeconds(30)))
        {
            return "Steam didn't close. Close it yourself, then try again.";
        }
        try
        {
            SteamSetup.Add(App.Paths.Home, App.Updater.InstallDir);
            return "";
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return e.Message;
        }
        finally
        {
            SteamSetup.StartSteam();
        }
    }), problem =>
    {
        if (problem.Length > 0)
        {
            App.Error(problem);
        }
        else
        {
            App.Success("Added. Savefile Pocket is in your Steam library.");
            ShowPane();
        }
    });
}

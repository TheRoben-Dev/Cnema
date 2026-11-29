using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

public class BackendSelectionTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] vars)
    {
        var d = vars.ToDictionary(v => v.Key, v => (string?)v.Value);
        return k => d.TryGetValue(k, out var v) ? v : null;
    }

    [Fact]
    public void X11SessionUsesFfmpeg()
    {
        var c = CaptureBackends.Select("auto", Env(("XDG_SESSION_TYPE", "x11"), ("DISPLAY", ":0")), isLinux: true);
        Assert.Equal(CaptureBackendKind.Ffmpeg, c.Kind);
        Assert.Equal(LinuxSession.X11, c.Session);
    }

    [Fact]
    public void DisplayOnlyCountsAsX11()
    {
        Assert.Equal(LinuxSession.X11, CaptureBackends.DetectSession(Env(("DISPLAY", ":1"))));
        Assert.Equal(LinuxSession.None, CaptureBackends.DetectSession(Env()));
    }

    [Theory]
    [InlineData("XDG_SESSION_TYPE", "wayland")]
    [InlineData("XDG_SESSION_TYPE", "Wayland")]
    [InlineData("WAYLAND_DISPLAY", "wayland-0")]
    public void WaylandUsesGsrWithPortal(string key, string value)
    {
        // Plasma sets DISPLAY too (XWayland); Wayland still wins.
        var c = CaptureBackends.Select("auto", Env((key, value), ("DISPLAY", ":0")), isLinux: true);
        Assert.Equal(CaptureBackendKind.Gsr, c.Kind);
        Assert.Equal(LinuxSession.Wayland, c.Session);
        Assert.True(CaptureBackends.UsesPortal(c.Session));
    }

    [Theory]
    [InlineData("GAMESCOPE_WAYLAND_DISPLAY", "gamescope-0")]
    [InlineData("XDG_CURRENT_DESKTOP", "gamescope")]
    [InlineData("XDG_CURRENT_DESKTOP", "KDE:gamescope")]
    public void GamescopeUsesGsrWithoutPortal(string key, string value)
    {
        // Steam Game Mode runs XWayland and may report an X11 session type.
        var c = CaptureBackends.Select("auto", Env((key, value), ("XDG_SESSION_TYPE", "x11"), ("DISPLAY", ":0"), ("WAYLAND_DISPLAY", "w")), isLinux: true);
        Assert.Equal(CaptureBackendKind.Gsr, c.Kind);
        Assert.Equal(LinuxSession.Gamescope, c.Session);
        Assert.False(CaptureBackends.UsesPortal(c.Session));
    }

    [Fact]
    public void SettingForcesEitherBackend()
    {
        var wayland = Env(("XDG_SESSION_TYPE", "wayland"));
        var x11 = Env(("XDG_SESSION_TYPE", "x11"));
        Assert.Equal(CaptureBackendKind.Ffmpeg, CaptureBackends.Select("ffmpeg", wayland, true).Kind);
        Assert.Equal(CaptureBackendKind.Gsr, CaptureBackends.Select("gsr", x11, true).Kind);
        Assert.Equal(CaptureBackendKind.Ffmpeg, CaptureBackends.Select(null, x11, true).Kind);
    }

    [Fact]
    public void OtherSystemsAlwaysUseFfmpeg()
    {
        var c = CaptureBackends.Select("gsr", Env(("XDG_SESSION_TYPE", "wayland")), isLinux: false);
        Assert.Equal(CaptureBackendKind.Ffmpeg, c.Kind);
    }
}

public class GsrCommandTests
{
    /// <summary>The usage line of gpu-screen-recorder 5.x/6.x, as printed by --help.</summary>
    private const string ModernHelp =
        "usage: gpu-screen-recorder -w <window_id|monitor|focused|portal|region|v4l2_device_path> [-c <container_format>] [-s WxH] [-region WxH+X+Y] [-f <fps>] [-a <audio_input>] " +
        "[-q <quality>] [-r <replay_buffer_size_sec>] [-replay-storage ram|disk] [-restart-replay-on-save yes|no] " +
        "[-k h264|hevc|av1|vp8|vp9|hevc_hdr|av1_hdr|hevc_10bit|av1_10bit] [-ac aac|opus|flac] [-ab <bitrate>] [-fm cfr|vfr|content] " +
        "[-bm auto|qp|vbr|cbr] [-cr limited|full] [-tune performance|quality] [-df yes|no] [-sc <script_path>] [-p <plugin_path>] " +
        "[-cursor yes|no] [-keyint <value>] [-restore-portal-session yes|no] [-portal-session-token-filepath filepath] [-encoder gpu|cpu] " +
        "[-fallback-cpu-encoding yes|no] [-o <output_file>] [-ro <output_directory>] [-ffmpeg-opts <options>] [--list-capture-options [card_path]] " +
        "[--list-monitors] [--list-audio-devices] [--list-application-audio] [--list-v4l2-devices] [-write-first-frame-ts yes|no] [-low-power yes|no] " +
        "[-ipc <socket_path>] [-v yes|no] [-gl-debug yes|no] [-exclude-metadata yes|no] [--version] [-h|--help]";

    /// <summary>An old version: no -ro, -bm, -fm, portal token or camera.</summary>
    private const string OldHelp =
        "usage: gpu-screen-recorder -w <window_id|monitor|focused|portal> [-c <container_format>] [-s WxH] -f <fps> [-a <audio_input>] " +
        "[-q <quality>] [-r <replay_buffer_size_sec>] [-k h264|hevc|av1] [-ac aac|opus|flac] [-o <output_file>] [-v yes|no] [-h|--help]";

    private static readonly GsrInfo Modern = GsrInfo.Parse("/usr/bin/gpu-screen-recorder", "5.10.2\n", ModernHelp);
    private static readonly GsrInfo Old = GsrInfo.Parse("/usr/bin/gpu-screen-recorder", "3.2.1", OldHelp);

    private static ClipSettings Clip(Action<ClipSettings>? change = null)
    {
        var c = new ClipSettings
        {
            Seconds = 30, Fps = 60, Height = 1080, BitrateMbps = 12, AudioBitrateKbps = 160, Codec = "h264",
            HardwareEncoder = true, Audio1 = CaptureProbe.SystemAudio, Audio2 = CaptureProbe.DefaultMicrophone,
        };
        change?.Invoke(c);
        return c;
    }

    private static List<string> Build(ClipSettings c, LinuxSession session, GsrInfo? info = null, string? monitor = null, string? camera = null) =>
        GsrCommand.BuildArguments(new GsrPlan(c, session, info ?? Modern, "/cache/gsr/replay", "/cache/gsr/session", "/data/portal-restore-token", monitor, camera));

    private static string? ValueOf(List<string> args, string flag)
    {
        var i = args.IndexOf(flag);
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    [Fact]
    public void ParsesFlagsAndVersion()
    {
        Assert.Equal("5.10.2", Modern.Version);
        foreach (var flag in new[] { "-w", "-ro", "-bm", "-fm", "-restore-portal-session", "-portal-session-token-filepath", "-encoder", "-ab", "-keyint", "--list-monitors", "--help", "-h" })
            Assert.True(Modern.Has(flag), flag);
        Assert.True(Modern.Camera);
        Assert.False(Old.Has("-ro"));
        Assert.False(Old.Has("-bm"));
        Assert.False(Old.Camera);
        Assert.False(Modern.Has("-region WxH")); // values aren't flags
    }

    [Fact]
    public void WaylandRecordsThroughThePortalAndRestoresTheScreen()
    {
        var a = Build(Clip(), LinuxSession.Wayland);
        Assert.Equal("portal", ValueOf(a, "-w"));
        Assert.Equal("yes", ValueOf(a, "-restore-portal-session"));
        Assert.Equal("/data/portal-restore-token", ValueOf(a, "-portal-session-token-filepath"));
    }

    [Fact]
    public void GamescopeRecordsTheMonitorWithoutAPortal()
    {
        var a = Build(Clip(), LinuxSession.Gamescope);
        Assert.Equal("screen", ValueOf(a, "-w"));
        Assert.DoesNotContain("-restore-portal-session", a);
        Assert.Equal("DP-2", ValueOf(Build(Clip(), LinuxSession.Gamescope, monitor: "DP-2"), "-w"));
    }

    [Fact]
    public void ReplayBufferSessionsAndOutput()
    {
        var a = Build(Clip(c => c.ExtraHotkeys.Add(new ClipHotkey { Seconds = 120 })), LinuxSession.Wayland);
        Assert.Equal("120", ValueOf(a, "-r")); // the longest hotkey
        Assert.Equal("/cache/gsr/session", ValueOf(a, "-ro"));
        Assert.Equal("/cache/gsr/replay", ValueOf(a, "-o"));
        Assert.Equal("mkv", ValueOf(a, "-c"));
        Assert.Equal("/cache/gsr/replay", a[^1]);
    }

    [Fact]
    public void QualityFrameRateAndSize()
    {
        var a = Build(Clip(c => { c.Fps = 30; c.BitrateMbps = 24; c.Height = 720; }), LinuxSession.Wayland);
        Assert.Equal("30", ValueOf(a, "-f"));
        Assert.Equal("cfr", ValueOf(a, "-fm"));
        Assert.Equal("cbr", ValueOf(a, "-bm"));
        Assert.Equal("24000", ValueOf(a, "-q"));
        Assert.Equal("2880x720", ValueOf(a, "-s"));
        Assert.Equal("2", ValueOf(a, "-keyint"));
        Assert.DoesNotContain("-s", Build(Clip(c => c.Height = 0), LinuxSession.Wayland));
        Assert.Equal("60", ValueOf(Build(Clip(c => c.Fps = 144), LinuxSession.Wayland), "-f"));
    }

    [Theory]
    [InlineData("h264", true, "h264")]
    [InlineData("hevc", true, "hevc")]
    [InlineData("av1", true, "av1")]
    [InlineData("vp9", true, "h264")]
    [InlineData("hevc", false, "h264")]
    public void CodecAndEncoder(string codec, bool hardware, string expected)
    {
        var a = Build(Clip(c => { c.Codec = codec; c.HardwareEncoder = hardware; }), LinuxSession.Wayland);
        Assert.Equal(expected, ValueOf(a, "-k"));
        Assert.Equal(hardware ? null : "cpu", ValueOf(a, "-encoder"));
        Assert.Equal(hardware && expected == "h264" ? "yes" : null, ValueOf(a, "-fallback-cpu-encoding"));
    }

    [Fact]
    public void SeparateTracksGiveOneTrackPerDevice()
    {
        var a = Build(Clip(c => c.SeparateTracks = true), LinuxSession.Wayland);
        var tracks = a.Select((v, i) => (v, i)).Where(x => x.v == "-a").Select(x => a[x.i + 1]).ToList();
        Assert.Equal(new[] { "default_output", "default_input" }, tracks);
        Assert.Equal("aac", ValueOf(a, "-ac"));
        Assert.Equal("160", ValueOf(a, "-ab"));
    }

    [Fact]
    public void MixedTracksGiveOneTrack()
    {
        var a = Build(Clip(c => { c.SeparateTracks = false; c.Audio2 = "alsa_input.usb-mic"; }), LinuxSession.Wayland);
        Assert.Single(a, "-a");
        Assert.Equal("default_output|alsa_input.usb-mic", ValueOf(a, "-a"));
    }

    [Fact]
    public void NoAudioNoAudioFlags()
    {
        var a = Build(Clip(c => { c.Audio1 = null; c.Audio2 = null; }), LinuxSession.Wayland);
        Assert.DoesNotContain("-a", a);
        Assert.DoesNotContain("-ac", a);
    }

    [Fact]
    public void CameraJoinsTheCaptureSourceInItsCorner()
    {
        var c = Clip(x => { x.CameraCorner = "top-left"; x.CameraSize = 30; });
        var a = Build(c, LinuxSession.Wayland, camera: "HD Webcam (/dev/video0)");
        Assert.Equal("portal|/dev/video0;halign=start;valign=start;width=30%;height=30%", ValueOf(a, "-w"));
        // A version without camera support leaves it out (Settings explains why).
        Assert.Equal("portal", ValueOf(Build(c, LinuxSession.Wayland, Old, camera: "HD Webcam (/dev/video0)"), "-w"));
    }

    [Fact]
    public void OldVersionsGetOnlyFlagsTheyKnow()
    {
        var a = Build(Clip(), LinuxSession.Wayland, Old);
        foreach (var flag in new[] { "-ro", "-bm", "-fm", "-restore-portal-session", "-portal-session-token-filepath", "-cursor", "-ab", "-keyint", "-fallback-cpu-encoding" })
            Assert.DoesNotContain(flag, a);
        Assert.Equal("very_high", ValueOf(a, "-q"));
        Assert.Equal("30", ValueOf(a, "-r"));
    }

    [Fact]
    public void ParsesMonitorList()
    {
        var m = GsrInfo.ParseMonitors("DP-1|2560x1440\nHDMI-A-1|1920x1080\ngsr info: something\n");
        Assert.Equal(new[] { "DP-1", "HDMI-A-1" }, m);
    }
}

public class FfmpegLinuxArgumentTests
{
    [Fact]
    public void DefaultDevicesMapToPulseNames()
    {
        Assert.Equal("@DEFAULT_MONITOR@", CaptureProbe.PulseSource(CaptureProbe.SystemAudio));
        Assert.Equal("@DEFAULT_SOURCE@", CaptureProbe.PulseSource(CaptureProbe.DefaultMicrophone));
        Assert.Equal("alsa_input.x", CaptureProbe.PulseSource("alsa_input.x"));
        if (!OperatingSystem.IsLinux()) return;
        var c = new ClipSettings { Audio1 = CaptureProbe.SystemAudio, Height = 0 };
        var a = FfmpegCapture.BuildArguments(c, "libx264", false, null, "/tmp/buf", ":0");
        Assert.Contains("x11grab", a);
        Assert.Contains("@DEFAULT_MONITOR@", a);
    }
}

public class RemoteActionTests
{
    [Theory]
    [InlineData("--save-clip", RemoteAction.SaveClip)]
    [InlineData("--bookmark", RemoteAction.Bookmark)]
    [InlineData("--toggle-session", RemoteAction.ToggleSession)]
    [InlineData("--toggle-clipping", RemoteAction.ToggleClipping)]
    public void ParsesCommandLine(string arg, RemoteAction expected) =>
        Assert.Equal(expected, SingleInstance.ParseAction(new[] { "--background", arg }));

    [Fact]
    public void OtherArgumentsAreNoAction() =>
        Assert.Null(SingleInstance.ParseAction(new[] { "--background", "--selftest" }));

    [Theory]
    [InlineData(true, true, false, false, "S", "CTRL+ALT+s")]
    [InlineData(false, false, true, true, "F9", "SHIFT+LOGO+F9")]
    public void PortalTriggers(bool ctrl, bool alt, bool shift, bool meta, string key, string expected) =>
        Assert.Equal(expected, GlobalShortcutsPortal.Trigger(ctrl, alt, shift, meta, key));
}

public class PackagedInstallTests
{
    [Theory]
    [InlineData("1", false, true)]
    [InlineData(null, true, true)]
    [InlineData("0", false, false)]
    [InlineData(null, false, false)]
    public void Detection(string? env, bool marker, bool expected) =>
        Assert.Equal(expected, UpdateService.DetectPackaged(env, marker));

    [Fact]
    public void PackagedAutostartUsesTheLauncherOnPath()
    {
        Assert.Contains("Exec=savefile --background\n", AutostartService.LinuxEntry("/opt/savefile/Cnema", packaged: true));
        Assert.Contains("Exec=\"/home/me/Cnema/Cnema\" --background\n", AutostartService.LinuxEntry("/home/me/Cnema/Cnema", packaged: false));
    }
}

public class SingleInstancePipeTests
{
    [Fact]
    public async Task ActionsReachTheRunningCopy()
    {
        Assert.False(SingleInstance.Send(RemoteAction.SaveClip)); // nobody listening: the CLI exits non-zero
        using var running = new SingleInstance();
        var got = new TaskCompletionSource<RemoteAction>();
        running.ActionRequested += a => got.TrySetResult(a);
        running.Listen();
        var sent = false;
        for (var i = 0; i < 20 && !sent; i++)
        {
            sent = SingleInstance.Send(RemoteAction.ToggleSession);
            if (!sent) await Task.Delay(100);
        }
        Assert.True(sent);
        Assert.Equal(RemoteAction.ToggleSession, await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}

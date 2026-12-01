using System.Globalization;
using System.Text.RegularExpressions;

namespace Cnema.Services;

public enum CaptureBackendKind { Ffmpeg, Gsr }

/// <summary>What kind of Linux graphical session Savefile runs in.</summary>
public enum LinuxSession { None, X11, Wayland, Gamescope }

/// <summary>The capture backend in use, the session it was picked for, and why (shown in Settings and diagnostics).</summary>
public sealed record BackendChoice(CaptureBackendKind Kind, LinuxSession Session, string Reason);

/// <summary>
/// Picks how the screen is recorded. Only Linux has a choice: ffmpeg's x11grab works on X11 only (on Wayland
/// it records black or XWayland windows), so Wayland and gamescope (Steam Game Mode) sessions use
/// gpu-screen-recorder. <c>ClipSettings.Backend</c> can force either one.
/// </summary>
public static class CaptureBackends
{
    public const string Auto = "auto";
    public const string Ffmpeg = "ffmpeg";
    public const string Gsr = "gsr";
    public const string GsrPackage = "gpu-screen-recorder";

    /// <summary>The session type from the environment. Gamescope wins: it runs XWayland, so DISPLAY is set too.</summary>
    public static LinuxSession DetectSession(Func<string, string?> env)
    {
        static bool Has(string? v) => !string.IsNullOrEmpty(v);
        if (Has(env("GAMESCOPE_WAYLAND_DISPLAY")) ||
            (env("XDG_CURRENT_DESKTOP") ?? "").Split(':').Any(d => d.Equals("gamescope", StringComparison.OrdinalIgnoreCase)))
            return LinuxSession.Gamescope;
        if (string.Equals(env("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) || Has(env("WAYLAND_DISPLAY")))
            return LinuxSession.Wayland;
        if (string.Equals(env("XDG_SESSION_TYPE"), "x11", StringComparison.OrdinalIgnoreCase) || Has(env("DISPLAY")))
            return LinuxSession.X11;
        return LinuxSession.None;
    }

    public static LinuxSession CurrentSession => OperatingSystem.IsLinux() ? DetectSession(Environment.GetEnvironmentVariable) : LinuxSession.None;

    /// <summary>The backend for <paramref name="setting"/> ("auto", "ffmpeg" or "gsr") in this environment.</summary>
    public static BackendChoice Select(string? setting, Func<string, string?> env, bool isLinux)
    {
        if (!isLinux) return new BackendChoice(CaptureBackendKind.Ffmpeg, LinuxSession.None, "ffmpeg");
        var session = DetectSession(env);
        if (setting == Ffmpeg)
            return new BackendChoice(CaptureBackendKind.Ffmpeg, session, T("ffmpeg (x11grab), picked in Settings"));
        if (setting == Gsr)
            return new BackendChoice(CaptureBackendKind.Gsr, session, T("gpu-screen-recorder, picked in Settings"));
        return session switch
        {
            LinuxSession.Gamescope => new BackendChoice(CaptureBackendKind.Gsr, session,
                T("gpu-screen-recorder, because this is a gamescope session (Steam Game Mode)")),
            LinuxSession.Wayland => new BackendChoice(CaptureBackendKind.Gsr, session,
                T("gpu-screen-recorder, because this is a Wayland session")),
            _ => new BackendChoice(CaptureBackendKind.Ffmpeg, session, T("ffmpeg (x11grab), because this is an X11 session")),
        };
    }

    public static BackendChoice Current(string? setting) =>
        Select(setting, Environment.GetEnvironmentVariable, OperatingSystem.IsLinux());

    /// <summary>How gpu-screen-recorder gets the picture in this session.</summary>
    public static bool UsesPortal(LinuxSession session) => session == LinuxSession.Wayland;

    /// <summary>The message shown when gpu-screen-recorder is needed but not installed.</summary>
    public static string MissingGsrMessage => F(
        "Clipping on Wayland and in Steam Game Mode needs gpu-screen-recorder, which isn't installed. Install the {0} package with your package manager, then switch clipping off and on.",
        GsrPackage);
}

/// <summary>What the installed gpu-screen-recorder supports, read from its own --help (flags differ between versions).</summary>
public sealed record GsrInfo(string Path, string Version, IReadOnlySet<string> Flags, bool Camera)
{
    public bool Has(string flag) => Flags.Contains(flag);

    /// <summary>Reads the flags out of the usage line ("[-ro &lt;output_directory&gt;]" …).</summary>
    public static GsrInfo Parse(string path, string version, string help)
    {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(help, @"(?<=[\[\s|])(-{1,2}[A-Za-z][A-Za-z0-9-]*)"))
            flags.Add(m.Groups[1].Value);
        // Camera sources ("screen|/dev/video0") arrived with v4l2 support.
        var camera = help.Contains("v4l2", StringComparison.OrdinalIgnoreCase);
        return new GsrInfo(path, version.Trim(), flags, camera);
    }

    private static GsrInfo? _cached;
    private static bool _probed;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>The installed gpu-screen-recorder (PATH, then /usr/bin), or null when there is none.</summary>
    public static async Task<GsrInfo?> FindAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_probed) return _cached;
            _probed = true;
            var path = ToolLocator.Find(CaptureBackends.GsrPackage);
            if (path is null) return null;
            var help = await RunAsync(path, "--help");
            var version = await RunAsync(path, "--version");
            _cached = help is null ? null : Parse(path, version ?? "", help);
            if (_cached is { } info) Log.Info($"gpu-screen-recorder {info.Version} at {info.Path}");
            return _cached;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Monitor names as gpu-screen-recorder knows them ("DP-1|2560x1440" lines).</summary>
    public async Task<IReadOnlyList<string>> ListMonitorsAsync()
    {
        var output = await RunAsync(Path, "--list-monitors");
        return ParseMonitors(output ?? "");
    }

    /// <summary>Sound devices as gpu-screen-recorder sees them ("default_output|Default output" lines), for the log.</summary>
    public async Task<IReadOnlyList<string>> ListAudioDevicesAsync()
    {
        if (!Has("--list-audio-devices")) return Array.Empty<string>();
        var output = await RunAsync(Path, "--list-audio-devices");
        return (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Contains('|') && !l.StartsWith("gsr", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static IReadOnlyList<string> ParseMonitors(string output) => output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => l.Split('|')).Where(p => p.Length == 2 && Regex.IsMatch(p[1], @"^\d+x\d+$"))
        .Select(p => p[0]).ToList();

    private static async Task<string?> RunAsync(string path, string arg)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var r = await ProcessRunner.RunAsync(path, new[] { arg }, null, cts.Token);
            return r.StdOut + "\n" + r.StdErr;
        }
        catch { return null; }
    }
}

/// <summary>Everything that decides the gpu-screen-recorder command line, so it can be built (and tested) without running it.</summary>
public sealed record GsrPlan(
    ClipSettings Clip,
    LinuxSession Session,
    GsrInfo Info,
    string ReplayDir,
    string SessionDir,
    string TokenFile,
    string? Monitor = null,
    string? Camera = null);

public static class GsrCommand
{
    /// <summary>gpu-screen-recorder's audio name for a device as Settings stores it.</summary>
    public static string AudioName(string device) => device switch
    {
        CaptureProbe.SystemAudio => "default_output",
        CaptureProbe.DefaultMicrophone => "default_input",
        _ => device,
    };

    /// <summary>How many seconds the replay buffer holds: the longest hotkey length, at least 5 s.</summary>
    public static int ReplaySeconds(ClipSettings c) => Math.Clamp(c.BufferSeconds, 5, 86400);

    /// <summary>The codec gpu-screen-recorder records in. Software encoding is H.264 only.</summary>
    public static string CodecFor(ClipSettings c) =>
        !c.HardwareEncoder ? "h264" : c.Codec is "hevc" or "av1" ? c.Codec : "h264";

    /// <summary>
    /// The replay-buffer command line. Saved replays go to <see cref="GsrPlan.ReplayDir"/> (SIGUSR1); with
    /// -ro, a session is a regular recording in <see cref="GsrPlan.SessionDir"/> started and stopped with
    /// SIGRTMIN, from the same encoder. Matroska, so a session cut short by a crash can still be read.
    /// Flags the installed version doesn't list in --help are left out.
    /// </summary>
    public static List<string> BuildArguments(GsrPlan p)
    {
        var c = p.Clip;
        var info = p.Info;
        var inv = CultureInfo.InvariantCulture;
        var a = new List<string>();
        void Opt(string flag, string value)
        {
            if (info.Has(flag)) a.AddRange(new[] { flag, value });
        }

        var portal = CaptureBackends.UsesPortal(p.Session);
        var source = portal ? "portal" : string.IsNullOrWhiteSpace(p.Monitor) ? "screen" : p.Monitor!;
        if (CameraSource(c, p.Camera, info) is { } camera) source += "|" + camera;
        a.AddRange(new[] { "-w", source });
        if (portal)
        {
            // The picker shows once; after that the token restores the same screen without asking.
            Opt("-restore-portal-session", "yes");
            Opt("-portal-session-token-filepath", p.TokenFile);
        }
        a.AddRange(new[] { "-c", "mkv" });
        a.AddRange(new[] { "-f", (c.Fps is 30 or 60 ? c.Fps : 60).ToString(inv) });
        Opt("-fm", "cfr"); // the editor and the library expect constant frame rate, like the ffmpeg capture
        var codec = CodecFor(c);
        a.AddRange(new[] { "-k", codec });
        if (!c.HardwareEncoder) Opt("-encoder", "cpu");
        else if (codec == "h264") Opt("-fallback-cpu-encoding", "yes");
        var kbps = Math.Clamp(c.BitrateMbps, 1, 100) * 1000;
        if (info.Has("-bm"))
        {
            // Constant bitrate keeps the replay buffer's memory use predictable, and matches the bitrate setting.
            a.AddRange(new[] { "-bm", "cbr", "-q", kbps.ToString(inv) });
        }
        else a.AddRange(new[] { "-q", "very_high" });
        if (c.Height > 0) Opt("-s", $"{c.Height * 4}x{c.Height}"); // fits within: the height is the limit
        Opt("-cursor", "yes");
        Opt("-keyint", "2");

        var audio = new[] { c.Audio1, c.Audio2 }.Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => AudioName(n!)).Distinct().ToList();
        if (audio.Count == 2 && !c.SeparateTracks) a.AddRange(new[] { "-a", audio[0] + "|" + audio[1] }); // one mixed track
        else foreach (var name in audio) a.AddRange(new[] { "-a", name }); // one track each
        if (audio.Count > 0)
        {
            a.AddRange(new[] { "-ac", "aac" });
            Opt("-ab", Math.Clamp(c.AudioBitrateKbps, 64, 320).ToString(inv));
        }

        a.AddRange(new[] { "-r", ReplaySeconds(c).ToString(inv) });
        Opt("-ro", p.SessionDir);
        a.AddRange(new[] { "-o", p.ReplayDir });
        return a;
    }

    /// <summary>The webcam as an extra capture source in the picked corner, or null without one (or without support).</summary>
    public static string? CameraSource(ClipSettings c, string? camera, GsrInfo info)
    {
        if (string.IsNullOrWhiteSpace(camera) || !info.Camera) return null;
        var device = CaptureProbe.CameraInput(camera);
        var size = Math.Clamp(c.CameraSize, 10, 50);
        var h = c.CameraCorner.EndsWith("left") ? "start" : "end";
        var v = c.CameraCorner.StartsWith("top") ? "start" : "end";
        return $"{device};halign={h};valign={v};width={size}%;height={size}%";
    }
}

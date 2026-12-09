using System.Globalization;
using System.Runtime.InteropServices;

namespace Pocket.Core;

/// <summary>Where the recorder is and what it can do.</summary>
/// <param name="Granted">Its gsr-kms-server helper may read the screen without asking for a password.</param>
public sealed record RecorderInfo(string Path, string Version, IReadOnlySet<string> Flags, bool Granted, string Source)
{
    public bool Has(string flag) => Flags.Contains(flag);

    /// <summary>Option names from --help, so newer flags are only used when this build knows them.</summary>
    public static IReadOnlySet<string> ParseFlags(string help)
    {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(help, @"(?<![\w-])(-[a-z][a-z0-9-]*)"))
        {
            flags.Add(m.Groups[1].Value);
        }
        return flags;
    }
}

/// <summary>
/// Finding the recorder (gpu-screen-recorder) and building its command lines.
///
/// Reading the screen in Game Mode goes through the kernel (KMS), and Linux only lets a program do
/// that with the "sys_admin" capability. The recorder keeps that in one tiny helper,
/// gsr-kms-server. The installer copies the bundled recorder to the data folder (so app updates
/// don't touch it) and asks for the password once to give that helper the capability. A
/// recorder the distribution installed itself (Bazzite, CachyOS...) usually has it already and is
/// used as is.
/// </summary>
public static class Recorder
{
    public const string Program = "gpu-screen-recorder";
    public const string Helper = "gsr-kms-server";

    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern nint getxattr(string path, string name, byte[]? value, nint size);

    /// <summary>True when the file carries file capabilities (security.capability) and its drive honours them.</summary>
    public static bool HasCapability(string file)
    {
        try
        {
            if (!File.Exists(file) || getxattr(file, "security.capability", null, 0) <= 0)
            {
                return false;
            }
            return !OnNoSuidMount(file, File.ReadAllText("/proc/mounts"));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Capabilities are ignored on drives mounted "nosuid": the longest mount point above the file decides.</summary>
    public static bool OnNoSuidMount(string file, string procMounts)
    {
        var best = "";
        var nosuid = false;
        foreach (var line in procMounts.Split('\n'))
        {
            var p = line.Split(' ');
            if (p.Length < 4)
            {
                continue;
            }
            var mount = p[1].Replace("\\040", " ");
            if ((file == mount || file.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal)) && mount.Length >= best.Length)
            {
                best = mount;
                nosuid = p[3].Split(',').Contains("nosuid");
            }
        }
        return nosuid;
    }

    /// <summary>Candidates, best first: the copy the installer set up, the system's own, the bundled one.</summary>
    public static IEnumerable<(string Path, string Source)> Candidates(AppPaths paths)
    {
        if (Environment.GetEnvironmentVariable("SAVEFILE_POCKET_RECORDER") is { Length: > 0 } env)
        {
            yield return (env, "SAVEFILE_POCKET_RECORDER");
        }
        yield return (System.IO.Path.Combine(paths.GrantedRecorderDir, Program), "set up by the installer");
        yield return (System.IO.Path.Combine("/var/lib/savefile-pocket/recorder", Program), "set up by the installer (system folder)");
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            yield return (System.IO.Path.Combine(dir, Program), "installed on the system");
        }
        if (MediaTools.ToolsDir is { } tools)
        {
            yield return (System.IO.Path.Combine(tools, Program), "bundled");
        }
    }

    /// <summary>The first recorder that may read the screen; failing that, the first that exists at all.</summary>
    public static async Task<RecorderInfo?> FindAsync(AppPaths paths)
    {
        (string Path, string Source)? fallback = null;
        var seen = new HashSet<string>();
        foreach (var c in Candidates(paths))
        {
            if (!seen.Add(c.Path) || !File.Exists(c.Path))
            {
                continue;
            }
            var helper = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(c.Path)!, Helper);
            var granted = HasCapability(helper) || Environment.GetEnvironmentVariable("SAVEFILE_POCKET_RECORDER_GRANTED") == "1";
            if (granted)
            {
                return await Describe(c.Path, c.Source, true);
            }
            fallback ??= c;
        }
        return fallback is { } f ? await Describe(f.Path, f.Source, false) : null;
    }

    private static async Task<RecorderInfo> Describe(string path, string source, bool granted)
    {
        var version = "";
        IReadOnlySet<string> flags = new HashSet<string>();
        try
        {
            version = (await MediaTools.RunAsync(path, ["--version"])).StdOut.Trim();
            var help = await MediaTools.RunAsync(path, ["--help"]);
            flags = RecorderInfo.ParseFlags(help.StdErr + help.StdOut);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            AppLog.Warn($"recorder {path}: {e.Message}");
        }
        return new RecorderInfo(path, version, flags, granted, source);
    }

    /// <summary>The built-in screen's size from the kernel's connector list (the first connected one), or 1280x800.</summary>
    public static (int Width, int Height) ScreenSize()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/sys/class/drm", "card*-*").OrderBy(d => d.Contains("eDP") || d.Contains("DSI") ? 0 : 1))
            {
                var status = System.IO.Path.Combine(dir, "status");
                var modes = System.IO.Path.Combine(dir, "modes");
                if (File.Exists(status) && File.ReadAllText(status).Trim() == "connected" && File.Exists(modes)
                    && File.ReadLines(modes).FirstOrDefault() is { } mode && mode.Split('x') is [var w, var h]
                    && int.TryParse(w, out var width) && int.TryParse(new string(h.TakeWhile(char.IsDigit).ToArray()), out var height))
                {
                    return (Math.Max(width, height), Math.Min(width, height));  // panels are often mounted sideways
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return (1280, 800);
    }

    /// <summary>Bitrate in kbit/s for a quality name at a picture size and rate: 800p60 "high" is 10 Mbit/s.</summary>
    public static int BitrateKbps(string quality, int width, int height, int fps)
    {
        var baseKbps = quality switch { "low" => 3500, "medium" => 6000, "ultra" => 16000, _ => 10000 };
        var scale = Math.Pow(Math.Clamp(width * (double)height / (1280 * 800), 0.5, 6), 0.75);
        var rate = fps <= 30 ? 0.65 : 1.0;
        return (int)Math.Round(baseKbps * scale * rate / 500) * 500;
    }

    public static string CodecFor(PocketSettings s) => s.Codec is "hevc" or "av1" ? s.Codec : "h264";

    /// <summary>
    /// The clip settings every device can do: H.264 at the screen's size, game sound on one track, a buffer that
    /// stays in memory. Used when the recorder won't start with the user's own choices.
    /// </summary>
    public static PocketSettings Safe(PocketSettings s) => s with
    {
        Codec = "h264", Height = 0, Fps = 60, Quality = s.Quality is "low" or "medium" ? s.Quality : "high",
        Microphone = false, SeparateTracks = false, ClipSeconds = Math.Min(s.ClipSeconds, 120),
    };

    /// <summary>On battery: half the frames and one step less bitrate, which is most of what the encoder costs.</summary>
    public static PocketSettings Lighter(PocketSettings s) => s with
    {
        Fps = Math.Min(s.Fps, 30),
        Quality = s.Quality switch { "ultra" => "high", "high" => "medium", _ => "low" },
    };

    /// <summary>What a change to must restart the recorder.</summary>
    public static string Signature(PocketSettings s) =>
        string.Join('|', s.Clipping, s.ClipSeconds, s.Fps, s.Quality, s.Height, s.Codec, s.GameSound, s.Microphone, s.SeparateTracks);

    /// <summary>
    /// The replay-buffer command line: the screen, the last <see cref="PocketSettings.ClipSeconds"/>
    /// seconds kept in memory, saved as a finished .mp4 into <paramref name="replayDir"/> on SIGUSR1.
    /// </summary>
    public static List<string> ReplayArguments(PocketSettings s, RecorderInfo info, string replayDir, (int Width, int Height) screen)
    {
        var inv = CultureInfo.InvariantCulture;
        var a = new List<string> { "-w", "screen", "-c", "mp4" };
        void Opt(string flag, string value)
        {
            if (info.Has(flag))
            {
                a.AddRange([flag, value]);
            }
        }
        var fps = s.Fps is 30 or 60 or 90 or 120 ? s.Fps : 60;
        a.AddRange(["-f", fps.ToString(inv)]);
        var codec = CodecFor(s);
        a.AddRange(["-k", codec]);
        if (codec == "h264")
        {
            Opt("-fallback-cpu-encoding", "yes");
        }
        var (w, h) = screen;
        if (s.Height > 0 && s.Height < h)
        {
            w = (int)Math.Round(w * (double)s.Height / h / 2) * 2;
            h = s.Height;
            Opt("-s", $"{w}x{h}");
        }
        var kbps = BitrateKbps(s.Quality, w, h, fps);
        if (info.Has("-bm"))
        {
            // Constant bitrate: the buffer's memory use is known up front (seconds x bitrate).
            a.AddRange(["-bm", "cbr", "-q", kbps.ToString(inv)]);
        }
        else
        {
            a.AddRange(["-q", s.Quality == "medium" ? "high" : "very_high"]);
        }
        var audio = new List<string>();
        if (s.GameSound)
        {
            audio.Add("default_output");
        }
        if (s.Microphone)
        {
            audio.Add("default_input");
        }
        if (audio.Count == 2 && !s.SeparateTracks)
        {
            a.AddRange(["-a", "default_output|default_input"]);
        }
        else
        {
            foreach (var name in audio)
            {
                a.AddRange(["-a", name]);
            }
        }
        if (audio.Count > 0)
        {
            a.AddRange(["-ac", "aac"]);
            Opt("-ab", "160");
        }
        var seconds = Math.Clamp(s.ClipSeconds, 5, 1200);
        a.AddRange(["-r", seconds.ToString(inv)]);
        // Long buffers would hold hundreds of MB of RAM a game may want: past three minutes they go to disk.
        if (seconds * (long)kbps / 8 > 300_000)
        {
            Opt("-replay-storage", "disk");
        }
        a.AddRange(["-o", replayDir]);
        return a;
    }

    /// <summary>
    /// Points the recorder at the compositor that is running now. A background service doesn't inherit this: in
    /// Game Mode the Wayland socket is "gamescope-0", in Desktop Mode "wayland-0", and the session's own
    /// environment may still name the one from before a mode switch. The recorder itself only tries "wayland-0".
    /// Returns what it chose ("wayland gamescope-0", "x11 :0"), or null when no screen is up yet.
    /// </summary>
    public static string? PointAtScreen(string? runtimeDir = null)
    {
        runtimeDir ??= Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtimeDir))
        {
            runtimeDir = "/run/user/" + geteuid();
        }
        var sockets = new List<string>();
        try
        {
            if (Directory.Exists(runtimeDir))
            {
                var names = Directory.EnumerateFiles(runtimeDir).Select(System.IO.Path.GetFileName).OfType<string>().Where(n => !n.EndsWith(".lock", StringComparison.Ordinal)).ToList();
                // A desktop's own compositor first (a game there may run in a nested gamescope), then Game Mode's gamescope.
                sockets.AddRange(names.Where(n => n.StartsWith("wayland-", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
                sockets.AddRange(names.Where(n => n.StartsWith("gamescope-", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        foreach (var name in sockets)
        {
            if (Listening(System.IO.Path.Combine(runtimeDir, name)))
            {
                Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtimeDir);
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", name);
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !XListening(Environment.GetEnvironmentVariable("DISPLAY")!))
                {
                    Environment.SetEnvironmentVariable("DISPLAY", FirstX() ?? ":0");
                }
                return "wayland " + name;
            }
        }
        // No Wayland compositor: a plain X11 session.
        var x = Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } d && XListening(d) ? d : FirstX();
        if (x != null)
        {
            Environment.SetEnvironmentVariable("DISPLAY", x);
            return "x11 " + x;
        }
        return null;
    }

    private static bool XListening(string display)
    {
        var colon = display.LastIndexOf(':');
        var number = colon >= 0 ? display[(colon + 1)..].Split('.')[0] : "";
        return number.Length > 0 && Listening("/tmp/.X11-unix/X" + number);
    }

    private static string? FirstX()
    {
        try
        {
            return Directory.Exists("/tmp/.X11-unix")
                ? Directory.EnumerateFiles("/tmp/.X11-unix", "X*").OrderBy(f => f, StringComparer.Ordinal).Where(Listening).Select(f => ":" + System.IO.Path.GetFileName(f)[1..]).FirstOrDefault()
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Is somebody answering on this Unix socket? (A crashed compositor leaves its socket file behind.)</summary>
    public static bool Listening(string socketPath)
    {
        try
        {
            using var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            s.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
            return true;
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern uint geteuid();

    /// <summary>One picture of the screen, now.</summary>
    public static List<string> ScreenshotArguments(string file) => ["-w", "screen", "-o", file];

    /// <summary>Megabytes of memory the replay buffer holds.</summary>
    public static int BufferMegabytes(PocketSettings s, (int Width, int Height) screen)
    {
        var (w, h) = screen;
        if (s.Height > 0 && s.Height < h)
        {
            w = w * s.Height / h;
            h = s.Height;
        }
        return (int)(Math.Clamp(s.ClipSeconds, 5, 1200) * (long)BitrateKbps(s.Quality, w, h, s.Fps) / 8 / 1000);
    }
}

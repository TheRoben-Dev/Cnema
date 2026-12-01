using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Cnema.Services;

/// <summary>What the Linux sound server (PulseAudio, or PipeWire through pipewire-pulse) reports.</summary>
public sealed record LinuxAudioInfo(
    bool PactlFound,
    bool ServerReachable,
    string? Server,
    string? DefaultSink,
    string? DefaultSource,
    IReadOnlyList<string> Sources)
{
    /// <summary>The monitor of the default output: what "System audio" records. Null when the server doesn't list it.</summary>
    public string? DefaultMonitor =>
        DefaultSink is { Length: > 0 } sink && Sources.Contains(sink + ".monitor") ? sink + ".monitor" : null;

    /// <summary>PipeWire/PulseAudio fall back to a fake sink when no real playback device is set up.</summary>
    public bool DummyOutput => DefaultSink is "auto_null" or "auto-null" || (DefaultSink?.StartsWith("auto_null", StringComparison.Ordinal) ?? false);

    /// <summary>Plain words for a setup that can't record what you hear, or null when it looks fine (or can't be told).</summary>
    public string? Problem
    {
        get
        {
            if (!PactlFound) return null; // nothing to go on: pactl is an optional tool
            if (!ServerReachable)
                return T("Savefile can't reach your sound server, so clips can't record sound. On PipeWire, install and start pipewire-pulse (it lets apps record sound), then switch clipping off and on.");
            if (DummyOutput)
                return T("Your system plays sound through \"Dummy Output\", so there's nothing to record. Pick your real speakers or headset in your desktop's sound settings, then switch clipping off and on.");
            if (string.IsNullOrEmpty(DefaultSink))
                return T("Your system has no default sound output, so System audio has nothing to record. Pick your speakers or headset in your desktop's sound settings.");
            return null;
        }
    }

    /// <summary>One line for the diagnostics.</summary>
    public string Describe() => !PactlFound
        ? "Sound server: pactl not installed (can't check)"
        : !ServerReachable
            ? "Sound server: NOT REACHABLE"
            : $"Sound server: {Server ?? "?"}; default output={DefaultSink ?? "-"} monitor={(DefaultMonitor is null ? "MISSING" : "ok")}; " +
              $"default input={DefaultSource ?? "-"}; {Sources.Count} sources ({Sources.Count(s => s.EndsWith(".monitor", StringComparison.Ordinal))} monitors)";
}

/// <summary>How a saved clip sounds: its audio tracks and how loud the loudest one gets.</summary>
public sealed record ClipSound(int Tracks, double? MaxDb)
{
    /// <summary>Digital silence: ffmpeg reports about -91 dB for all-zero samples.</summary>
    public bool Silent => Tracks > 0 && MaxDb is { } db && db <= -85;
}

/// <summary>
/// Linux sound for clips. Both capture backends record "System audio" from the default output's monitor
/// (gpu-screen-recorder's default_output, ffmpeg's @DEFAULT_MONITOR@), so a missing sound server or a Dummy
/// Output means silent clips with no error at all. This checks for that up front and checks saved clips after.
/// </summary>
public static class LinuxAudio
{
    /// <summary>Reads "pactl info" and "pactl list short sources" (run in the C locale: pactl translates its labels).</summary>
    public static LinuxAudioInfo Parse(string? info, string? sources, bool pactlFound)
    {
        if (!pactlFound) return new LinuxAudioInfo(false, false, null, null, null, Array.Empty<string>());
        if (info is null || !info.Contains("Server Name:", StringComparison.Ordinal))
            return new LinuxAudioInfo(true, false, null, null, null, Array.Empty<string>());
        string? Field(string name)
        {
            var m = Regex.Match(info, $@"^{Regex.Escape(name)}:\s*(.*?)\s*$", RegexOptions.Multiline);
            return m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null;
        }
        var list = (sources ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t')).Where(c => c.Length > 1).Select(c => c[1].Trim()).Where(n => n.Length > 0).ToList();
        return new LinuxAudioInfo(true, true, Field("Server Name"), Field("Default Sink"), Field("Default Source"), list);
    }

    public static async Task<LinuxAudioInfo> ProbeAsync()
    {
        var pactl = ToolLocator.Find("pactl");
        if (pactl is null) return Parse(null, null, false);
        var info = await RunCAsync(pactl, "info");
        var sources = info is null ? null : await RunCAsync(pactl, "list", "short", "sources");
        return Parse(info, sources, true);
    }

    /// <summary>Checks the setup before capture starts, logs what it found and returns a note for the card (or null).</summary>
    public static async Task<string?> PreflightAsync(ClipSettings c)
    {
        if (!OperatingSystem.IsLinux() || !WantsSound(c)) return null;
        var info = await ProbeAsync();
        Log.Info("Clips: " + info.Describe());
        var system = c.Audio1 == CaptureProbe.SystemAudio || c.Audio2 == CaptureProbe.SystemAudio;
        // A missing server breaks microphones too; Dummy Output and no default output only matter for System audio.
        if (!info.ServerReachable) return info.Problem;
        return system ? info.Problem : null;
    }

    public static bool WantsSound(ClipSettings c) => !string.IsNullOrWhiteSpace(c.Audio1) || !string.IsNullOrWhiteSpace(c.Audio2);

    /// <summary>"max_volume: -91.0 dB" from ffmpeg's volumedetect.</summary>
    public static double? ParseMaxVolume(string stderr)
    {
        var m = Regex.Match(stderr, @"max_volume:\s*(-?(?:\d+(?:\.\d+)?|inf))\s*dB");
        if (!m.Success) return null;
        return m.Groups[1].Value == "-inf" ? -200 : double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The number of audio streams in ffmpeg's listing of a file.</summary>
    public static int CountAudioStreams(string stderr) =>
        Regex.Matches(stderr, @"^\s*Stream #\d+:\d+.*?: Audio:", RegexOptions.Multiline).Count;

    /// <summary>Decodes the clip's sound (no picture) and measures the loudest track. Null when it couldn't be checked.</summary>
    public static async Task<ClipSound?> CheckClipAsync(string path)
    {
        if (ToolLocator.Ffmpeg is not { } ffmpeg || !File.Exists(path)) return null;
        try
        {
            using var cts = new CancellationTokenSource();
            BackgroundHold.CancelAfterActive(cts, TimeSpan.FromSeconds(60));
            var listing = await ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-i", path }, null, cts.Token, background: true);
            var tracks = CountAudioStreams(listing.StdErr);
            if (tracks == 0) return new ClipSound(0, null);
            double? loudest = null;
            for (var i = 0; i < Math.Min(tracks, 2); i++)
            {
                var r = await ProcessRunner.RunAsync(ffmpeg, new[]
                {
                    "-hide_banner", "-nostats", "-i", path, "-map", $"0:a:{i}", "-af", "volumedetect", "-f", "null", "-",
                }, null, cts.Token, background: true);
                if (ParseMaxVolume(r.StdErr) is { } db) loudest = loudest is { } l ? Math.Max(l, db) : db;
            }
            return new ClipSound(tracks, loudest);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            Log.Warn($"Clips: couldn't check a clip's sound: {ex.Message}");
            return null;
        }
    }

    /// <summary>pactl with its labels untranslated, so "Default Sink:" can be read on a Swedish desktop too.</summary>
    private static async Task<string?> RunCAsync(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["LC_ALL"] = "C";
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var output = p.StandardOutput.ReadToEndAsync(cts.Token);
            _ = p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode == 0 ? await output : null;
        }
        catch
        {
            return null;
        }
    }
}

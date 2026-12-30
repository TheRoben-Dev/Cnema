using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pocket.Core;

/// <summary>
/// The bundled ffmpeg, used only while the gallery is open or a clip is being saved: reading a
/// clip's length, making thumbnails and the trimmer's film strip, and trimming.
/// </summary>
public static class MediaTools
{
    private static string? _ffmpeg;

    /// <summary>The folder with the bundled helper programs: SAVEFILE_POCKET_TOOLS, tools/ next to the app, then PATH.</summary>
    public static string? ToolsDir
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("SAVEFILE_POCKET_TOOLS");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
            {
                return env;
            }
            var exe = Environment.ProcessPath is { } p ? Path.GetDirectoryName(p) : null;
            foreach (var dir in new[] { exe, AppContext.BaseDirectory })
            {
                if (dir != null && Directory.Exists(Path.Combine(dir, "tools")))
                {
                    return Path.Combine(dir, "tools");
                }
            }
            return null;
        }
    }

    public static string? Find(string program)
    {
        if (OperatingSystem.IsWindows() && !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            program += ".exe";
        }
        if (ToolsDir is { } t && File.Exists(Path.Combine(t, program)))
        {
            return Path.Combine(t, program);
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var f = Path.Combine(dir, program);
            if (File.Exists(f))
            {
                return f;
            }
        }
        return null;
    }

    public static string? Ffmpeg => _ffmpeg ??= Find("ffmpeg");

    public sealed record Result(int ExitCode, string StdOut, string StdErr);

    public static async Task<Result> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct = default, Action<string>? onErrLine = null, bool lowPriority = false)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        using var p = new Process { StartInfo = psi };
        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                onErrLine?.Invoke(e.Data);
                lock (err)
                {
                    if (err.Length < 16000)
                    {
                        err.AppendLine(e.Data);
                    }
                }
            }
        };
        p.Start();
        if (lowPriority)
        {
            try
            {
                p.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
        p.StandardInput.Close();
        p.BeginErrorReadLine();
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            throw;
        }
        string o;
        try
        {
            o = await stdout;
        }
        catch (OperationCanceledException)
        {
            o = "";
        }
        lock (err)
        {
            return new Result(p.ExitCode, o, err.ToString());
        }
    }

    private static string S(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Length in seconds and picture size, read from ffmpeg's banner (no ffprobe shipped). Null when it isn't a video.</summary>
    public static async Task<(double Seconds, int Width, int Height, double Fps)?> ProbeAsync(string file, CancellationToken ct = default)
    {
        if (Ffmpeg == null)
        {
            return null;
        }
        var r = await RunAsync(Ffmpeg, ["-hide_banner", "-i", file], ct);
        return ParseProbe(r.StdErr);
    }

    public static (double Seconds, int Width, int Height, double Fps)? ParseProbe(string banner)
    {
        var d = Regex.Match(banner, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        if (!d.Success)
        {
            return null;
        }
        var seconds = int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(d.Groups[2].Value, CultureInfo.InvariantCulture) * 60
            + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
        var v = Regex.Match(banner, @"Video:.*?[, ](\d{2,5})x(\d{2,5})");
        var f = Regex.Match(banner, @"([\d.]+)\s*fps");
        return (seconds,
            v.Success ? int.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            v.Success ? int.Parse(v.Groups[2].Value, CultureInfo.InvariantCulture) : 0,
            f.Success && double.TryParse(f.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps) ? fps : 0);
    }

    /// <summary>A stable cache name for a file as it is now (path, size and date).</summary>
    public static string CacheKey(string file, long size, DateTime modified)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes($"{file}|{size}|{modified.ToUniversalTime().Ticks}"));
        return Convert.ToHexString(hash)[..20].ToLowerInvariant();
    }

    /// <summary>Makes a 480 px wide JPEG from a moment a little into the clip. Returns false if ffmpeg couldn't.</summary>
    public static async Task<bool> ThumbnailAsync(string file, string output, double atSeconds, int width = 480, CancellationToken ct = default)
    {
        if (Ffmpeg == null)
        {
            return false;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var tmp = output + ".tmp.jpg";
        var r = await RunAsync(Ffmpeg,
            ["-hide_banner", "-loglevel", "error", "-y", "-ss", S(Math.Max(0, atSeconds)), "-i", file, "-frames:v", "1",
             "-vf", $"scale={width}:-2:flags=bilinear", "-q:v", "4", tmp], ct, lowPriority: true);
        if (r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            TryDelete(tmp);
            return false;
        }
        File.Move(tmp, output, overwrite: true);
        return true;
    }

    /// <summary>The trimmer's film strip: <paramref name="count"/> small frames side by side in one JPEG.</summary>
    public static async Task<bool> FilmStripAsync(string file, string output, double duration, int count = 16, int tileWidth = 160, CancellationToken ct = default)
    {
        if (Ffmpeg == null || duration <= 0)
        {
            return false;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var tmp = output + ".tmp.jpg";
        var every = Math.Max(0.04, duration / count);
        var r = await RunAsync(Ffmpeg,
            ["-hide_banner", "-loglevel", "error", "-y", "-skip_frame", "nokey", "-i", file,
             "-vf", $"tpad=stop_mode=clone:stop_duration={S(every * 3)},fps=1/{S(every)}:start_time=0,scale={tileWidth}:{tileWidth * 9 / 16}:force_original_aspect_ratio=increase,crop={tileWidth}:{tileWidth * 9 / 16},tile={count}x1",
             "-frames:v", "1", "-q:v", "5", tmp], ct, lowPriority: true);
        if (r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            // Sparse keyframes (or a codec that can't skip): decode everything instead.
            r = await RunAsync(Ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-y", "-i", file,
                 "-vf", $"tpad=stop_mode=clone:stop_duration={S(every * 3)},fps=1/{S(every)},scale={tileWidth}:{tileWidth * 9 / 16}:force_original_aspect_ratio=increase,crop={tileWidth}:{tileWidth * 9 / 16},tile={count}x1",
                 "-frames:v", "1", "-q:v", "5", tmp], ct, lowPriority: true);
        }
        if (r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            TryDelete(tmp);
            return false;
        }
        File.Move(tmp, output, overwrite: true);
        return true;
    }

    /// <summary>
    /// Cuts [start, end) out of a clip into <paramref name="output"/>, exact to the frame: the
    /// picture is encoded again (on the GPU when it can, else x264), the sound is copied. Short
    /// clips make this a matter of seconds.
    /// </summary>
    public static async Task TrimAsync(string file, string output, double start, double end, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (Ffmpeg == null)
        {
            throw new InvalidOperationException("ffmpeg, which trims clips, wasn't found next to the app.");
        }
        var length = Math.Max(0.1, end - start);
        var tmp = Path.Combine(Path.GetDirectoryName(output)!, "." + Path.GetFileNameWithoutExtension(output) + ".part.mp4");
        void OnLine(string line)
        {
            var m = Regex.Match(line, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (m.Success)
            {
                var t = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                    + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                progress?.Report(Math.Clamp(t / length, 0, 1));
            }
        }
        List<string> Args(bool gpu)
        {
            var a = new List<string> { "-hide_banner", "-y", "-stats" };
            if (gpu)
            {
                a.AddRange(["-vaapi_device", "/dev/dri/renderD128"]);
            }
            a.AddRange(["-ss", S(start), "-i", file, "-t", S(length), "-map", "0:v:0", "-map", "0:a?"]);
            if (gpu)
            {
                a.AddRange(["-vf", "format=nv12,hwupload", "-c:v", "h264_vaapi", "-qp", "20"]);
            }
            else
            {
                a.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p"]);
            }
            // Sound is encoded again too: a copied AAC track starts on its own frame grid and drifts a few ms.
            a.AddRange(["-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-f", "mp4", tmp]);
            return a;
        }
        try
        {
            var gpu = File.Exists("/dev/dri/renderD128") && Environment.GetEnvironmentVariable("SAVEFILE_POCKET_SW_ENCODE") != "1";
            var r = gpu ? await RunAsync(Ffmpeg, Args(true), ct, OnLine) : null;
            if (r is not { ExitCode: 0 } || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
            {
                if (r != null)
                {
                    AppLog.Info("trim: the GPU encoder didn't take it, using x264: " + LastLine(r.StdErr));
                }
                r = await RunAsync(Ffmpeg, Args(false), ct, OnLine);
            }
            if (r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
            {
                throw new InvalidOperationException("The clip couldn't be trimmed: " + LastLine(r.StdErr));
            }
            File.Move(tmp, output, overwrite: true);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    /// <summary>
    /// How to fit a clip into a size limit (Discord's 10 MB, or 50 with Nitro): what is left for the picture
    /// after the sound, and a picture size and frame rate that still look decent at that bitrate.
    /// Null when the clip is too long to be worth watching at that size.
    /// </summary>
    public static (int VideoKbps, int AudioKbps, int Height, int Fps)? ShrinkPlan(long limitBytes, double seconds, int sourceHeight)
    {
        if (seconds <= 0 || limitBytes <= 0)
        {
            return null;
        }
        // A few percent stay free for the container and for the encoder missing its target.
        var total = limitBytes * 8 / 1000.0 / seconds * 0.93;
        var audio = total >= 1500 ? 128 : total >= 600 ? 96 : 64;
        var video = (int)(total - audio);
        if (video < 180)
        {
            return null;
        }
        var height = video >= 4500 ? 1080 : video >= 1800 ? 720 : video >= 800 ? 540 : 360;
        if (sourceHeight > 0)
        {
            height = Math.Min(height, sourceHeight);
        }
        return (video, audio, height / 2 * 2, video >= 2500 ? 60 : 30);
    }

    /// <summary>
    /// A copy of a clip that fits under <paramref name="limitBytes"/>, for sharing where files are capped.
    /// A clip that already fits is copied as it is. Runs only when asked for, from the gallery.
    /// </summary>
    public static async Task ShrinkAsync(string file, string output, long limitBytes, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (new FileInfo(file).Length <= limitBytes)
        {
            File.Copy(file, output, overwrite: true);
            return;
        }
        if (Ffmpeg == null)
        {
            throw new InvalidOperationException("ffmpeg, which makes the smaller copy, wasn't found next to the app.");
        }
        var probe = await ProbeAsync(file, ct) ?? throw new InvalidOperationException("The clip couldn't be read.");
        var plan = ShrinkPlan(limitBytes, probe.Seconds, probe.Height)
            ?? throw new InvalidOperationException("This clip is too long to fit. Trim it first.");
        var tmp = Path.Combine(Path.GetDirectoryName(output)!, "." + Path.GetFileNameWithoutExtension(output) + ".part.mp4");
        try
        {
            var video = plan.VideoKbps;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var done = attempt;
                void OnLine(string line)
                {
                    var m = Regex.Match(line, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                    if (m.Success)
                    {
                        var t = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                            + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                        progress?.Report(Math.Clamp(t / probe.Seconds, 0, 1));
                    }
                }
                var fps = probe.Fps > 0 ? Math.Min(plan.Fps, Math.Round(probe.Fps)) : plan.Fps;
                var r = await RunAsync(Ffmpeg,
                    ["-hide_banner", "-y", "-stats", "-i", file, "-map", "0:v:0", "-map", "0:a:0?",
                     "-vf", $"scale=-2:{plan.Height}:flags=bicubic,fps={S(fps)}", "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p",
                     "-b:v", video + "k", "-maxrate", (int)(video * 1.25) + "k", "-bufsize", video * 2 + "k",
                     "-c:a", "aac", "-b:a", plan.AudioKbps + "k", "-ac", "2", "-movflags", "+faststart", "-f", "mp4", tmp], ct, OnLine, lowPriority: true);
                if (r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
                {
                    throw new InvalidOperationException("The smaller copy couldn't be made: " + LastLine(r.StdErr));
                }
                if (new FileInfo(tmp).Length <= limitBytes)
                {
                    File.Move(tmp, output, overwrite: true);
                    return;
                }
                // Over by a little (busy pictures overshoot): once more with less.
                video = (int)(video * 0.88 * limitBytes / new FileInfo(tmp).Length);
            }
            throw new InvalidOperationException("The copy stayed over the limit. Trim the clip first.");
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    public static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => !l.StartsWith("frame=", StringComparison.Ordinal)) ?? "";

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

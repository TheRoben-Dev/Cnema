using System.Globalization;

namespace Cnema.Services;

/// <summary>
/// The last check on a clip that was just joined from the replay buffer: is it about as long as was asked for?
/// The join trusts the buffer's pieces to be 2 seconds long with timestamps that follow on from each other. When
/// a recorder breaks that (seen on Windows: a 30-second clip that claims to be as long as the capture has been
/// running), the clip is put right here instead of landing in the library like that.
/// </summary>
public static class ClipLength
{
    /// <summary>One stream of the joined file: how many packets it has and the seconds they span.</summary>
    public sealed record Track(bool Video, int Packets, double First, double Last, IReadOnlyList<string> Jumps);

    public enum Repair { None, Timestamps, Trim }

    /// <summary>The longest a clip of <paramref name="seconds"/> can fairly come out: a piece more at each end, and a little slack.</summary>
    public static double Longest(int seconds) => Math.Max(5, seconds) + FfmpegCapture.SegmentSeconds * 2 + 2;

    /// <summary>
    /// What to do about a clip lasting <paramref name="duration"/> seconds. The capture writes a constant frame
    /// rate, so the frame count says how much was really recorded: about the right number of frames means only the
    /// timestamps are wrong; many more means the pieces themselves were too long and the end has to be cut out.
    /// </summary>
    public static Repair Decide(double duration, int seconds, int videoFrames, int fps)
    {
        if (duration <= Longest(seconds)) return Repair.None;
        return videoFrames > 0 && videoFrames <= Longest(seconds) * fps ? Repair.Timestamps : Repair.Trim;
    }

    /// <summary>
    /// Checks <paramref name="file"/> and repairs it in place when it is too long. False when it needed a repair
    /// that didn't work: the file is then left as it was, because a clip that is too long still beats no clip.
    /// </summary>
    public static async Task<bool> EnsureAsync(string ffmpeg, string file, int seconds, int fps, string encoder, int bitrateMbps, CancellationToken ct = default)
    {
        if (await DurationAsync(ffmpeg, file, ct) is not { } duration || duration <= Longest(seconds)) return true;
        var tracks = await TracksAsync(ffmpeg, file, ct);
        Log.Warn($"Clip came out {duration:0.0} s long instead of {seconds} s: " + string.Join("; ", tracks.Select(t =>
            $"{(t.Video ? "video" : "sound")} {t.Packets} packets, {t.First:0.00} to {t.Last:0.00} s, jumps [{string.Join(" ", t.Jumps)}]")));
        var repair = Decide(duration, seconds, tracks.FirstOrDefault(t => t.Video)?.Packets ?? 0, fps);
        var output = Path.Combine(Path.GetDirectoryName(file)!, "repaired.mp4");
        try
        {
            var r = await ProcessRunner.RunAsync(ffmpeg, Arguments(repair, file, output, duration, seconds, fps, encoder, bitrateMbps), ct: ct);
            var now = r.ExitCode == 0 && File.Exists(output) ? await DurationAsync(ffmpeg, output, ct) : null;
            if (now is not { } fixedLength || fixedLength < 1 || fixedLength > Longest(seconds))
            {
                Log.Warn($"Repairing the clip ({repair}) didn't work: {now?.ToString("0.0", CultureInfo.InvariantCulture) ?? "no"} s {r.StdErr}");
                return false;
            }
            File.Move(output, file, overwrite: true);
            Log.Info($"Clip repaired ({repair}): {fixedLength:0.0} s");
            return true;
        }
        finally
        {
            try { File.Delete(output); } catch { /* cache folder */ }
        }
    }

    public static List<string> Arguments(Repair repair, string input, string output, double duration, int seconds, int fps, string encoder, int bitrateMbps)
    {
        var inv = CultureInfo.InvariantCulture;
        var a = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
        if (repair == Repair.Trim) a.AddRange(new[] { "-ss", Math.Max(0, duration - seconds).ToString("0.###", inv) });
        a.AddRange(new[] { "-i", input, "-map", "0" });
        if (repair == Repair.Trim)
            // Cutting anywhere but on a keyframe needs a new encode of the picture; the sound is copied. QuickTime wants hvc1.
            a.AddRange(new[] { "-c:a", "copy", "-c:v", encoder, "-b:v", Math.Clamp(bitrateMbps, 1, 100) + "M",
                "-tag:v", encoder.StartsWith("hevc") ? "hvc1" : encoder.StartsWith("av1") ? "av01" : "avc1" });
        else
            // Every frame and sound packet gets the time its place in the file gives it.
            a.AddRange(new[]
            {
                "-c", "copy",
                "-bsf:v", $"setts=dts=N/({fps.ToString(inv)}*TB):pts=N/({fps.ToString(inv)}*TB)+PTS-DTS:duration=1/({fps.ToString(inv)}*TB)",
                "-bsf:a", "setts=ts=N*1024/(SR*TB):duration=1024/(SR*TB)",
            });
        a.AddRange(new[] { "-movflags", "+faststart", "-f", "mp4", output });
        return a;
    }

    private static async Task<double?> DurationAsync(string ffmpeg, string file, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-i", file }, ct: ct);
        var m = System.Text.RegularExpressions.Regex.Match(r.StdErr, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
        return m.Success
            ? int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)
            : null;
    }

    private static async Task<IReadOnlyList<Track>> TracksAsync(string ffmpeg, string file, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg, new[] { "-v", "error", "-i", file, "-map", "0", "-c", "copy", "-f", "framecrc", "-" }, ct: ct);
        return ParseTracks(r.StdOut);
    }

    /// <summary>Reads ffmpeg's framecrc listing ("stream, dts, pts, duration, size, crc", after "#tb" and "#media_type" lines).</summary>
    public static IReadOnlyList<Track> ParseTracks(string framecrc)
    {
        var inv = CultureInfo.InvariantCulture;
        var tb = new Dictionary<int, double>();
        var video = new HashSet<int>();
        var seen = new SortedDictionary<int, (int N, double First, double Last, List<string> Jumps)>();
        foreach (var line in framecrc.Split('\n'))
        {
            if (line.StartsWith("#tb ") && line[4..].Split(':', '/') is { Length: 3 } t)
                tb[int.Parse(t[0], inv)] = double.Parse(t[1], inv) / double.Parse(t[2], inv);
            else if (line.StartsWith("#media_type ") && line.Contains("video") && line[12..].Split(':') is { Length: 2 } m)
                video.Add(int.Parse(m[0], inv));
            else if (line.Length > 0 && char.IsAsciiDigit(line[0]) && line.Split(',') is { Length: >= 3 } f
                     && int.TryParse(f[0], out var i) && long.TryParse(f[1], out var dts) && tb.TryGetValue(i, out var unit))
            {
                var at = dts * unit;
                var s = seen.TryGetValue(i, out var had) ? had : (N: 0, First: at, Last: at, Jumps: new List<string>());
                if (Math.Abs(at - s.Last) > 1 && s.Jumps.Count < 5) s.Jumps.Add($"{s.Last.ToString("0.00", inv)}->{at.ToString("0.00", inv)}");
                seen[i] = (s.N + 1, s.First, at, s.Jumps);
            }
        }
        return seen.Select(s => new Track(video.Contains(s.Key), s.Value.N, s.Value.First, s.Value.Last, s.Value.Jumps)).ToList();
    }
}

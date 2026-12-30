using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

public class ClipLengthTests
{
    [Theory]
    [InlineData(32, 30, 1920, ClipLength.Repair.None)]
    [InlineData(752, 30, 1920, ClipLength.Repair.Timestamps)] // half a minute of frames that claims to be 12 minutes
    [InlineData(752, 30, 45120, ClipLength.Repair.Trim)]      // really 12 minutes of frames
    [InlineData(752, 30, 0, ClipLength.Repair.Trim)]
    public void DecidesFromTheFramesThatWereRecorded(double duration, int seconds, int frames, ClipLength.Repair expected) =>
        Assert.Equal(expected, ClipLength.Decide(duration, seconds, frames, 60));

    [Fact]
    public void ReadsTracksAndTheirJumps()
    {
        var tracks = ClipLength.ParseTracks("#tb 0: 1/90000\n#media_type 0: video\n#tb 1: 1/48000\n#media_type 1: audio\n" +
                                            "0,          0,          0,     1500,     10, 0x1\n0,   64800000,   64800000,     1500,     10, 0x1\n1,          0,          0,     1024,     10, 0x1\n");
        Assert.Equal(2, tracks.Count);
        Assert.True(tracks[0].Video);
        Assert.Equal((2, 720.0), (tracks[0].Packets, tracks[0].Last));
        Assert.Equal(["0.00->720.00"], tracks[0].Jumps);
        Assert.False(tracks[1].Video);
    }

    [Theory]
    [InlineData(true)]  // the last piece's timestamps count from the start of the capture
    [InlineData(false)] // the buffer gave far more than was asked for
    public async Task RepairsAClipThatIsTooLong(bool wrongTimestamps)
    {
        if (ToolLocator.Ffmpeg is not { } ffmpeg) return; // the build machine has one; a bare checkout may not
        var dir = Directory.CreateTempSubdirectory("savefile-length").FullName;
        try
        {
            var file = Path.Combine(dir, "saving.mp4");
            var source = wrongTimestamps ? 8 : 40;
            var args = new List<string>
            {
                "-y", "-v", "error", "-f", "lavfi", "-i", $"testsrc2=s=320x180:r=30:d={source}", "-f", "lavfi", "-i", $"sine=r=48000:d={source}",
                "-c:v", "libx264", "-preset", "ultrafast", "-bf", "2", "-g", "60", "-c:a", "aac", "-ac", "2",
            };
            if (wrongTimestamps)
                args.AddRange(["-bsf:v", "setts=pts=PTS+gte(N\\,180)*720/TB:dts=DTS+gte(N\\,180)*720/TB", "-bsf:a", "setts=ts=TS+gte(N\\,282)*720/TB"]);
            args.Add(file);
            var made = await ProcessRunner.RunAsync(ffmpeg, args);
            Assert.True(made.ExitCode == 0, made.StdErr);
            Assert.True(await Seconds(ffmpeg, file) > 30);

            Assert.True(await ClipLength.EnsureAsync(ffmpeg, file, 8, 30, "libx264", 2));

            Assert.InRange(await Seconds(ffmpeg, file), 7.5, 9);
            Assert.False(File.Exists(Path.Combine(dir, "repaired.mp4")));
            // Still plays from start to end, with its sound.
            var played = await ProcessRunner.RunAsync(ffmpeg, ["-v", "error", "-i", file, "-map", "0:v", "-map", "0:a", "-f", "null", "-"]);
            Assert.True(played.ExitCode == 0 && played.StdErr.Trim().Length == 0, played.StdErr);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task<double> Seconds(string ffmpeg, string file)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-i", file]);
        var m = System.Text.RegularExpressions.Regex.Match(r.StdErr, @"Duration: (\d+):(\d+):(\d+)\.(\d+)");
        Assert.True(m.Success, r.StdErr);
        return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value) + int.Parse(m.Groups[4].Value) / 100.0;
    }
}

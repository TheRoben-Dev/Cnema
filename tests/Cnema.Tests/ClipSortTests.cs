using System.Text.Json;
using Cnema.Models;
using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

public class ClipSortTests
{
    private static readonly DateTime Mtime = new(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Clip 2026-03-04 21-14-03.mp4", "2026-03-04 21:14:03")]                    // Savefile, OBS
    [InlineData("Clip 2026-03-04 21-14-03 (trimmed).mp4", "2026-03-04 21:14:03")]
    [InlineData("Destiny 2 2026.03.04 - 21.14.03.04.DVR.mp4", "2026-03-04 21:14:03")]      // ShadowPlay
    [InlineData("clip_730_20260304_211403.mp4", "2026-03-04 21:14:03")]                    // Steam
    [InlineData("MedalTVWarframe20260304211403.mp4", "2026-03-04 21:14:03")]
    [InlineData("Screen Recording 2026-03-04 at 21.14.03.mov", "2026-03-04 21:14:03")]     // macOS
    [InlineData("Screen Recording 2026-03-04 at 9.14.03\u202fPM.mov", "2026-03-04 21:14:03")]
    [InlineData("Screen Recording 2026-03-04 at 12.14.03 AM.mov", "2026-03-04 00:14:03")]
    [InlineData("raid night 2026-03-04.mp4", "2026-03-04 00:00:00")]
    public void ReadsTheDateInTheName(string name, string expected) =>
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), ClipDate.Of(name, Mtime).ToLocalTime());

    [Theory]
    [InlineData("funny car flip.mp4")]
    [InlineData("Game 04_03_2026 9_14_03 PM.mp4")]   // day or month first: can't tell
    [InlineData("Clip 2026-13-45 21-14-03.mp4")]     // not a date
    [InlineData("Clip 2026-03-04 29-14-03.mp4")]     // not a time
    [InlineData("Clip 2099-03-04 21-14-03.mp4")]     // not yet
    [InlineData("video 1202603042.mp4")]             // just a number
    public void OtherwiseUsesTheFilesOwnDate(string name) => Assert.Equal(Mtime, ClipDate.Of(name, Mtime));

    [Fact]
    public void ADayWithoutATimeTakesTheTimeFromTheFile() =>
        Assert.Equal(Mtime, ClipDate.Of($"raid {Mtime.ToLocalTime():yyyy-MM-dd}.mp4", Mtime));

    [Fact]
    public void RenamingAClipReadsItsDateAgain()
    {
        var e = new VideoEntry { Path = "/v/Clip 2026-03-04 21-14-03.mp4", ModifiedUtc = Mtime };
        Assert.NotEqual(Mtime, e.RecordedUtc);
        e.Path = "/v/flip.mp4";
        Assert.Equal(Mtime, e.RecordedUtc);
    }

    // a: oldest recording but copied last; b: newest; c: in between, never played, no game, not analysed, length unknown.
    private static readonly VideoEntry[] Clips =
    {
        new() { Path = "/v/a 2026-01-01 10-00-00.mp4", ModifiedUtc = Mtime, Size = 20, DurationMs = 9000, Tags = { "Warframe" },
                LastPlayedUtc = Mtime.AddDays(-1), Smart = new() { Excitement = 0.2 } },
        new() { Path = "/v/b 2026-05-01 10-00-00.mp4", ModifiedUtc = Mtime.AddDays(-9), Size = 30, DurationMs = 5000, Tags = { "ARK" },
                LastPlayedUtc = Mtime.AddDays(-5), Smart = new() { Excitement = 0.9 } },
        new() { Path = "/v/c 2026-03-01 10-00-00.mp4", ModifiedUtc = Mtime.AddDays(-5), Size = 10 },
    };

    [Theory]
    [InlineData(SortMode.Age, "bca", "acb")]
    [InlineData(SortMode.Modified, "acb", "bca")]
    [InlineData(SortMode.Name, "abc", "cba")]
    [InlineData(SortMode.Size, "bac", "cab")]
    [InlineData(SortMode.LastPlayed, "abc", "bac")]
    [InlineData(SortMode.Length, "abc", "bac")]
    [InlineData(SortMode.BestMoments, "bac", "abc")]
    [InlineData(SortMode.Game, "bac", "abc")]
    public void SortsBothWaysWithTheUnknownLast(SortMode mode, string normal, string reversed)
    {
        string Run(bool r) => string.Concat(ClipSort.Order(Clips, mode, r, e => e, e => e.FileName, e => e.Tags.FirstOrDefault()).Select(e => e.FileName[0]));
        Assert.Equal(normal, Run(false));
        Assert.Equal(reversed, Run(true));
    }

    [Fact]
    public void EveryWayIsInTheMenuOnceAndTranslated()
    {
        Assert.Equal(Enum.GetValues<SortMode>().Order(), ClipSort.Menu.Order());
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Cnema.sln"))) dir = dir.Parent;
        var sv = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir.FullName, "src/Cnema/Assets/Lang/sv.json")))!;
        foreach (var mode in ClipSort.Menu)
            foreach (var text in new[] { ClipSort.Label(mode), ClipSort.Direction(mode, false), ClipSort.Direction(mode, true) })
                Assert.True(sv.ContainsKey(text), text);
    }
}

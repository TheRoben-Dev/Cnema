using Pocket.Core;

namespace Pocket.Tests;

public class LibraryTests
{
    [Theory]
    [InlineData("Hades II 2026-12-08 20-31-05", "Hades II")]
    [InlineData("Balatro_2026-12-08_20-31-05", "Balatro")]
    [InlineData("2026-12-08 20-31-05", "Other")]
    [InlineData("Clip 2026-12-08 20-31-05", "Other")]
    [InlineData("holiday video", "Other")]
    public void GameNamesComeFromFileNames(string file, string game) => Assert.Equal(game, ClipLibrary.GameFromName(file));

    [Fact]
    public void ScanFindsClipsAndScreenshotsByGameFolder()
    {
        using var home = new TestHome();
        home.Clip("Hades II", "Hades II 2026-12-08 20-31-05");
        home.Clip("Hades II", "Hades II 2026-12-08 21-00-00");
        home.Clip("Balatro", "Balatro 2026-12-07 10-00-00");
        home.Clip("Balatro", "Balatro 2026-12-07 10-05-00", ".png");
        home.Clip("Balatro", "notes", ".txt");
        var lib = new ClipLibrary(new SettingsStore(home.Paths));
        lib.Scan();
        Assert.Equal(3, lib.Clips.Count());
        Assert.Single(lib.Screenshots);
        Assert.Equal(["Balatro", "Hades II"], lib.Games);
        Assert.All(lib.All, i => Assert.True(i.IsNew));
    }

    [Fact]
    public void FavouritesTitlesAndSeenSurviveARescan()
    {
        using var home = new TestHome();
        var file = home.Clip("Hades II", "Hades II 2026-12-08 20-31-05");
        var settings = new SettingsStore(home.Paths);
        var lib = new ClipLibrary(settings);
        lib.Scan();
        var item = lib.Clips.Single();
        lib.SetFavourite(item, true);
        lib.SetTitle(lib.Clips.Single(), "  The dash that saved the run ");
        lib.MarkSeen(lib.Clips.Single());
        lib.Flush();

        var again = new ClipLibrary(settings);
        again.Scan();
        var back = again.Clips.Single();
        Assert.Equal(file, back.Path);
        Assert.True(back.Favourite);
        Assert.Equal("The dash that saved the run", back.Title);
        Assert.Equal("The dash that saved the run", back.Display);
        Assert.False(back.IsNew);
    }

    [Fact]
    public void FreePathNeverOverwrites()
    {
        using var home = new TestHome();
        var dir = Path.Combine(home.Dir, "x");
        Directory.CreateDirectory(dir);
        var first = ClipLibrary.FreePath(dir, "Clip", ".mp4");
        File.WriteAllText(first, "");
        var second = ClipLibrary.FreePath(dir, "Clip", ".mp4");
        Assert.NotEqual(first, second);
        Assert.False(File.Exists(second));
        Assert.DoesNotContain('/', ClipLibrary.SafeName("a/b:c"));
    }

    [Fact]
    public void DeletedClipsWaitInTheBinAndComeBack()
    {
        using var home = new TestHome();
        var file = home.Clip("Hades II", "Hades II 2026-12-08 20-31-05");
        var settings = new SettingsStore(home.Paths);
        var lib = new ClipLibrary(settings);
        var bin = new ClipBin(settings);
        var entry = bin.Delete(file);
        Assert.False(File.Exists(file));
        lib.Scan();
        Assert.Empty(lib.Clips);               // the bin folder is not part of the library
        Assert.Single(bin.Items());
        Assert.Equal(0, bin.Empty(24));        // not old enough yet
        var restored = bin.Restore(entry);
        Assert.Equal(file, restored);
        Assert.True(File.Exists(file));
        Assert.Empty(bin.Items());
    }

    [Fact]
    public void TheBinEmptiesItselfAfterItsHours()
    {
        using var home = new TestHome();
        var file = home.Clip("Hades II", "Hades II 2026-12-08 20-31-05");
        var bin = new ClipBin(new SettingsStore(home.Paths));
        bin.Delete(file);
        Assert.Equal(1, bin.Empty(0));
        Assert.Empty(bin.Items());
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        using var home = new TestHome();
        var store = new SettingsStore(home.Paths);
        Assert.Equal(30, store.Current.ClipSeconds);
        store.Save(store.Current with { ClipSeconds = 60, Microphone = true, ClipKeys = "ctrl+alt+c" });
        var again = new SettingsStore(home.Paths);
        Assert.Equal(60, again.Current.ClipSeconds);
        Assert.True(again.Current.Microphone);
        Assert.Equal("ctrl+alt+c", again.Current.ClipKeys);
        Assert.Equal(home.Paths.DefaultClipsDir, again.ClipsDir);
    }
}

public class SettingsFileTests
{
    [Fact]
    public void A_settings_file_that_leaves_things_out_keeps_the_defaults()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize("{\"ClipSeconds\":15}", Pocket.Core.PocketJson.Default.PocketSettings)!;
        var d = new Pocket.Core.PocketSettings();
        Assert.Equal(15, s.ClipSeconds);
        Assert.True(s.Clipping);
        Assert.Equal(d.ClipPad, s.ClipPad);
        Assert.Equal(d.ClipKeys, s.ClipKeys);
        Assert.Equal(d.Quality, s.Quality);
        Assert.Equal(d.BinHours, s.BinHours);
        Assert.Equal(d.AutoUpdate, s.AutoUpdate);
    }
}

public class CleanupTests
{
    private static ClipItem Clip(string name, int daysOld, long mb, bool fav = false) =>
        new("/clips/" + name + ".mp4", ClipKind.Clip, "Game", new DateTime(2026, 12, 1).AddDays(-daysOld), mb * 1_000_000) { Favourite = fav };

    [Fact]
    public void TheOldestGoFirstAndFavouritesStay()
    {
        var items = new[] { Clip("a", 40, 400), Clip("b", 30, 400, fav: true), Clip("c", 20, 400), Clip("d", 10, 400) };
        var now = new DateTime(2026, 12, 1);
        Assert.Empty(Cleanup.Pick(items, 0, 0, now));
        Assert.Equal(["a"], Cleanup.Pick(items, 1_200_000_000, 0, now).Select(i => Path.GetFileNameWithoutExtension(i.Path)));
        Assert.Equal(["a", "c"], Cleanup.Pick(items, 800_000_000, 0, now).Select(i => Path.GetFileNameWithoutExtension(i.Path)));
        // Favourites are never picked, even when the limit can't be met without them.
        Assert.Equal(["a", "c", "d"], Cleanup.Pick(items, 100_000_000, 0, now).Select(i => Path.GetFileNameWithoutExtension(i.Path)));
        Assert.Equal(["a"], Cleanup.Pick(items, 0, 35, now).Select(i => Path.GetFileNameWithoutExtension(i.Path)));
        Assert.Equal(["a", "c"], Cleanup.Pick(items, 0, 15, now).Select(i => Path.GetFileNameWithoutExtension(i.Path)));
        // Screenshots are left alone.
        var shot = new ClipItem("/shots/s.jpg", ClipKind.Screenshot, "Game", now.AddDays(-400), 5_000_000);
        Assert.Empty(Cleanup.Pick([shot], 1, 1, now));
    }

    [Fact]
    public void BatteryIsReadFromThePowerSupplies()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        void Supply(string name, params (string File, string Value)[] files)
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            foreach (var (file, value) in files)
            {
                File.WriteAllText(Path.Combine(root, name, file), value + "\n");
            }
        }
        Assert.False(Power.OnBattery(root));
        Supply("BAT0", ("type", "Battery"), ("status", "Discharging"));
        Supply("ACAD", ("type", "Mains"), ("online", "0"));
        Assert.True(Power.OnBattery(root));
        File.WriteAllText(Path.Combine(root, "ACAD", "online"), "1\n");
        Assert.False(Power.OnBattery(root));
        Assert.Equal(30, Recorder.Lighter(new PocketSettings { Fps = 60, Quality = "high" }).Fps);
        Assert.Equal("medium", Recorder.Lighter(new PocketSettings { Quality = "high" }).Quality);
        Directory.Delete(root, true);
    }

    [Fact]
    public void AShrinkPlanFitsTheLimit()
    {
        var plan = MediaTools.ShrinkPlan(10_000_000, 30, 1080)!.Value;
        Assert.True((plan.VideoKbps + plan.AudioKbps) * 1000.0 / 8 * 30 < 10_000_000);
        Assert.Equal(720, plan.Height);
        Assert.Equal(30, plan.Fps);
        Assert.Equal(60, MediaTools.ShrinkPlan(50_000_000, 30, 1080)!.Value.Fps);
        // Never bigger than the clip itself, and long clips get a smaller picture.
        Assert.Equal(480, MediaTools.ShrinkPlan(50_000_000, 30, 480)!.Value.Height);
        Assert.Equal(360, MediaTools.ShrinkPlan(10_000_000, 180, 1080)!.Value.Height);
        Assert.Null(MediaTools.ShrinkPlan(10_000_000, 600, 1080));
    }

    [Fact]
    public async Task AClipIsShrunkUnderTheLimit()
    {
        // The test clip comes from the system's ffmpeg (the bundled one has no test sources).
        const string ffmpeg = "/usr/bin/ffmpeg";
        if (MediaTools.Ffmpeg == null || !File.Exists(ffmpeg))
        {
            return;  // no ffmpeg on this machine
        }
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var clip = Path.Combine(dir, "clip.mp4");
            var made = await MediaTools.RunAsync(ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=8",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=8", "-c:v", "libx264", "-preset", "ultrafast", "-b:v", "6000k", "-c:a", "aac", clip]);
            Assert.Equal(0, made.ExitCode);
            Assert.True(new FileInfo(clip).Length > 1_500_000);
            var small = Path.Combine(dir, "small.mp4");
            await MediaTools.ShrinkAsync(clip, small, 1_000_000);
            Assert.InRange(new FileInfo(small).Length, 100_000, 1_000_000);
            Assert.Empty(Directory.GetFiles(dir, ".*"));
            // One that already fits is copied as it is.
            var same = Path.Combine(dir, "same.mp4");
            await MediaTools.ShrinkAsync(clip, same, 100_000_000);
            Assert.Equal(new FileInfo(clip).Length, new FileInfo(same).Length);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AGamesCoverIsFoundInSteamsOwnFiles()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        var home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var steam = Path.Combine(home, ".local", "share", "Steam");
            var hashed = Path.Combine(steam, "appcache", "librarycache", "3314790", "abc123");
            Directory.CreateDirectory(hashed);
            File.WriteAllText(Path.Combine(hashed, "library_600x900.jpg"), "x");
            File.WriteAllText(Path.Combine(steam, "appcache", "librarycache", "3314790", "header.jpg"), "x");
            Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
            File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_3314790.acf"), "\"AppState\"\n{\n\t\"appid\"\t\"3314790\"\n\t\"name\"\t\"CloverPit\"\n}\n");
            File.WriteAllText(Path.Combine(steam, "appcache", "librarycache", "620_header.jpg"), "x");

            Assert.EndsWith(Path.Combine("abc123", "library_600x900.jpg"), GameArt.Find(3314790, home));
            Assert.EndsWith("620_header.jpg", GameArt.Find(620, home));
            Assert.Null(GameArt.Find(1, home));

            // A folder from before the app id was written down is matched by the game's name.
            var clips = Path.Combine(home, "Videos", "Savefile", "CloverPit");
            Directory.CreateDirectory(clips);
            Assert.Equal(3314790u, GameArt.AppOf(clips, home));
            var portal = Path.Combine(home, "Videos", "Savefile", "Portal 2");
            Directory.CreateDirectory(portal);
            Assert.Null(GameArt.AppOf(portal, home));
            GameArt.Remember(portal, 620);
            Assert.Equal(620u, GameArt.AppOf(portal, home));
            Assert.EndsWith("620_header.jpg", GameArt.For(portal, home));
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }
}

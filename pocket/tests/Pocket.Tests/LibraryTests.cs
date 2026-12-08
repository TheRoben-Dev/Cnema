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

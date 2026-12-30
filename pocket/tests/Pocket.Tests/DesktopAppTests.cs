using System.IO.Pipes;
using System.Text;
using Pocket.Core;

namespace Pocket.Tests;

/// <summary>Talking to the desktop app, which does the clipping on Windows.</summary>
public class DesktopAppTests
{
    private static DesktopReply Reply() => new()
    {
        Protocol = 1, Version = "0.58.0", Exe = @"C:\Savefile\Cnema.exe", Pid = 7, State = "recording", Clipping = true, Seconds = 60, Fps = 30, Height = 1080,
        BitrateMbps = 24, Codec = "hevc", GameSound = true, SaveSound = true, SaveSoundStyle = "loot", ClipsDir = @"D:\Clips",
    };

    [Fact]
    public void ItsCaptureSettingsAreTakenOverAndOursKept()
    {
        var mine = new PocketSettings { Theme = "light", ClipKeys = "f13" };
        var s = DesktopApp.Adopt(mine, Reply());
        Assert.Equal((60, 30, 1080, 24, "hevc", "loot", @"D:\Clips"), (s.ClipSeconds, s.Fps, s.Height, s.BitrateMbps, s.Codec, s.SaveSoundStyle, s.ClipsDir));
        Assert.Equal(("light", "f13"), (s.Theme, s.ClipKeys));
        Assert.Equal(s, DesktopApp.Adopt(s, Reply()));  // nothing new: nothing to save
    }

    [Fact]
    public void OnlyChangedCaptureSettingsAreSent()
    {
        var s = DesktopApp.Adopt(new PocketSettings(), Reply());
        var same = DesktopApp.Configure(s, "shots", Reply());
        Assert.Null(same.Seconds);
        Assert.Null(same.Codec);
        Assert.Null(same.Clipping);
        Assert.Equal(["select", "r3"], same.ClipPad!);
        Assert.Equal("shots", same.ShotsDir);
        var r = DesktopApp.Configure(s with { ClipSeconds = 15, Microphone = true }, "shots", Reply());
        Assert.Equal((15, true, null), (r.Seconds, r.Microphone, r.Fps));
        // The first message to a Savefile must not push our own defaults over its settings.
        Assert.Null(DesktopApp.Configure(new PocketSettings(), "shots", null).Seconds);
    }

    [Fact]
    public async Task AsksOverThePipe()
    {
        var name = "pocket-test-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Null(DesktopApp.Send(new DesktopRequest(), 1000, name));  // nobody there
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var asked = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            var line = await new StreamReader(server, leaveOpen: true).ReadLineAsync();
            await server.WriteAsync(Encoding.UTF8.GetBytes("{\"protocol\":1,\"state\":\"recording\",\"clipsDir\":\"D:\\\\Klipp\",\"new\":[1],\"seconds\":45}\n"));
            return line;
        });
        var reply = await Task.Run(() => DesktopApp.Send(new DesktopRequest { Cmd = "configure", Seconds = 45 }, 5000, name));
        Assert.Equal(("recording", @"D:\Klipp", 45), (reply!.State, reply.ClipsDir, reply.Seconds));
        Assert.Equal("{\"cmd\":\"configure\",\"seconds\":45}", await asked);
    }

    [Fact]
    public void StarsAndTitlesGoBothWays()
    {
        using var home = new TestHome();
        var a = home.Clip("Hades II", "Hades II 2026-12-06 21-14-03");
        var b = home.Clip("Hades II", "Hades II 2026-12-07 21-14-03");
        var library = new ClipLibrary(new SettingsStore(home.Paths));
        library.Scan();
        ClipItem Item(string path) => library.All.First(i => i.Path == path);
        library.SetFavourite(Item(a), true);
        var untold = library.Untold();
        Assert.Equal((a, true), (untold.Single().Path, untold.Single().Favourite));
        // What the other side says about a clip we still have news for is old.
        library.Adopt([new() { Path = a, Favourite = false, Title = "" }, new() { Path = b, Favourite = true, Title = "Close one" }]);
        Assert.True(Item(a).Favourite);
        Assert.Equal((true, "Close one"), (Item(b).Favourite, Item(b).Title));
        library.Told(untold);
        Assert.Empty(library.Untold());
        library.Adopt([new() { Path = a, Favourite = false, Title = "" }]);
        Assert.False(Item(a).Favourite);
        // It is remembered.
        var again = new ClipLibrary(new SettingsStore(home.Paths));
        again.Scan();
        Assert.Equal("Close one", again.All.First(i => i.Path == b).Title);
    }

    [Fact]
    public void FindsTheClipsFolderInItsSettings()
    {
        using var home = new TestHome();
        Assert.Null(DesktopApp.ClipsDirFromSettings(home.Dir));
        Directory.CreateDirectory(Path.Combine(home.Dir, "Cnema"));
        var file = Path.Combine(home.Dir, "Cnema", "settings.json");
        File.WriteAllText(file, "{\"Clip\":{\"Folder\":null}}");
        Assert.Null(DesktopApp.ClipsDirFromSettings(home.Dir));
        File.WriteAllText(file, "{\"Clip\":{\"Folder\":\"D:\\\\Clips\"}}");
        Assert.Equal(@"D:\Clips", DesktopApp.ClipsDirFromSettings(home.Dir));
    }

    [Fact]
    public void PathsCompareTheWayThisSystemDoes()
    {
        var root = Path.Combine(Path.GetTempPath(), "clips");
        Assert.True(PathUtil.IsUnder(Path.Combine(root, "a.mp4"), root + Path.DirectorySeparatorChar));
        Assert.False(PathUtil.IsUnder(root + "2" + Path.DirectorySeparatorChar + "a.mp4", root));
        Assert.True(PathUtil.Same(root, root + Path.DirectorySeparatorChar));
        Assert.True(PathUtil.IsUnder("/a.mp4", "/"));
    }
}

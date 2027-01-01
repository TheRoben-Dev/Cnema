using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

public class DesktopStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FullStatusMatchesSnapshot()
    {
        var status = new DesktopStatus(
            Clipping: true, BufferSeconds: 30, SessionActive: true, SessionStartedAt: Now.AddMinutes(-12).AddSeconds(-5), Bookmarks: 3,
            Backend: DesktopStatus.BackendName(CaptureBackendKind.Gsr),
            LastClip: new LastClip("/home/me/Videos/Savefile/Warframe 2026-11-30 17-58-01.mp4", Now.AddMinutes(-2), 30));
        Assert.Equal(
            "{\"running\":true,\"clipping\":true,\"bufferSeconds\":30," +
            "\"session\":{\"active\":true,\"startedAt\":\"2026-11-30T17:47:55Z\",\"bookmarks\":3}," +
            "\"backend\":\"gpu-screen-recorder\"," +
            "\"lastClip\":{\"path\":\"/home/me/Videos/Savefile/Warframe 2026-11-30 17-58-01.mp4\",\"at\":\"2026-11-30T17:58:00Z\",\"seconds\":30}}",
            status.ToJson());
    }

    [Fact]
    public void IdleStatusHasNullsNotMissingKeys()
    {
        var status = new DesktopStatus(false, 45, false, null, 0, DesktopStatus.BackendName(CaptureBackendKind.Ffmpeg), null);
        Assert.Equal(
            "{\"running\":true,\"clipping\":false,\"bufferSeconds\":45," +
            "\"session\":{\"active\":false,\"startedAt\":null,\"bookmarks\":0}," +
            "\"backend\":\"x11grab\",\"lastClip\":null}",
            status.ToJson());
    }

    [Fact]
    public void LocalTimesAreWrittenAsUtc()
    {
        var local = new DateTimeOffset(2026, 11, 30, 19, 0, 0, TimeSpan.FromHours(1));
        var json = new DesktopStatus(true, 30, true, local, 0, "x11grab", null).ToJson();
        Assert.Contains("\"startedAt\":\"2026-11-30T18:00:00Z\"", json);
    }

    [Fact]
    public void PathsWithQuotesAndUnicodeStayValidJson()
    {
        var json = new DesktopStatus(true, 30, false, null, 0, "x11grab", new LastClip("/tmp/\"å ä ö\".mp4", Now, 5)).ToJson();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal("/tmp/\"å ä ö\".mp4", doc.RootElement.GetProperty("lastClip").GetProperty("path").GetString());
    }

    [Fact]
    public void NotRunningIsJustThat() => Assert.Equal("{\"running\":false}", DesktopStatus.NotRunningJson);

    [Fact]
    public void TextFormIsReadable()
    {
        Assert.Equal("Savefile isn't running.", DesktopStatus.ToText(DesktopStatus.NotRunningJson));
        var text = DesktopStatus.ToText(new DesktopStatus(true, 30, false, null, 0, "gpu-screen-recorder", null).ToJson());
        Assert.Contains("Clipping: on, keeping the last 30 s (gpu-screen-recorder)", text);
        Assert.Contains("Session: none", text);
    }
}

public class LaunchArgsTests
{
    private const string Cwd = "/home/me/Videos";

    [LinuxFact]
    public void NothingMeansNothing()
    {
        Assert.Equal(LaunchArgs.None, LaunchArgs.Parse(Array.Empty<string>(), Cwd));
        Assert.Equal(LaunchArgs.None, LaunchArgs.Parse(null, Cwd));
        Assert.Equal(LaunchArgs.None, LaunchArgs.Parse(new[] { "--background" }, Cwd));
    }

    [LinuxFact]
    public void StatusWithAndWithoutJson()
    {
        var json = LaunchArgs.Parse(new[] { "status", "--json" }, Cwd);
        Assert.True(json.Status);
        Assert.True(json.Json);
        Assert.Null(json.Path);
        var plain = LaunchArgs.Parse(new[] { "status" }, Cwd);
        Assert.True(plain.Status);
        Assert.False(plain.Json);
    }

    [LinuxFact]
    public void StatusOnlyCountsAsTheFirstWord()
    {
        // "savefile --edit status" edits a file called status in this folder.
        var a = LaunchArgs.Parse(new[] { "--edit", "status" }, Cwd);
        Assert.False(a.Status);
        Assert.Equal("/home/me/Videos/status", a.Path);
    }

    [LinuxTheory]
    [InlineData("/data/clips/a.mp4", "/data/clips/a.mp4")]
    [InlineData("a.mp4", "/home/me/Videos/a.mp4")]
    [InlineData("../b.mkv", "/home/me/b.mkv")]
    [InlineData("file:///data/clips/with%20space.webm", "/data/clips/with space.webm")]
    public void APathPlays(string arg, string expected)
    {
        var a = LaunchArgs.Parse(new[] { arg }, Cwd);
        Assert.Equal(expected, a.Path);
        Assert.False(a.Edit);
        Assert.Null(a.Error);
    }

    [LinuxTheory]
    [InlineData("--edit", "clip.mp4")]
    [InlineData("clip.mp4", "--edit")]
    [InlineData("--EDIT", "clip.mp4")]
    public void EditOpensTheEditor(string first, string second)
    {
        var a = LaunchArgs.Parse(new[] { first, second }, Cwd);
        Assert.True(a.Edit);
        Assert.Equal("/home/me/Videos/clip.mp4", a.Path);
    }

    [LinuxFact]
    public void EditWithEquals()
    {
        var a = LaunchArgs.Parse(new[] { "--edit=/x/y.mp4" }, Cwd);
        Assert.True(a.Edit);
        Assert.Equal("/x/y.mp4", a.Path);
    }

    [LinuxFact]
    public void EditWithoutAPathIsAnError()
    {
        var a = LaunchArgs.Parse(new[] { "--edit" }, Cwd);
        Assert.NotNull(a.Error);
        Assert.Null(a.Path);
    }

    [LinuxFact]
    public void SwitchesAreNotFiles()
    {
        var a = LaunchArgs.Parse(new[] { "--background", "--json", "clip.mp4" }, Cwd);
        Assert.Equal("/home/me/Videos/clip.mp4", a.Path);
    }

    [LinuxFact]
    public void DoubleDashAllowsNamesThatLookLikeSwitches()
    {
        var a = LaunchArgs.Parse(new[] { "--edit", "--", "-odd name.mp4" }, Cwd);
        Assert.True(a.Edit);
        Assert.Equal("/home/me/Videos/-odd name.mp4", a.Path);
    }

    [LinuxFact]
    public void TheFirstFileWins()
    {
        // %F can hand over several files; Savefile plays the first.
        var a = LaunchArgs.Parse(new[] { "one.mp4", "two.mp4" }, Cwd);
        Assert.Equal("/home/me/Videos/one.mp4", a.Path);
    }

    [LinuxFact]
    public void HomeIsExpanded()
    {
        var a = LaunchArgs.Parse(new[] { "~/clip.mp4" }, Cwd);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "clip.mp4"), a.Path);
    }
}

/// <summary>The two-way pipe messages, against a real listener on a private pipe (Linux only, like the feature).</summary>
public class SingleInstanceDesktopTests
{
    private readonly string _pipe = "savefile-test-" + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public void NoCopyRunningAnswersNullQuickly()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(SingleInstance.QueryStatus(TimeSpan.FromMilliseconds(700), _pipe));
        Assert.False(SingleInstance.SendOpen("/tmp/x.mp4", false, _pipe));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
    }

    [LinuxFact]
    public async Task StatusAndOpenReachTheRunningCopy()
    {
        using var server = new SingleInstance(_pipe) { StatusProvider = () => "{\"running\":true,\"clipping\":true}" };
        var opened = new TaskCompletionSource<(string, bool)>();
        server.OpenRequested += (p, e) => opened.TrySetResult((p, e));
        server.Listen();
        await Task.Delay(200);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("{\"running\":true,\"clipping\":true}", SingleInstance.QueryStatus(TimeSpan.FromMilliseconds(700), _pipe));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"status took {sw.Elapsed}");

        Assert.True(SingleInstance.SendOpen("/videos/å clip.mp4", true, _pipe));
        var (path, edit) = await opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("/videos/å clip.mp4", path);
        Assert.True(edit);
    }

    /// <summary>A message that came while the one before it was still being handled used to get lost between two listeners.</summary>
    [LinuxFact]
    public async Task MessagesRightAfterEachOtherAllArrive()
    {
        using var server = new SingleInstance(_pipe);
        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        server.OpenRequested += (p, _) => { Thread.Sleep(150); got.Enqueue(p); };
        server.Listen();
        await Task.Delay(200);
        foreach (var p in new[] { "/1", "/2", "/3" }) Assert.True(SingleInstance.SendOpen(p, false, _pipe));
        for (var i = 0; i < 100 && got.Count < 3; i++) await Task.Delay(50);
        Assert.Equal(new[] { "/1", "/2", "/3" }, got);
    }
}

/// <summary>The desktop integration (and its Unix paths) is Linux only; elsewhere these tests show as skipped.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute() { if (!OperatingSystem.IsLinux()) Skip = "Linux only"; }
}

public sealed class LinuxTheoryAttribute : TheoryAttribute
{
    public LinuxTheoryAttribute() { if (!OperatingSystem.IsLinux()) Skip = "Linux only"; }
}

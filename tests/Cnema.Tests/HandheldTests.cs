using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Cnema.Services;
using SkiaSharp;
using Xunit;

namespace Cnema.Tests;

public class HandheldTests
{
    private static async Task<HandheldReply?> AskAsync(string pipe, string line)
    {
        await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        await client.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        using var reader = new StreamReader(client);
        return JsonSerializer.Deserialize<HandheldReply>((await reader.ReadLineAsync())!, HandheldLink.Json);
    }

    [Fact]
    public async Task AnswersOneLineWithOneLine()
    {
        var pipe = "savefile-test-" + Guid.NewGuid().ToString("N")[..8];
        HandheldRequest? seen = null;
        using var link = new HandheldLink(r =>
        {
            seen = r;
            return Task.FromResult(new HandheldReply { State = "recording", Result = "ok", ClipsDir = "C:\\Clips\nä" });
        }, pipe);
        link.Listen();
        var reply = await AskAsync(pipe, "{\"cmd\":\"configure\",\"seconds\":60,\"clipPad\":[\"select\",\"r3\"],\"somethingNew\":1}");
        Assert.Equal("ok", reply!.Result);
        Assert.Equal("C:\\Clips\nä", reply.ClipsDir);
        Assert.Equal(60, seen!.Seconds);
        Assert.Null(seen.Fps);
        Assert.Equal(["select", "r3"], seen.ClipPad!);
    }

    [Fact]
    public async Task ASlowClipDoesNotHoldUpStatusAndRubbishIsAnswered()
    {
        var pipe = "savefile-test-" + Guid.NewGuid().ToString("N")[..8];
        var gate = new TaskCompletionSource();
        using var link = new HandheldLink(async r =>
        {
            if (r.Cmd == "clip") await gate.Task;
            return new HandheldReply { Result = r.Cmd };
        }, pipe);
        link.Listen();
        var clip = AskAsync(pipe, "{\"cmd\":\"clip\"}");
        for (var i = 0; i < 6; i++) Assert.Equal("status", (await AskAsync(pipe, "{\"cmd\":\"status\"}"))!.Result);
        Assert.Equal("error", (await AskAsync(pipe, "not json"))!.State);
        Assert.False(clip.IsCompleted);
        gate.SetResult();
        Assert.Equal("clip", (await clip)!.Result);
    }

    [Fact]
    public void ConfigureOnlyTouchesWhatWasSentAndStaysInRange()
    {
        var clip = new ClipSettings { Audio1 = CaptureProbe.SystemAudio, Audio2 = "Microphone (USB)", BitrateMbps = 24 };
        Assert.False(HandheldLink.ApplyTo(clip, new HandheldRequest()));
        Assert.True(HandheldLink.ApplyTo(clip, new HandheldRequest { Seconds = 100000, Codec = "nonsense", Clipping = true }));
        Assert.Equal((600, "h264", true, 24), (clip.Seconds, clip.Codec, clip.Enabled, clip.BitrateMbps));

        HandheldLink.ApplyTo(clip, new HandheldRequest { GameSound = false });
        Assert.Equal(("Microphone (USB)", null), (clip.Audio1, clip.Audio2));
        HandheldLink.ApplyTo(clip, new HandheldRequest { GameSound = true });
        Assert.Equal((CaptureProbe.SystemAudio, "Microphone (USB)"), (clip.Audio1, clip.Audio2));
    }

    [Fact]
    public void PicksAMicrophoneNotALoopback()
    {
        string[] devices = [CaptureProbe.SystemAudio, "Stereo Mix (Realtek)", "Line In", "Microphone Array (AMD)"];
        Assert.Equal("Microphone Array (AMD)", HandheldLink.PickMicrophone(devices, null));
        Assert.Equal("Line In", HandheldLink.PickMicrophone(devices, "Line In"));
        Assert.Null(HandheldLink.PickMicrophone([CaptureProbe.SystemAudio, "Stereo Mix (Realtek)"], null));
    }

    [Fact]
    public void PadCombosFireOnceUntilLetGo()
    {
        var mask = HandheldPads.Mask(["select", "R3"]);
        Assert.Equal(0xA0u, mask);
        Assert.Equal(0u, HandheldPads.Mask(["select", "l4"])); // XInput has no back buttons
        Assert.Equal(0u, HandheldPads.Mask([]));
        var combo = new HandheldPads.Combo();
        Assert.False(combo.Feed(mask, 0x20));
        Assert.True(combo.Feed(mask, 0xA0 | 0x1000));
        Assert.False(combo.Feed(mask, 0xA0));
        Assert.False(combo.Feed(mask, 0x80));
        Assert.True(combo.Feed(mask, 0xA0));
        Assert.False(new HandheldPads.Combo().Feed(0, 0xFFFF));
    }

    [Theory]
    [InlineData("ctrl+shift+f9", 0x78u)]
    [InlineData("f13", 0x7Cu)]
    [InlineData("print", 0x2Cu)]
    [InlineData("super+g", 0x47u)]
    public void KnowsPocketsShortcuts(string combo, uint key) => Assert.Equal(key, HandheldKeys.Parse(combo)!.Value.Key);

    [Theory]
    [InlineData("")]
    [InlineData("f9")]           // would be taken away from every game
    [InlineData("ctrl+shift")]
    [InlineData("ctrl+a+b")]
    [InlineData("ctrl+nokey")]
    public void RefusesWhatWindowsCannotWatch(string combo) => Assert.Null(HandheldKeys.Parse(combo));

    [Fact]
    public void ScreenshotsAreFiledByGame()
    {
        var at = new DateTime(2026, 12, 30, 18, 1, 41);
        var root = Path.Combine(Path.GetTempPath(), "savefile-shots-" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal(Path.Combine(root, "Halo Reach", "Halo Reach 2026-12-30 18-01-41.jpg"), WindowsScreenshot.PathFor(root, "Halo: Reach", at));
        Assert.Equal(Path.Combine(root, "Screenshot 2026-12-30 18-01-41.jpg"), WindowsScreenshot.PathFor(root, null, at));
    }

    [Fact]
    public void BlackPicturesAreNoticed()
    {
        using var b = new SKBitmap(200, 100);
        b.Erase(SKColors.Black);
        Assert.True(WindowsScreenshot.IsBlack(b));
        b.Erase(new SKColor(0, 0, 40));
        Assert.False(WindowsScreenshot.IsBlack(b));
    }

    [Fact]
    public void LighterKeepsTheRestAndNeverGoesUp()
    {
        var c = new ClipSettings { Fps = 60, BitrateMbps = 12, Seconds = 45 }.Lighter();
        Assert.Equal((30, 7, 45), (c.Fps, c.BitrateMbps, c.Seconds));
        Assert.Equal(24, new ClipSettings { Fps = 24 }.Lighter().Fps);
    }
}

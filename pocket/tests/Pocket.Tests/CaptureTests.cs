using Pocket.Core;

namespace Pocket.Tests;

public class CaptureTests
{
    private static RecorderInfo Info(params string[] flags) => new("/x/gpu-screen-recorder", "5.0", new HashSet<string>(flags), true, "bundled");

    [Fact]
    public void FlagsComeFromTheRecordersOwnHelp()
    {
        var flags = RecorderInfo.ParseFlags("usage: gpu-screen-recorder -w <window> [-c <container>] [-fallback-cpu-encoding yes|no]\n  -ro  replay folder\n text-with-dashes inside");
        Assert.Contains("-w", flags);
        Assert.Contains("-c", flags);
        Assert.Contains("-ro", flags);
        Assert.Contains("-fallback-cpu-encoding", flags);
        Assert.DoesNotContain("-with", flags);
    }

    [Fact]
    public void ReplayArgumentsFollowTheSettings()
    {
        var s = new PocketSettings { ClipSeconds = 45, Fps = 60, Codec = "hevc", GameSound = true, Microphone = false };
        var args = Recorder.ReplayArguments(s, Info("-w", "-c", "-f", "-k", "-r", "-o", "-a", "-q", "-bm", "-ro"), "/replays", (1280, 800));
        Assert.Equal("screen", args[args.IndexOf("-w") + 1]);
        Assert.Equal("60", args[args.IndexOf("-f") + 1]);
        Assert.Equal("hevc", args[args.IndexOf("-k") + 1]);
        Assert.Equal("45", args[args.IndexOf("-r") + 1]);
        Assert.Contains("/replays", args);
        // Options this recorder doesn't list are never passed.
        Assert.DoesNotContain("-fallback-cpu-encoding", Recorder.ReplayArguments(s with { Codec = "h264" }, Info("-w"), "/replays", (1280, 800)));
    }

    [Fact]
    public void OddSettingsFallBackToSafeOnes()
    {
        var args = Recorder.ReplayArguments(new PocketSettings { Fps = 77, Codec = "wmv" }, Info("-f", "-k"), "/r", (1280, 800));
        Assert.Equal("60", args[args.IndexOf("-f") + 1]);
        Assert.Equal("h264", args[args.IndexOf("-k") + 1]);
    }

    [Fact]
    public void ASettingsChangeThatMattersRestartsTheRecorder()
    {
        var a = new PocketSettings();
        Assert.Equal(Recorder.Signature(a), Recorder.Signature(a with { Theme = "light", SaveSound = false }));
        Assert.NotEqual(Recorder.Signature(a), Recorder.Signature(a with { ClipSeconds = 60 }));
        Assert.NotEqual(Recorder.Signature(a), Recorder.Signature(a with { Microphone = true }));
    }

    [Fact]
    public void BitrateGrowsWithQualityAndSize()
    {
        Assert.True(Recorder.BitrateKbps("high", 1280, 800, 60) > Recorder.BitrateKbps("medium", 1280, 800, 60));
        Assert.True(Recorder.BitrateKbps("high", 1920, 1080, 60) > Recorder.BitrateKbps("high", 1280, 800, 60));
        Assert.True(Recorder.BufferMegabytes(new PocketSettings { ClipSeconds = 120 }, (1280, 800)) > Recorder.BufferMegabytes(new PocketSettings { ClipSeconds = 30 }, (1280, 800)));
    }

    [Fact]
    public void NoSuidMountsAreSpotted()
    {
        const string mounts = "/dev/nvme0n1p8 /home ext4 rw,nosuid,nodev,relatime 0 0\n/dev/nvme0n1p4 / btrfs ro,relatime 0 0\n/dev/sda1 /run/media/deck/card ext4 rw,nosuid,nodev 0 0\n";
        Assert.True(Recorder.OnNoSuidMount("/home/deck/.local/share/savefile-pocket/recorder/gsr-kms-server", mounts));
        Assert.False(Recorder.OnNoSuidMount("/var/lib/savefile-pocket/recorder/gsr-kms-server", mounts));
    }

    [Fact]
    public void InputDevicesAreReadFromProc()
    {
        const string text = """
            I: Bus=0003 Vendor=28de Product=1205 Version=0111
            N: Name="Valve Software Steam Deck Controller"
            H: Handlers=event5 js0
            B: EV=20000b
            B: KEY=7fdb000000000000 0 0 0 0

            I: Bus=0011 Vendor=0001 Product=0001 Version=ab41
            N: Name="AT Translated Set 2 keyboard"
            H: Handlers=sysrq kbd event0 leds
            B: EV=120013
            B: KEY=402000000 3803078f800d001 feffffdfffefffff fffffffffffffffe

            I: Bus=0019 Vendor=0000 Product=0001 Version=0000
            N: Name="Power Button"
            H: Handlers=kbd event2
            B: EV=3
            B: KEY=10000000000000 0

            """;
        var devices = InputDevice.Parse(text);
        var pad = devices.Single(d => d.IsPad);
        Assert.Equal("/dev/input/event5", pad.EventPath);
        Assert.Contains("Steam Deck", pad.Name);
        var keyboard = devices.Single(d => d.IsKeyboard);
        Assert.Equal("/dev/input/event0", keyboard.EventPath);
    }

    [Fact]
    public void ThePermissionScriptDoesTwoThingsOnly()
    {
        var script = Setup.GrantScript("/home/deck/.local/share/savefile-pocket/recorder", homeIsNoSuid: false, keyboards: true);
        Assert.Contains("setcap cap_sys_admin+ep \"$dir/gsr-kms-server\"", script);
        Assert.Contains(Setup.UdevRule, script);
        Assert.DoesNotContain(Setup.SystemRecorderDir, script);
        Assert.DoesNotContain("\r", script);
        var nosuid = Setup.GrantScript("/home/deck/x", homeIsNoSuid: true, keyboards: false);
        Assert.Contains(Setup.SystemRecorderDir, nosuid);
        Assert.DoesNotContain("udev", nosuid);
    }

    [Fact]
    public void TheServiceUnitStartsOurProgram()
    {
        var unit = Setup.UnitText("/home/deck/Applications/SavefilePocket/savefile-pocket");
        Assert.Contains("ExecStart=\"/home/deck/Applications/SavefilePocket/savefile-pocket\" service", unit);
        Assert.Contains("WantedBy=default.target", unit);
        using var home = new TestHome();
        Assert.Equal(Path.Combine(home.Dir, ".config", "systemd", "user", "savefile-pocket.service"), Setup.UnitPath(home.Paths));
    }
}

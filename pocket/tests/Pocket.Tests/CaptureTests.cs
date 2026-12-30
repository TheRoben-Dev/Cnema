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
        var devices = InputDevice.Parse(text.ReplaceLineEndings("\n"));  // as /proc has them, however this file was checked out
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

    [Fact]
    public void The_recorder_is_pointed_at_the_compositor_that_answers()
    {
        using var home = new TestHome();
        var run = Path.Combine(home.Dir, "run");
        Directory.CreateDirectory(run);
        Assert.False(Recorder.Listening(Path.Combine(run, "wayland-0")));
        File.WriteAllText(Path.Combine(run, "wayland-0"), "");        // left behind by a desktop session that is gone
        File.WriteAllText(Path.Combine(run, "gamescope-0.lock"), "");
        using var gamescope = Listen(Path.Combine(run, "gamescope-0"));
        Assert.Equal("wayland gamescope-0", Recorder.PointAtScreen(run));
        Assert.Equal("gamescope-0", Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        Assert.Equal(run, Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"));
        // Back on the desktop, with a game in a nested gamescope: the desktop's compositor is the one to use.
        File.Delete(Path.Combine(run, "wayland-0"));
        using var desktop = Listen(Path.Combine(run, "wayland-0"));
        Assert.Equal("wayland wayland-0", Recorder.PointAtScreen(run));
    }

    private static System.Net.Sockets.Socket Listen(string path)
    {
        var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        s.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
        s.Listen(8);
        return s;
    }
}

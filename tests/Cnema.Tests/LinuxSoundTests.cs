using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

public class LinuxSoundTests
{
    private const string PactlInfo =
        "Server String: /run/user/1000/pulse/native\nServer Name: PulseAudio (on PipeWire 1.6.12)\n" +
        "Default Sink: alsa_output.pci-0000_01_00.1.hdmi-stereo\nDefault Source: alsa_output.pci-0000_01_00.1.hdmi-stereo.monitor\n";

    private const string Sources =
        "52\talsa_output.pci-0000_01_00.1.hdmi-stereo.monitor\tPipeWire\ts32le 2ch 48000Hz\tSUSPENDED\n" +
        "68\traop_sink.macbook.local.192.168.0.165.7000.monitor\tPipeWire\ts16le 2ch 44100Hz\tSUSPENDED\n";

    [Fact]
    public void ReadsPactl()
    {
        var info = LinuxAudio.Parse(PactlInfo, Sources, pactlFound: true);
        Assert.True(info.ServerReachable);
        Assert.Equal("alsa_output.pci-0000_01_00.1.hdmi-stereo", info.DefaultSink);
        Assert.Equal("alsa_output.pci-0000_01_00.1.hdmi-stereo.monitor", info.DefaultMonitor);
        Assert.Equal(2, info.Sources.Count);
        Assert.Null(info.Problem);
    }

    [Fact]
    public void FlagsDummyOutputAndNoServer()
    {
        var dummy = LinuxAudio.Parse("Server Name: PulseAudio (on PipeWire 1.2.0)\nDefault Sink: auto_null\n", "", true);
        Assert.True(dummy.DummyOutput);
        Assert.NotNull(dummy.Problem);
        var down = LinuxAudio.Parse(null, null, true);
        Assert.False(down.ServerReachable);
        Assert.NotNull(down.Problem);
        Assert.Null(LinuxAudio.Parse(null, null, false).Problem); // no pactl: can't tell, so no warning
    }

    [Fact]
    public void MeasuresClipSound()
    {
        Assert.Equal(-2.2, LinuxAudio.ParseMaxVolume("[Parsed_volumedetect_0 @ 0x7f] mean_volume: -19.7 dB\n[Parsed_volumedetect_0 @ 0x7f] max_volume: -2.2 dB"));
        Assert.True(new ClipSound(1, LinuxAudio.ParseMaxVolume("max_volume: -91.0 dB")).Silent);
        Assert.False(new ClipSound(1, -2.2).Silent);
        Assert.Equal(2, LinuxAudio.CountAudioStreams(
            "  Stream #0:0[0x1](und): Video: h264 (High)\n  Stream #0:1[0x2](und): Audio: aac (LC), 48000 Hz\n  Stream #0:2[0x3](und): Audio: aac (LC), 48000 Hz\n"));
    }

    [Fact]
    public void NamesTheMissingVlcSoundPlugin()
    {
        // Arch splits VLC: without vlc-plugin-pulse, libVLC only has ALSA and the dummy outputs.
        var arch = new[] { "adummy", "afile", "alsa", "amem" };
        var problem = VlcBootstrap.LinuxSoundProblem(arch, f => f == "/usr/bin/pacman");
        Assert.NotNull(problem);
        Assert.Contains("vlc-plugin-pulse", problem);
        Assert.Contains("vlc-plugin-pulseaudio", VlcBootstrap.LinuxSoundProblem(arch, f => f == "/usr/bin/dnf"));
        Assert.Null(VlcBootstrap.LinuxSoundProblem(arch.Append("pulse").ToArray(), _ => false));
        // ALSA is fine when PipeWire's ALSA bridge takes the sound.
        Assert.Null(VlcBootstrap.LinuxSoundProblem(arch, f => f == "/usr/share/alsa/alsa.conf.d/50-pipewire.conf"));
    }
}

public class SoundInstallerTests
{
    [Fact]
    public void PicksTheDistributionsCommand()
    {
        var arch = Cnema.ViewModels.SoundInstaller.For("vlc-plugin-pulse", f => f is "/usr/bin/pacman" or "/usr/bin/pkexec");
        Assert.Equal("sudo pacman -S vlc-plugin-pulse", arch!.Shown);
        Assert.Equal(new[] { "/usr/bin/pkexec", "/usr/bin/pacman", "-S", "--needed", "--noconfirm", "vlc-plugin-pulse" }, arch.OneClick);
        // Without pkexec there's no one-click, only the command.
        Assert.Null(Cnema.ViewModels.SoundInstaller.For("vlc-plugin-pulse", f => f == "/usr/bin/pacman")!.OneClick);
        // Atomic Fedora (Bazzite): layering needs a reboot, so it's never run for you.
        var atomic = Cnema.ViewModels.SoundInstaller.For("vlc-plugin-pulseaudio", f => f is "/usr/bin/rpm-ostree" or "/usr/bin/dnf" or "/usr/bin/pkexec");
        Assert.Equal("rpm-ostree install vlc-plugin-pulseaudio", atomic!.Shown);
        Assert.Null(atomic.OneClick);
        Assert.Null(Cnema.ViewModels.SoundInstaller.For(null, _ => true));
    }
}

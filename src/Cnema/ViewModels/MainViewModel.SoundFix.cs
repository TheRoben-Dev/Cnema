using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Cnema.Services;

namespace Cnema.ViewModels;

/// <summary>
/// Linux: when videos would play silently (the system's VLC has no PulseAudio output, and Savefile's own output
/// can't be used either), a card in the sidebar says which package fixes it and can install it with one click
/// through pkexec (the desktop's password prompt).
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowSoundFix), nameof(CanInstallSoundFix))] private string? _soundFixStatus;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanInstallSoundFix))] private bool _soundFixBusy;
    private bool _soundFixDone;

    public bool ShowSoundFix => VlcBootstrap.SoundProblem is not null;
    public string? SoundFixText => VlcBootstrap.SoundProblem;
    public string SoundFixCommand => SoundInstaller.For(VlcBootstrap.SoundPackage)?.Shown ?? "";
    public bool HasSoundFixCommand => SoundFixCommand.Length > 0;
    public bool CanInstallSoundFix => !SoundFixBusy && !_soundFixDone && SoundInstaller.For(VlcBootstrap.SoundPackage)?.OneClick is not null;

    [RelayCommand]
    private async Task InstallSoundFixAsync()
    {
        if (SoundInstaller.For(VlcBootstrap.SoundPackage) is not { OneClick: { } run }) return;
        SoundFixBusy = true;
        SoundFixStatus = T("Installing… confirm with your password in the window that opens.");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var r = await ProcessRunner.RunAsync(run[0], run.Skip(1), null, cts.Token);
            Log.Info($"Sound fix: {string.Join(' ', run)} exited {r.ExitCode}: {(r.StdOut + r.StdErr).Trim()}");
            if (r.ExitCode == 0)
            {
                _soundFixDone = true;
                SoundFixStatus = T("Installed. Restart Savefile to hear sound in your videos.");
            }
            else
                SoundFixStatus = r.ExitCode is 126 or 127
                    ? T("Installing was cancelled. You can run the command above in a terminal instead.")
                    : T("Installing didn't work. Run the command above in a terminal to see why.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Sound fix failed: {ex.Message}");
            SoundFixStatus = T("Installing didn't work. Run the command above in a terminal to see why.");
        }
        finally { SoundFixBusy = false; }
    }
}

/// <summary>How to install libVLC's PulseAudio output on this distribution: the command to show, and a one-click run.</summary>
public sealed record SoundInstaller(string Shown, string[]? OneClick)
{
    public static SoundInstaller? For(string? package) => For(package, File.Exists);

    public static SoundInstaller? For(string? package, Func<string, bool> fileExists)
    {
        if (package is null) return null;
        var pkexec = fileExists("/usr/bin/pkexec") ? "/usr/bin/pkexec" : null;
        string[]? Run(params string[] args) => pkexec is null ? null : args.Prepend(pkexec).ToArray();
        // rpm-ostree (Fedora Atomic, Bazzite) checks first: those systems have no usable dnf for the base system,
        // and a layered package needs a reboot, so it's shown, not run.
        if (fileExists("/usr/bin/rpm-ostree"))
            return new SoundInstaller($"rpm-ostree install {package}", null);
        if (fileExists("/usr/bin/pacman"))
            return new SoundInstaller($"sudo pacman -S {package}", Run("/usr/bin/pacman", "-S", "--needed", "--noconfirm", package));
        if (fileExists("/usr/bin/dnf"))
            return new SoundInstaller($"sudo dnf install {package}", Run("/usr/bin/dnf", "install", "-y", package));
        if (fileExists("/usr/bin/apt-get"))
            return new SoundInstaller($"sudo apt install {package}", Run("/usr/bin/apt-get", "install", "-y", package));
        return null;
    }
}

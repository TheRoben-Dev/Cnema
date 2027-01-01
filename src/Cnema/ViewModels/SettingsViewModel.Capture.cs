using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cnema.ViewModels;

/// <summary>Settings › Clipping on Linux: the capture backend, Wayland shortcuts, and packaged installs.</summary>
public sealed partial class SettingsViewModel
{
    public static bool IsLinux => OperatingSystem.IsLinux();

    public static Choice[] CaptureBackendOptions { get; } =
    {
        new("Automatic", 0), new("ffmpeg (X11 only)", 1), new("gpu-screen-recorder", 2),
    };
    private static readonly string[] BackendIds = { CaptureBackends.Auto, CaptureBackends.Ffmpeg, CaptureBackends.Gsr };

    [ObservableProperty] private Choice _captureBackend = CaptureBackendOptions[0];
    /// <summary>Which backend is in use, why, and what's missing for it.</summary>
    [ObservableProperty] private string _captureStatus = "";
    /// <summary>Why the webcam option is off with this backend, or empty when it works.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CameraAvailable))] private string _cameraUnavailable = "";
    public bool CameraAvailable => CameraUnavailable.Length == 0;

    private string SelectedBackendId => BackendIds[Math.Clamp(CaptureBackend.Value, 0, BackendIds.Length - 1)];
    private BackendChoice SelectedChoice => CaptureBackends.Current(SelectedBackendId);
    private bool UsesGsr => IsLinux && SelectedChoice.Kind == CaptureBackendKind.Gsr;

    partial void OnCaptureBackendChanged(Choice value)
    {
        _ = RefreshCaptureStatusAsync();
        _ = LoadCodecsAsync();
    }

    private static Choice BackendOption(ClipSettings c) => CaptureBackendOptions[Math.Max(0, Array.IndexOf(BackendIds, c.Backend))];

    private void WriteCapture(ClipSettings c) => c.Backend = SelectedBackendId;

    private async Task RefreshCaptureStatusAsync()
    {
        if (!IsLinux) return;
        CaptureStatus = await CaptureProbe.BackendStatusAsync(SelectedBackendId) ?? "";
        var gsr = UsesGsr ? await GsrInfo.FindAsync() : null;
        CameraUnavailable = UsesGsr && gsr is { Camera: false }
            ? T("This version of gpu-screen-recorder can't record a webcam, so the webcam is off with it.")
            : UsesGsr && gsr is null ? T("Install gpu-screen-recorder to use a webcam on Wayland.") : "";
        OnPropertyChanged(nameof(HotkeyHint));
        OnPropertyChanged(nameof(ShowHotkeyCommands));
    }

    /// <summary>The codecs gpu-screen-recorder offers (it picks NVENC or VA-API itself); software is H.264 only.</summary>
    private static CodecOption[] GsrCodecs(bool hardware) => hardware
        ? new[] { new CodecOption("h264", T("GPU (gpu-screen-recorder)"), true), new CodecOption("hevc", T("GPU (gpu-screen-recorder)"), true), new CodecOption("av1", T("GPU (gpu-screen-recorder)"), true) }
        : new[] { new CodecOption("h264", "gpu-screen-recorder (CPU)", false) };

    // ---------- hotkeys on Wayland ----------

    /// <summary>True where a global hotkey can't be grabbed by the app (Wayland, gamescope).</summary>
    public static bool HotkeyNeedsDesktop => CaptureBackends.CurrentSession is LinuxSession.Wayland or LinuxSession.Gamescope;

    public bool ShowHotkeyCommands => HotkeyNeedsDesktop && !GlobalShortcutsPortal.Bound;

    public string HotkeyHint => !HotkeyNeedsDesktop ? ""
        : GlobalShortcutsPortal.Bound
            ? T("Your desktop manages this shortcut (it may have asked you to confirm it). Change it in your system's keyboard shortcut settings, under Savefile.")
            : T("On Wayland, apps can't catch keys while a game has focus. Set the shortcut in your system's keyboard settings and have it run one of these commands:");

    public static string HotkeyCommands =>
        "savefile --save-clip\nsavefile --bookmark\nsavefile --toggle-session\nsavefile --toggle-clipping\nsavefile --screenshot";

    // ---------- packaged installs ----------

    /// <summary>Installed by the system's package manager: it updates Savefile, not the app itself.</summary>
    public static bool IsPackaged => UpdateService.IsPackaged;
    public static bool ShowUpdater => !IsPackaged;
}

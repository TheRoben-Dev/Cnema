using Avalonia.Threading;
using Cnema.Services;

namespace Cnema.ViewModels;

/// <summary>
/// Clipping controls that come from outside the window: "savefile --save-clip" and friends (forwarded by
/// <see cref="SingleInstance"/>), and the desktop's global shortcuts portal on Wayland. Both work while Savefile
/// sits in the tray with no window.
/// </summary>
public sealed partial class MainViewModel
{
    public void RunRemoteAction(RemoteAction action)
    {
        Log.Info($"Remote action: {action}");
        switch (action)
        {
            case RemoteAction.SaveClip:
                if (IsClipRecording) _ = SaveClipCoreAsync(null);
                else ShowToast(T("Clipping isn't on, so there's nothing to save."));
                break;
            case RemoteAction.Bookmark:
                if (Clips.AddBookmark() is { } at)
                {
                    if (_settings.Current.Clip.Sound) PlatformShell.PlayConfirmSound(_settings.Current.Clip.SoundStyle);
                    ShowToast(F("Bookmark added at {0}", Controls.TrimTimeline.FormatTime(at.TotalMilliseconds)));
                }
                else ShowToast(T("Bookmarks go into a session recording, and none is running."));
                break;
            case RemoteAction.ToggleSession:
                if (ToggleSessionCommand.CanExecute(null)) ToggleSessionCommand.Execute(null);
                else ShowToast(T("Switch clipping on to record a session."));
                break;
            case RemoteAction.ToggleClipping:
                ToggleClippingCommand.Execute(null);
                break;
        }
    }

    private bool _portalHooked;

    /// <summary>On Wayland: asks the desktop to bind the shortcuts, once per run (it may ask the user to confirm).</summary>
    private void BindDesktopShortcuts(ClipSettings clip)
    {
        if (!SettingsViewModel.HotkeyNeedsDesktop) return;
        if (!_portalHooked)
        {
            _portalHooked = true;
            GlobalShortcutsPortal.Activated += id => Dispatcher.UIThread.Post(() =>
            {
                var action = id switch
                {
                    GlobalShortcutsPortal.SaveClip => RemoteAction.SaveClip,
                    GlobalShortcutsPortal.Bookmark => RemoteAction.Bookmark,
                    GlobalShortcutsPortal.ToggleSession => RemoteAction.ToggleSession,
                    GlobalShortcutsPortal.ToggleClipping => RemoteAction.ToggleClipping,
                    _ => (RemoteAction?)null,
                };
                if (action is { } a) RunRemoteAction(a);
            });
        }
        var trigger = GlobalShortcutsPortal.Trigger(clip.HotkeyCtrl, clip.HotkeyAlt, clip.HotkeyShift, clip.HotkeyMeta, clip.HotkeyKey);
        _ = GlobalShortcutsPortal.BindOnceAsync(trigger).ContinueWith(_ => Dispatcher.UIThread.Post(RaiseClipState));
    }

    /// <summary>The capture backend and shortcut state, for the diagnostics.</summary>
    private string CaptureDiagnostics() =>
        $"Capture backend: {Clips.Kind} ({Clips.Choice.Reason}); session={CaptureBackends.CurrentSession}; " +
        $"packaged={UpdateService.IsPackaged}; shortcuts portal={GlobalShortcutsPortal.Status}; notifications={LinuxDesktop.Status}";
}

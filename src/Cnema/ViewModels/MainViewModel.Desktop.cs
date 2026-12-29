using Avalonia.Threading;
using Cnema.Models;
using Cnema.Services;

namespace Cnema.ViewModels;

/// <summary>
/// Linux desktop integration: notifications with Open / Trim / Show in folder buttons, and videos opened from
/// outside ("savefile clip.mp4", "savefile --edit clip.mp4", Open with in the file manager). Windows and macOS keep
/// their notifications as they were (<see cref="PlatformShell.Notify"/>).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Asks the app to bring the window up (from a notification button or an open request).</summary>
    public event Action? WindowWanted;

    private bool _desktopHooked;
    private ClipState _lastClipState = ClipState.Off;
    private string? _lastErrorNotified;
    private DateTime _lastErrorNotifiedAt;

    private void HookDesktop()
    {
        if (!OperatingSystem.IsLinux() || _desktopHooked) return;
        _desktopHooked = true;
        LinuxDesktop.ActionInvoked += (action, file, token) => Dispatcher.UIThread.Post(() => OnNotificationButton(action, file, token));
    }

    private void OnNotificationButton(string action, string? file, string? token)
    {
        Log.Info($"Notification button: {action}");
        switch (action)
        {
            case LinuxDesktop.ActionDefault or LinuxDesktop.ActionOpen when file is not null:
                _ = OpenFileAsync(file, false);
                break;
            case LinuxDesktop.ActionTrim when file is not null:
                _ = OpenFileAsync(file, true);
                break;
            case LinuxDesktop.ActionLightcone when file is not null:
                _ = SendFileToLightconeAsync(file);
                break;
            case LinuxDesktop.ActionFolder when file is not null:
                _ = LinuxDesktop.ShowInFolderAsync(file, token);
                break;
            default:
                WindowWanted?.Invoke();
                break;
        }
    }

    /// <summary>"Clip saved" / "Session saved": Linux gets buttons; elsewhere the plain notification as before.</summary>
    private void NotifySaved(string title, string body, string path)
    {
        if (!_settings.Current.Clip.Notify) return;
        if (!OperatingSystem.IsLinux())
        {
            PlatformShell.Notify(title, body);
            return;
        }
        var buttons = new List<LinuxDesktop.Button>
        {
            new(LinuxDesktop.ActionDefault, T("Open")),
            new(LinuxDesktop.ActionOpen, T("Open")),
            new(LinuxDesktop.ActionTrim, T("Trim")),
        };
        // Sent by itself already: no button for it.
        if (ShowLightcone && !SendsNewClips) buttons.Add(new(LinuxDesktop.ActionLightcone, T("Send to Lightcone")));
        buttons.Add(new(LinuxDesktop.ActionFolder, T("Show in folder")));
        // No notification server (Steam Game Mode): the in-app message already said it, as before.
        _ = LinuxDesktop.NotifyAsync(title, body, path, buttons);
    }

    /// <summary>
    /// Linux: when clipping stops with an error, the desktop is told too (a game is usually in front, hiding the
    /// card). Once per error, and the same error at most every 10 minutes, so a recorder that keeps failing doesn't
    /// pile them up.
    /// </summary>
    private void NotifyClipErrorIfNew()
    {
        var state = Clips.State;
        var was = _lastClipState;
        _lastClipState = state;
        if (!OperatingSystem.IsLinux() || state != ClipState.Error || was == ClipState.Error) return;
        if (!_settings.Current.Clip.Notify) return;
        var error = Clips.Error ?? T("Clipping can't run");
        if (error == _lastErrorNotified && DateTime.UtcNow - _lastErrorNotifiedAt < TimeSpan.FromMinutes(10)) return;
        _lastErrorNotified = error;
        _lastErrorNotifiedAt = DateTime.UtcNow;
        var buttons = new[]
        {
            new LinuxDesktop.Button(LinuxDesktop.ActionDefault, T("Open Savefile")),
            new LinuxDesktop.Button(LinuxDesktop.ActionShow, T("Open Savefile")),
        };
        _ = LinuxDesktop.NotifyAsync(T("Clipping can't run"), error, null, buttons, error: true);
    }

    /// <summary>
    /// Plays <paramref name="path"/> (in the Quick player when that's on) or opens it in the editor on the Trim page.
    /// A video in the library opens as its library card, with its tags and favourite; any other video opens on its own.
    /// </summary>
    public async Task OpenFileAsync(string path, bool edit)
    {
        WindowWanted?.Invoke();
        if (!File.Exists(path))
        {
            ShowToast(F("Can't find {0}", Path.GetFileName(path)));
            return;
        }
        if (SettingsEditor is not null)
        {
            SettingsEditor = null;
            ThemeService.Mode = _settings.Current.ThemeMode;
            ThemeService.Apply(_settings.Current.ColorScheme, Accessibility.HighContrast);
        }
        IsSelecting = false;
        var item = await FindOrMakeItemAsync(path);
        if (edit)
        {
            PlayAll = false;
            IsMiniPlayerOpen = false;
            IsPlayerOpen = true;
            await Player.OpenAsync(item);
            Player.ShowTrimPage();
        }
        else await OpenAsync(item);
    }

    private async Task<VideoItemViewModel> FindOrMakeItemAsync(string path)
    {
        var full = Path.GetFullPath(path);
        if (_items.TryGetValue(full, out var known)) return known;
        // A clip saved a moment ago: the library picks it up within a few seconds.
        if (_settings.Current.Folders.Any(f => Under(full, f)))
        {
            for (var i = 0; i < 12 && !_items.ContainsKey(full); i++) await Task.Delay(500);
            if (_items.TryGetValue(full, out var arrived)) return arrived;
        }
        var info = new FileInfo(full);
        var entry = new VideoEntry { Path = full, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
        try { await MediaProbe.ProbeAsync(entry, CancellationToken.None); }
        catch (Exception ex) { Log.Warn($"Probe of {full}: {ex.Message}"); }
        return new VideoItemViewModel(entry);
    }
}

using Avalonia.Threading;
using Cnema.Services;

namespace Cnema.ViewModels;

/// <summary>
/// The screenshot hotkey, and controller buttons that save clips and take screenshots (Settings, Clipping). Pocket's
/// own buttons on Windows are in MainViewModel.Handheld.cs.
/// </summary>
public sealed partial class MainViewModel
{
    private GlobalHotkey? _shotKey;
    private bool _shotKeyRefused;
    private string _shotKeyNow = "";
    private IDisposable? _padListener;
    private readonly PadCombos _combos = new();

    private ScreenshotSettings Shots => _settings.Current.Screenshots;
    private ControllerSettings Controller => _settings.Current.Controller;
    private bool PadsOn => _padListener is not null;

    /// <summary>Brings the screenshot hotkey and the controller buttons in line with the settings.</summary>
    private void ApplyControls()
    {
        var s = Shots;
        var key = Features.Screenshots && !SettingsViewModel.HotkeyNeedsDesktop ? s.KeyText : "";
        if (key != _shotKeyNow || _shotKeyRefused)
        {
            _shotKeyNow = key;
            _shotKey ??= new GlobalHotkey(() => Dispatcher.UIThread.Post(() => _ = TakeScreenshotAsync()));
            _shotKey.Unregister();
            var refusedBefore = _shotKeyRefused;
            _shotKeyRefused = key.Length > 0 && !_shotKey.Register(s.Ctrl, s.Alt, s.Shift, s.Meta, s.Key);
            if (_shotKeyRefused && !refusedBefore) Log.Warn($"Screenshot hotkey {key} was refused: another app has it");
        }
        // With clipping on they're bound together with the clip shortcut.
        if (Features.Screenshots && s.AskDesktop && !_settings.Current.Clip.Enabled) BindDesktopShortcuts(_settings.Current.Clip);

        // A fresh listener: whether back buttons are needed depends on the combos.
        _padListener?.Dispose();
        _padListener = null;
        if (!Features.Controller) return;
        var shot = Features.Screenshots ? Controller.Shot : new List<string>();
        lock (_combos)
        {
            _combos.Clear();
            _combos.Set("clip", PadBinds.ParsePad(Controller.Clip));
            _combos.Set("shot", PadBinds.ParsePad(shot));
        }
        _padListener = PadHub.Listen(OnPadButton, PadBinds.UsesBackButtons(Controller.Clip.Concat(shot)));
    }

    /// <summary>On a background thread, for every button of every controller.</summary>
    private void OnPadButton(int code, bool pressed)
    {
        IReadOnlyList<string> fired;
        lock (_combos) fired = _combos.Feed(code, pressed);
        if (PadHub.Picking) return;
        foreach (var name in fired)
            Dispatcher.UIThread.Post(() => _ = name == "clip" ? PadClipAsync() : TakeScreenshotAsync());
    }

    /// <summary>Is this one of the combos listened for here?</summary>
    private bool OwnsCombo(IReadOnlyCollection<string> combo) => Features.Controller &&
        (PadBinds.Same(combo, Controller.Clip) || Features.Screenshots && PadBinds.Same(combo, Controller.Shot));

    private async Task PadClipAsync()
    {
        if (!IsClipRecording)
        {
            Rumble(3);
            ShowToast(T("Clipping isn't on, so there's nothing to save."));
            return;
        }
        var session = IsSession;
        if (!await SaveClipCoreAsync(null)) Rumble(3);
        else if (session) Rumble(1); // a bookmark; a clip rumbles when it's saved
    }

    private void Rumble(int pulses)
    {
        if (Features.Controller && Controller.Rumble) PadHub.Rumble(pulses);
    }

    public async Task TakeScreenshotAsync()
    {
        if (_takingShot) return;
        _takingShot = true;
        try
        {
            // Ask now, while the game is still in front.
            var game = PlatformShell.FrontmostAppName();
            var path = await ScreenshotService.TakeAsync(Shots.ResolvedFolder, game, Clips.SaveLastFrameAsync);
            if (Shots.Sound) PlatformShell.PlayShotSound();
            Rumble(1);
            Log.Info($"Screenshot saved: {path}");
            ShowToast(T("Screenshot saved"));
            if (ShowLightconeShots && _lightcone.IsConnected)
            {
                ToastSendPath = path;
                KeepToast(8); // long enough to reach for the button
            }
            OnShotSaved(path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Screenshot failed: {ex.Message}");
            Rumble(3);
            var text = F("The screenshot failed: {0}", ex.Message);
            ShowToast(text, null, 8);
            // A game is usually in front, hiding the message above.
            if (_settings.Current.Clip.Notify) PlatformShell.Notify("Savefile", text);
        }
        finally
        {
            _takingShot = false;
        }
    }

    private void DisposeControls()
    {
        _shotKey?.Dispose();
        _padListener?.Dispose();
        _padListener = null;
    }
}

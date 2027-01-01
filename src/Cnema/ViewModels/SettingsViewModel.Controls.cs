using Avalonia.Threading;
using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cnema.ViewModels;

// Settings, Clipping: the screenshot hotkey and folder, and the controller buttons.
public sealed partial class SettingsViewModel
{
    [ObservableProperty] private bool _featureKeyboardBrowse;

    // ---------- screenshots ----------
    [ObservableProperty] private bool _featureScreenshots;
    [ObservableProperty] private bool _shotCtrl;
    [ObservableProperty] private bool _shotAlt;
    [ObservableProperty] private bool _shotShift;
    [ObservableProperty] private bool _shotMeta;
    [ObservableProperty] private string _shotKey = "F8";
    [ObservableProperty] private bool _shotSound;
    [ObservableProperty] private string _shotFolder = "";
    /// <summary>Another app has the saved hotkey.</summary>
    public bool ShotKeyRefused { get; set; }

    [RelayCommand]
    private async Task BrowseShotFolderAsync()
    {
        if (PickFolder is null) return;
        var picked = await PickFolder();
        if (!string.IsNullOrWhiteSpace(picked)) ShotFolder = picked;
    }

    // ---------- controller ----------
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PadStatus))] private bool _featureController;
    [ObservableProperty] private bool _padRumble;
    private List<string> _clipCombo = new(), _shotCombo = new();
    public string ClipComboText => ComboText("clip", _clipCombo);
    public string ShotComboText => ComboText("shot", _shotCombo);
    public bool IsPickingClip => _picking == "clip";
    public bool IsPickingShot => _picking == "shot";
    public bool CanClearClip => _clipCombo.Count > 0 && !IsPickingClip;
    public bool CanClearShot => _shotCombo.Count > 0 && !IsPickingShot;
    /// <summary>Why the last try wasn't kept, or empty.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPadHint))] private string _padHint = "";
    public bool HasPadHint => PadHint.Length > 0;

    public string PadStatus
    {
        get
        {
            if (!FeatureController) return "";
            if (PadHub.Problem is not null) return T("Savefile can't listen to controllers on this computer. The details are in the diagnostics.");
            return PadHub.Pads switch
            {
                0 => T("No controller found yet. Connect one, or wake it with a button."),
                1 => T("Listening to 1 controller."),
                var n => F("Listening to {0} controllers.", n),
            };
        }
    }

    private string ComboText(string which, List<string> combo) =>
        _picking == which ? _held.Count > 0 ? PadBinds.Show(Names(_held)) : T("Hold the buttons together, then let go…")
        : combo.Count > 0 ? PadBinds.Show(combo) : T("Not set");

    private void RaiseCombos()
    {
        foreach (var name in new[] { nameof(ClipComboText), nameof(ShotComboText), nameof(IsPickingClip), nameof(IsPickingShot), nameof(CanClearClip), nameof(CanClearShot) })
            OnPropertyChanged(name);
    }

    private IDisposable? _padWatch;
    private DispatcherTimer? _padTimer;

    /// <summary>While the switch is on and Settings is open, controllers are looked for, so it shows whether yours is found.</summary>
    partial void OnFeatureControllerChanged(bool value)
    {
        if (!value) { StopControls(); return; }
        _padWatch ??= PadHub.Listen((_, _) => { }, backButtons: false);
        if (_padTimer is null)
        {
            _padTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
            _padTimer.Tick += (_, _) => { OnPropertyChanged(nameof(PadStatus)); CheckPick(); };
        }
        _padTimer.Start();
    }

    /// <summary>Settings closes (or the switch went off): nothing here listens any more.</summary>
    public void StopControls()
    {
        StopPick();
        _padTimer?.Stop();
        _padWatch?.Dispose();
        _padWatch = null;
    }

    // ---------- picking a combo ----------
    private string? _picking;
    private IDisposable? _pickListener;
    private DispatcherTimer? _pickDone;
    private DateTime _pickStarted;
    private readonly HashSet<int> _down = new();
    /// <summary>Every button pressed since the first one, the combo in the making.</summary>
    private readonly HashSet<int> _held = new();

    private static List<string> Names(IEnumerable<int> codes) =>
        codes.Select(PadBinds.PadName).OfType<string>()
            .OrderBy(n => Array.IndexOf(ButtonOrder, n) is var i and >= 0 ? i : 99).ToList();
    private static readonly string[] ButtonOrder =
        { "select", "start", "guide", "l1", "r1", "l2", "r2", "l3", "r3", "l4", "r4", "l5", "r5", "pl", "pr", "up", "down", "left", "right", "a", "b", "x", "y" };

    /// <summary>"Change" (or "Cancel" while it waits): the next buttons held together become the combo.</summary>
    [RelayCommand]
    private void PickCombo(string which)
    {
        var again = _picking == which;
        StopPick();
        if (again) return;
        PadHint = "";
        _picking = which;
        _pickStarted = DateTime.UtcNow;
        PadHub.Picking = true;
        _pickListener = PadHub.Listen((code, pressed) => Dispatcher.UIThread.Post(() => Picked(code, pressed)), backButtons: true);
        RaiseCombos();
    }

    internal void Picked(int code, bool pressed)
    {
        // What was already held when it began isn't meant.
        if (_picking is null || DateTime.UtcNow - _pickStarted < TimeSpan.FromMilliseconds(250)) return;
        if (pressed)
        {
            _pickDone?.Stop();
            _down.Add(code);
            _held.Add(code);
            RaiseCombos();
            return;
        }
        _down.Remove(code);
        if (_down.Count > 0 || _held.Count == 0) return;
        // A back button can be reported twice, a moment apart: wait that moment out.
        if (_pickDone is null)
        {
            _pickDone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _pickDone.Tick += (_, _) => FinishPick();
        }
        _pickDone.Stop();
        _pickDone.Start();
    }

    internal void FinishPick()
    {
        var (which, names) = (_picking, Names(_held));
        StopPick();
        if (which is null || names.Count == 0 || names is ["b"]) return; // B on its own: never mind
        if (names.Count == 1 && !PadBinds.IsBackButton(names[0]))
        {
            PadHint = F("{0} on its own would go off all the time in games. Hold two or more buttons together, or use a back button.", PadBinds.Show(names));
            return;
        }
        if (which == "clip") _clipCombo = names; else _shotCombo = names;
        RaiseCombos();
    }

    /// <summary>Nothing pressed for a while: stop waiting, or the real combos would stay quiet.</summary>
    private void CheckPick()
    {
        if (_picking is not null && _held.Count == 0 && DateTime.UtcNow - _pickStarted > TimeSpan.FromSeconds(20)) StopPick();
    }

    private void StopPick()
    {
        if (_picking is null) return;
        _picking = null;
        _pickDone?.Stop();
        _pickListener?.Dispose();
        _pickListener = null;
        _down.Clear();
        _held.Clear();
        PadHub.Picking = false;
        RaiseCombos();
    }

    /// <summary>Esc while a combo is being picked; false when none is.</summary>
    public bool CancelPick()
    {
        if (_picking is null) return false;
        StopPick();
        return true;
    }

    [RelayCommand]
    private void ClearCombo(string which)
    {
        if (which == "clip") _clipCombo = new(); else _shotCombo = new();
        PadHint = "";
        RaiseCombos();
    }

    [RelayCommand]
    private void DefaultCombos()
    {
        StopPick();
        _clipCombo = ControllerSettings.DefaultClip.ToList();
        _shotCombo = ControllerSettings.DefaultShot.ToList();
        PadHint = "";
        RaiseCombos();
    }

    // ---------- load and save ----------

    private void LoadControls(AppSettings settings)
    {
        var (s, p, f) = (settings.Screenshots, settings.Controller, settings.Features);
        FeatureKeyboardBrowse = f.KeyboardBrowse;
        FeatureScreenshots = f.Screenshots;
        (ShotCtrl, ShotAlt, ShotShift, ShotMeta) = (s.Ctrl, s.Alt, s.Shift, s.Meta);
        ShotKey = Keys.Contains(s.Key) ? s.Key : "F8";
        ShotSound = s.Sound;
        ShotFolder = s.ResolvedFolder;
        PadRumble = p.Rumble;
        _clipCombo = p.Clip.ToList();
        _shotCombo = p.Shot.ToList();
        FeatureController = f.Controller;
    }

    private string? ControlsProblem(IReadOnlyCollection<string> clipKeys)
    {
        if (FeatureScreenshots)
        {
            if (!(ShotCtrl || ShotAlt || ShotShift || ShotMeta) && ShotKey.Length == 1)
                return T("Add at least one modifier to the screenshot hotkey, or a plain letter would stop working everywhere else.");
            if (clipKeys.Contains(ClipSettings.FormatHotkey(ShotCtrl, ShotAlt, ShotShift, ShotMeta, ShotKey)))
                return T("The screenshot hotkey uses the same keys as a save-clip hotkey. Give each one its own.");
        }
        if (FeatureController && PadBinds.Same(_clipCombo, _shotCombo))
            return T("Clips and screenshots use the same controller buttons. Give each one its own.");
        return null;
    }

    private void WriteControls(AppSettings settings)
    {
        var s = settings.Screenshots;
        (s.Ctrl, s.Alt, s.Shift, s.Meta, s.Key, s.Sound) = (ShotCtrl, ShotAlt, ShotShift, ShotMeta, ShotKey, ShotSound);
        s.Folder = string.IsNullOrWhiteSpace(ShotFolder) || ShotFolder.Trim() == ScreenshotSettings.DefaultFolder ? "" : ShotFolder.Trim();
        var p = settings.Controller;
        (p.Clip, p.Shot, p.Rumble) = (_clipCombo.ToList(), _shotCombo.ToList(), PadRumble);
    }
}

using Pocket.Core;
using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>
/// Records a button combo: hold the buttons (or keys) you want, let go, done. Used for the clip
/// and screenshot binds. While it is open the clipping service ignores the buttons, so trying a
/// combo doesn't save a clip.
/// </summary>
public partial class BindPage : CardPage
{
    private readonly string _title;
    private readonly bool _keys;
    private readonly Action<List<string>> _done;
    private readonly HashSet<string> _held = new();
    private readonly List<string> _combo = new();
    private Label? _shown;
    private Label? _hint;
    private bool _armed;
    private double _closeIn = -1;
    private double _finishIn = -1;
    private Label? _heard;
    private int _heardShown = -1;
    private ulong _openedMs;
    // Controller buttons are also read straight from the devices, the way the clipping service hears
    // them in a game. That is what catches a back button that is set to nothing in Steam.
    private EvdevListener? _raw;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(int Code, bool Pressed)> _rawQueue = new();

    /// <param name="keys">True: a keyboard shortcut. False: controller buttons.</param>
    public BindPage(string title, bool keys, Action<List<string>> done)
    {
        _title = title;
        _keys = keys;
        _done = done;
    }

    public override IEnumerable<(string Action, string Label)> Hints => [];

    public override bool ShowsAccept => false;

    protected override float CardWidth => 640;

    protected override void Build()
    {
        var col = MakeCard(_title, _keys
            ? "Press the keys together, then let go. Use at least one of Ctrl, Shift, Alt or Super, plus one more key. F13 to F24 and Print Screen work on their own."
            : DesktopApp.Used ? "Hold the buttons together, then let go. Use two or more, so it never fires by accident."
            : "Hold the buttons together, then let go. Two or more buttons work best, so it never fires by accident. A back button or paddle works on its own, even when it is set to nothing in Steam.");
        var plate = new PanelContainer();
        var box = UiTheme.Box(UiTheme.Spec.Light ? UiTheme.PanelHi : UiTheme.Bg, 0, 16);
        box.ContentMarginTop = box.ContentMarginBottom = 22;
        plate.AddThemeStyleboxOverride("panel", box);
        _shown = UiTheme.Heading("…", 30, UiTheme.AccentText);
        _shown.HorizontalAlignment = HorizontalAlignment.Center;
        plate.AddChild(_shown);
        col.AddChild(plate);
        _hint = UiTheme.Label(_keys ? "Waiting for keys… (Esc on its own cancels)" : "Waiting for buttons… (B on its own cancels)", UiTheme.SmallSize + 1, UiTheme.Dim, wrap: true);
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        col.AddChild(_hint);
        if (!_keys && !DesktopApp.Used)
        {
            _heard = UiTheme.Label("", UiTheme.SmallSize, UiTheme.Dim, wrap: true);
            _heard.HorizontalAlignment = HorizontalAlignment.Center;
            col.AddChild(_heard);
        }
        _openedMs = Time.GetTicksMsec();
        App.Service.PauseBinds(true);
        if (!_keys && !DesktopApp.Used)
        {
            _raw = new EvdevListener((pad, code, pressed) =>
            {
                if (pad)
                {
                    _rawQueue.Enqueue((code, pressed));
                }
            }, backButtons: true);
        }
    }

    /// <summary>For the smoke test: a press as the raw devices would report it.</summary>
    public void RawForTest(int code, bool pressed) => _rawQueue.Enqueue((code, pressed));

    public override void _ExitTree()
    {
        _raw?.Dispose();
        _raw = null;
        App.Service.PauseBinds(false);
    }

    public override void FocusDefault()
    {
    }

    public override bool OnBack() => true;  // B is a button like any other here; see _Input

    private static string? PadId(JoyButton b) => b switch
    {
        JoyButton.A => "a", JoyButton.B => "b", JoyButton.X => "x", JoyButton.Y => "y",
        JoyButton.Back => "select", JoyButton.Start => "start", JoyButton.Guide => "guide",
        JoyButton.LeftStick => "l3", JoyButton.RightStick => "r3",
        JoyButton.LeftShoulder => "l1", JoyButton.RightShoulder => "r1",
        JoyButton.DpadUp => "up", JoyButton.DpadDown => "down", JoyButton.DpadLeft => "left", JoyButton.DpadRight => "right",
        _ => null,
    };

    private static string? KeyId(Key k)
    {
        if (k is >= Key.A and <= Key.Z)
        {
            return ((char)('a' + (k - Key.A))).ToString();
        }
        if (k is >= Key.Key0 and <= Key.Key9)
        {
            return ((char)('0' + (k - Key.Key0))).ToString();
        }
        if (k is >= Key.F1 and <= Key.F24)
        {
            return "f" + (k - Key.F1 + 1);
        }
        return k switch
        {
            Key.Ctrl => "ctrl", Key.Shift => "shift", Key.Alt => "alt", Key.Meta => "super",
            Key.Space => "space", Key.Tab => "tab", Key.Enter => "enter", Key.Backspace => "backspace", Key.Escape => "esc",
            Key.Home => "home", Key.End => "end", Key.Pageup => "pageup", Key.Pagedown => "pagedown", Key.Insert => "insert", Key.Delete => "delete",
            Key.Up => "up", Key.Down => "down", Key.Left => "left", Key.Right => "right",
            Key.Print => "print", Key.Scrolllock => "scrolllock", Key.Pause => "pause", Key.Menu => "menu",
            Key.Minus => "minus", Key.Equal => "equal", Key.Comma => "comma", Key.Period => "period", Key.Slash => "slash",
            Key.Semicolon => "semicolon", Key.Apostrophe => "apostrophe", Key.Quoteleft => "grave",
            Key.Bracketleft => "leftbrace", Key.Bracketright => "rightbrace", Key.Backslash => "backslash",
            _ => null,
        };
    }

    public override void _Input(InputEvent e)
    {
        if (App.TopOrNull != this || _closeIn >= 0)
        {
            return;
        }
        string? id = null;
        var pressed = false;
        switch (e)
        {
            case InputEventJoypadButton jb when !_keys:
                id = PadId(jb.ButtonIndex);
                pressed = jb.Pressed;
                break;
            case InputEventJoypadMotion jm when !_keys && jm.Axis is JoyAxis.TriggerLeft or JoyAxis.TriggerRight:
                id = jm.Axis == JoyAxis.TriggerLeft ? "l2" : "r2";
                pressed = jm.AxisValue > 0.6f;
                if (pressed == _held.Contains(id))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                break;
            case InputEventKey { Echo: false } key when _keys:
                id = KeyId(key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode);
                pressed = key.Pressed;
                break;
            case InputEventKey { Pressed: true, Keycode: Key.Escape } when !_keys:
                GetViewport().SetInputAsHandled();
                App.Close(this);
                return;
            case InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.B } when _keys:
                GetViewport().SetInputAsHandled();
                App.Close(this);
                return;
            case InputEventKey or InputEventJoypadButton or InputEventJoypadMotion:
                GetViewport().SetInputAsHandled();
                return;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
        if (id != null)
        {
            Handle(id, pressed);
        }
    }

    /// <summary>One press or release, from Godot or from the raw devices. The same button may arrive from both.</summary>
    private void Handle(string id, bool pressed)
    {
        // The press that opened this page is still on its way up: ignore until things are quiet.
        if (!_armed)
        {
            if (!pressed || Time.GetTicksMsec() - _openedMs < 250)
            {
                return;
            }
            _armed = true;
        }
        if (pressed)
        {
            _finishIn = -1;
            if (!_held.Add(id))
            {
                return;
            }
            if (!_combo.Contains(id))
            {
                _combo.Add(id);
            }
            _shown!.Text = Show(_combo);
            Feedback.Play(Cue.Move);
        }
        else if (_held.Remove(id) && _held.Count == 0)
        {
            _finishIn = 0.12;  // a moment for the same release to arrive from the other source
        }
    }

    private string Show(List<string> combo) => _keys ? Binds.ShowKeys(Order(combo)) : MochiTalk.PadCombo(combo);

    private static string Order(List<string> keys) =>
        Binds.ParseKeysLoose(keys) is { } codes ? Binds.FormatKeys(codes) : string.Join('+', keys);

    private void Finish()
    {
        var combo = _combo.ToList();
        _combo.Clear();
        // A lone B (or Esc) cancels.
        if (combo.Count == 1 && combo[0] == (_keys ? "esc" : "b"))
        {
            App.Close(this);
            return;
        }
        string? problem = null;
        if (_keys)
        {
            var codes = Binds.ParseKeys(string.Join('+', combo));
            if (codes == null || !codes.Any(Binds.IsModifier) && !(codes.Count == 1 && codes.All(Binds.IsSpareKey)))
            {
                problem = "Use Ctrl, Shift, Alt or Super together with one more key.";
            }
            else if (DesktopApp.Used && codes.Count(c => !Binds.IsModifier(c)) > 1)
            {
                problem = "Windows takes one key besides Ctrl, Shift, Alt and Super.";
            }
            else
            {
                combo = [.. Binds.FormatKeys(codes).Split('+')];
            }
        }
        else if (DesktopApp.Used && combo.Count < 2)
        {
            problem = "One button on its own would fire all the time. Hold two or more.";
        }
        else if (combo.Count < 2 && !Binds.IsBackButton(combo[0]))
        {
            problem = "One button on its own would fire all the time. Hold two or more.";
        }
        if (problem != null)
        {
            _hint!.Text = problem;
            _hint.AddThemeColorOverride("font_color", UiTheme.Warn);
            _shown!.Text = "…";
            Feedback.Play(Cue.Error);
            return;
        }
        _shown!.Text = Show(combo);
        _hint!.Text = "Saved.";
        _hint.AddThemeColorOverride("font_color", UiTheme.Good);
        Feedback.Play(Cue.Success);
        _done(combo);
        _closeIn = 0.6;
    }

    public override void _Process(double delta)
    {
        if (_raw != null && _heard != null && _raw.Pads * 100 + _raw.BackButtonDevices is var heard && heard != _heardShown)
        {
            _heardShown = heard;
            _heard.Text = Loc.F("Listening straight to {0} controllers, {1} with back buttons.", _raw.Pads, _raw.BackButtonDevices);
        }
        while (_rawQueue.TryDequeue(out var raw))
        {
            if (App.TopOrNull == this && _closeIn < 0 && Binds.PadName(raw.Code) is { } id)
            {
                Handle(id, raw.Pressed);
            }
        }
        if (_finishIn >= 0)
        {
            _finishIn -= delta;
            if (_finishIn < 0)
            {
                _finishIn = -1;
                if (_held.Count == 0 && _combo.Count > 0)
                {
                    Finish();
                }
            }
        }
        if (_closeIn >= 0)
        {
            _closeIn -= delta;
            if (_closeIn < 0)
            {
                _closeIn = -1;
                SetProcess(false);
                App.Close(this);
            }
        }
    }
}

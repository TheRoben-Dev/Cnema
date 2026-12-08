using Godot;
using Pocket.App.Playback;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>
/// The trimmer: the clip on top, a film strip below with a start and an end. Move along the
/// strip with left and right (the triggers go frame by frame), press the left bumper to start
/// the clip here and the right bumper to end it here, A to watch what's kept, then save it as a
/// new clip or over the old one (which goes to the bin, not away).
/// </summary>
public partial class TrimScreen : Screen
{
    private readonly ClipItem _item;
    private readonly GalleryScreen? _gallery;
    private Timeline? _timeline;
    private Label? _range;
    private Label? _now;
    private double _start;
    private double _end;
    private bool _ready;
    private bool _previewing;
    private int _held;
    private ulong _lastStepMs;

    public TrimScreen(ClipItem item, GalleryScreen? gallery)
    {
        _item = item;
        _gallery = gallery;
        FocusMode = FocusModeEnum.All;
    }

    private int _session = -1;

    public override bool FullScreen => true;

    public override bool OwnsBumpers => true;

    private static ClipPlayer Player => ClipPlayer.Instance;

    private bool Changed => _ready && (_start > 0.05 || _end < Player.Duration - 0.05);

    protected override void Build()
    {
        var bg = new ColorRect { Color = UiTheme.Spec.Light ? new Color("17151f") : UiTheme.Bg.Darkened(0.35f), MouseFilter = MouseFilterEnum.Ignore };
        bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(bg);
        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right" })
        {
            margin.AddThemeConstantOverride("margin_" + side, 34);
        }
        margin.AddThemeConstantOverride("margin_top", 20);
        margin.AddThemeConstantOverride("margin_bottom", 14);
        AddChild(margin);
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);
        margin.AddChild(col);

        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 14);
        var title = UiTheme.Heading(Loc.T("Trim") + "  ·  " + _item.Display, 22, Colors.White);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        head.AddChild(title);
        _now = UiTheme.Label("", UiTheme.FontSize - 1, new Color(1, 1, 1, 0.75f));
        head.AddChild(_now);
        col.AddChild(head);

        // The picture, in a rounded frame.
        var frame = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        var box = new StyleBoxFlat { BgColor = Colors.Black, AntiAliasing = true };
        box.SetCornerRadiusAll(18);
        box.ContentMarginLeft = box.ContentMarginRight = box.ContentMarginTop = box.ContentMarginBottom = 6;
        frame.AddThemeStyleboxOverride("panel", box);
        frame.AddChild(new VideoView(background: false));
        col.AddChild(frame);

        _range = UiTheme.Label("", UiTheme.FontSize, Colors.White);
        _range.HorizontalAlignment = HorizontalAlignment.Center;
        col.AddChild(_range);

        _timeline = new Timeline { Trim = true };
        _timeline.Scrubbed += t =>
        {
            StopPreview();
            Player.Seek(t);
        };
        col.AddChild(_timeline);

        var hints = new HintBar { Modulate = new Color(1, 1, 1, 0.92f) };
        hints.SetHints(
        [
            ("ui_left", "Move"), (Pad.Triggers, "Frame"), (Pad.TabPrev, "Start here"), (Pad.TabNext, "End here"),
            (Pad.Accept, "Preview"), (Pad.Tertiary, "Reset"), (Pad.Secondary, "Save"), (Pad.Back, "Back"),
        ]);
        col.AddChild(hints);

        Player.Volume = 100;
        Player.Play(_item.Path, paused: true);
        _session = Player.Session;
        _ready = false;
        LoadStrip();
    }

    private async void LoadStrip()
    {
        var duration = _item.Duration > 0 ? _item.Duration : (await MediaTools.ProbeAsync(_item.Path))?.Seconds ?? 0;
        if (duration <= 0)
        {
            return;
        }
        var dir = App.Paths.ThumbsDir;
        string key;
        try
        {
            key = MediaTools.CacheKey(_item.Path, _item.Size, File.GetLastWriteTimeUtc(_item.Path));
        }
        catch (IOException)
        {
            return;
        }
        var file = Path.Combine(dir, key + ".strip.jpg");
        if (!File.Exists(file) && !await MediaTools.FilmStripAsync(_item.Path, file, duration, 14, 168))
        {
            return;
        }
        var image = await Task.Run(() => Image.LoadFromFile(file));
        if (IsInstanceValid(this) && _timeline != null && IsInstanceValid(_timeline) && image != null && !image.IsEmpty())
        {
            _timeline.Strip = ImageTexture.CreateFromImage(image);
        }
    }

    public override void _ExitTree() => Player.StopIf(_session);

    public override void FocusDefault() => GrabFocus();

    public override void _Process(double delta)
    {
        if (_timeline == null || !IsVisibleInTree())
        {
            return;
        }
        if (!_ready && Player.Duration > 0)
        {
            _ready = true;
            _start = 0;
            _end = Player.Duration;
            _timeline.Duration = Player.Duration;
            _timeline.Start = _start;
            _timeline.End = _end;
            ShowRange();
        }
        _timeline.Position_ = Player.Position;
        _now!.Text = Fmt.Precise(Player.Position);
        if (_previewing && (Player.Position >= _end - 0.02 || Player.Ended))
        {
            // The kept part plays round and round until you press something.
            Player.Seek(_start);
            Player.Paused = false;
        }
    }

    private void ShowRange()
    {
        _range!.Text = $"{Loc.T("Start")} {Fmt.Precise(_start)}     {Loc.T("End")} {Fmt.Precise(_end)}     {Loc.T("Length")} {Fmt.Precise(_end - _start)}";
    }

    private void StopPreview()
    {
        if (_previewing)
        {
            _previewing = false;
            Player.Paused = true;
        }
    }

    public override void _GuiInput(InputEvent e)
    {
        if (!_ready)
        {
            return;
        }
        if (e.IsActionPressed(Pad.Accept))
        {
            if (_previewing)
            {
                StopPreview();
            }
            else
            {
                _previewing = true;
                Player.Seek(_start);
                Player.Paused = false;
            }
        }
        else if (e.IsActionPressed("ui_left", true) || e.IsActionPressed("ui_right", true))
        {
            // Holding speeds up: half a second, then one, then three per step.
            var now = Time.GetTicksMsec();
            _held = now - _lastStepMs < 260 ? _held + 1 : 0;
            _lastStepMs = now;
            var step = _held > 24 ? 3.0 : _held > 8 ? 1.0 : 0.5;
            Move(e.IsAction("ui_left") ? -step : step);
        }
        else if (e.IsActionPressed(Pad.SeekBack, true))
        {
            StopPreview();
            Player.Step(-1);
            _timeline!.Nudge();
        }
        else if (e.IsActionPressed(Pad.SeekForward, true))
        {
            StopPreview();
            Player.Step(1);
            _timeline!.Nudge();
        }
        else
        {
            return;
        }
        AcceptEvent();
    }

    private void Move(double by)
    {
        StopPreview();
        Player.Seek(Player.Position + by);
        _timeline!.Nudge();
        Feedback.Play(Cue.Move);
    }

    public override void OnAction(string action)
    {
        if (!_ready)
        {
            return;
        }
        var at = Player.Position;
        if (action == Pad.TabPrev)
        {
            StopPreview();
            if (at >= _end - 0.2)
            {
                App.Error("The start has to come before the end.");
                return;
            }
            _start = at;
            _timeline!.Start = at;
            Feedback.Play(Cue.Toggle);
            ShowRange();
        }
        else if (action == Pad.TabNext)
        {
            StopPreview();
            if (at <= _start + 0.2)
            {
                App.Error("The end has to come after the start.");
                return;
            }
            _end = at;
            _timeline!.End = at;
            Feedback.Play(Cue.Toggle);
            ShowRange();
        }
        else if (action == Pad.Tertiary)
        {
            StopPreview();
            _start = 0;
            _end = Player.Duration;
            _timeline!.Start = _start;
            _timeline.End = _end;
            ShowRange();
        }
        else if (action == Pad.Secondary)
        {
            StopPreview();
            if (!Changed)
            {
                App.Toast("Nothing to trim yet: set a start or an end first.");
                return;
            }
            App.Push(new ChoicePage("Save the trimmed clip", Loc.F("{0} of {1} is kept.", Fmt.Precise(_end - _start), Fmt.Precise(Player.Duration)),
            [
                ("Save as a new clip", () => Save(replace: false)),
                ("Replace the original (it goes to the bin)", () => Save(replace: true)),
                ("Keep trimming", () => { }),
            ]));
        }
    }

    public override bool OnBack()
    {
        StopPreview();
        if (!Changed)
        {
            return false;
        }
        App.Push(new ChoicePage("Leave without saving?", null,
        [
            ("Keep trimming", () => { }),
            ("Leave", () => App.Close(this)),
        ]));
        return true;
    }

    private void Save(bool replace)
    {
        var (start, end) = (_start, _end);
        var item = _item;
        var gallery = _gallery;
        var dir = Path.GetDirectoryName(item.Path)!;
        var output = ClipLibrary.FreePath(dir, Path.GetFileNameWithoutExtension(item.Path) + " " + Loc.T("trimmed"), ".mp4");
        Player.Stop();
        App.Busy(Loc.T("Saving your clip"), async (progress, ct) =>
        {
            await MediaTools.TrimAsync(item.Path, output, start, end, progress, ct);
            return output;
        }, saved =>
        {
            try
            {
                // Same moment in time as the original, so it sits next to it in the gallery.
                File.SetLastWriteTime(saved, item.Created);
                if (replace)
                {
                    App.Bin.Delete(item.Path);
                    Thumbs.Instance.Forget(item.Path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("after trim: " + e.Message);
            }
            App.Library.Adopt(saved, item, replace);
            App.Close(this);
            App.Success(replace ? "Trimmed. The original waits in the bin." : "Saved as a new clip.");
            if (gallery != null && IsInstanceValid(gallery))
            {
                Callable.From(() =>
                {
                    if (IsInstanceValid(gallery) && gallery.IsInsideTree())
                    {
                        gallery.FocusPath(saved);
                        gallery.MochiReact(MochiMood.Proud, "Nice cut! That one's *all killer, no filler* now.");
                    }
                }).CallDeferred();
            }
        });
    }
}

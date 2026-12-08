using Pocket.Core;
using Godot;
using Pocket.App.Playback;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>
/// Watching a clip, full screen. A pauses, left and right jump five seconds, the triggers step a
/// frame at a time, the bumpers go to the previous and next clip. The controls fade away while
/// it plays and come back on any press.
/// </summary>
public partial class PlayerScreen : Screen
{
    private IReadOnlyList<ClipItem> _items;
    private int _index;
    private readonly GalleryScreen? _gallery;
    private Timeline? _timeline;
    private Label? _title;
    private Label? _sub;
    private Label? _time;
    private Control? _controls;
    private Control? _star;
    private Control? _big;
    private double _idle;
    private float _shown = 1;
    private float _bigFlash;
    private string _bigIcon = "";

    public PlayerScreen(IReadOnlyList<ClipItem> items, int index, GalleryScreen? gallery)
    {
        _items = items;
        _index = index;
        _gallery = gallery;
        FocusMode = FocusModeEnum.All;
    }

    private int _session = -1;

    public override bool FullScreen => true;

    public override bool OwnsBumpers => true;

    private ClipItem Item => _items[_index];

    private static ClipPlayer Player => ClipPlayer.Instance;

    protected override void Build()
    {
        var view = new VideoView();
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(view);

        // The big play/pause mark in the middle, flashing on each press.
        _big = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _big.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _big.Draw += DrawBig;
        AddChild(_big);

        _controls = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _controls.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_controls);

        // Top: title and date on a flat translucent plate.
        var top = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        var plate = UiTheme.Box(new Color(0.07f, 0.06f, 0.1f, 0.78f), 0, 18);
        plate.ContentMarginLeft = plate.ContentMarginRight = 20;
        plate.ContentMarginTop = plate.ContentMarginBottom = 12;
        top.AddThemeStyleboxOverride("panel", plate);
        top.SetAnchorsPreset(LayoutPreset.TopLeft);
        top.Position = new Vector2(28, 24);
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 14);
        _star = new Control { CustomMinimumSize = new Vector2(26, 26), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        _star.Draw += () => ClipArt.Star(_star, new Vector2(13, 13), 12, UiTheme.Gold);
        head.AddChild(_star);
        var names = new VBoxContainer();
        names.AddThemeConstantOverride("separation", 0);
        _title = UiTheme.Heading("", 22, Colors.White);
        _sub = UiTheme.Label("", UiTheme.SmallSize, new Color(1, 1, 1, 0.7f));
        names.AddChild(_title);
        names.AddChild(_sub);
        head.AddChild(names);
        top.AddChild(head);
        _controls.AddChild(top);

        // Bottom: scrub bar, time, button hints.
        var bottom = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
        var bar = UiTheme.Box(new Color(0.07f, 0.06f, 0.1f, 0.78f), 0, 22);
        bar.ContentMarginLeft = bar.ContentMarginRight = 22;
        bar.ContentMarginTop = 12;
        bar.ContentMarginBottom = 10;
        bottom.AddThemeStyleboxOverride("panel", bar);
        bottom.SetAnchorsPreset(LayoutPreset.BottomWide);
        bottom.OffsetLeft = 28;
        bottom.OffsetRight = -28;
        bottom.OffsetBottom = -22;
        bottom.GrowVertical = GrowDirection.Begin;
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 4);
        bottom.AddChild(col);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 14);
        _timeline = new Timeline { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _timeline.Scrubbed += t =>
        {
            Player.Seek(t, exact: false);
            Wake();
        };
        row.AddChild(_timeline);
        _time = UiTheme.Label("0:00 / 0:00", UiTheme.SmallSize + 1, Colors.White);
        _time.CustomMinimumSize = new Vector2(104, 0);
        _time.HorizontalAlignment = HorizontalAlignment.Right;
        _time.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(_time);
        col.AddChild(row);
        var hints = new HintBar { Modulate = new Color(1, 1, 1, 0.92f) };
        hints.SetHints(
        [
            (Pad.Accept, "Pause"), ("ui_left", "5 s"), (Pad.Triggers, "Frame"), (Pad.Bumpers, "Other clips"),
            (Pad.Tertiary, "Favourite"), (Pad.Secondary, "Trim"), (Pad.Menu, "More"), (Pad.Back, "Back"),
        ]);
        col.AddChild(hints);
        _controls.AddChild(bottom);

        Player.Finished += OnFinished;
        Player.LoadFailed += OnFailed;
        Load();
    }

    public override void _ExitTree()
    {
        Player.Finished -= OnFinished;
        Player.LoadFailed -= OnFailed;
        Player.StopIf(_session);
        // Back in the gallery, the card of the clip you ended on has focus.
        if (_gallery != null && IsInstanceValid(_gallery) && _index < _items.Count)
        {
            var path = Item.Path;
            var g = _gallery;
            Callable.From(() =>
            {
                if (IsInstanceValid(g) && g.IsInsideTree())
                {
                    g.FocusPath(path);
                }
            }).CallDeferred();
        }
    }

    private void OnFinished()
    {
        Wake();
        Flash("replay");
    }

    private void OnFailed(string file, string why) => Callable.From(() =>
    {
        App.Error(Loc.T("This clip can't be played:") + " " + why);
        if (App.TopOrNull == this)
        {
            App.Pop();
        }
    }).CallDeferred();

    private void Load()
    {
        var item = Item;
        _title!.Text = item.Display;
        _sub!.Text = (item.Title.Length > 0 && item.Game != ClipLibrary.Other ? item.Game + "  ·  " : "") + Fmt.When(item.Created) + $"  ·  {_index + 1}/{_items.Count}";
        _star!.Visible = item.Favourite;
        Player.Volume = 100;
        Player.Play(item.Path);
        _session = Player.Session;
        if (item.IsNew)
        {
            App.Library.MarkSeen(item);
        }
        Wake();
    }

    private void Step(int dir)
    {
        var next = _index + dir;
        if (next < 0 || next >= _items.Count)
        {
            Feedback.Play(Cue.Error);
            return;
        }
        _index = next;
        Feedback.Play(Cue.Tab);
        Load();
    }

    private void Wake()
    {
        _idle = 0;
    }

    private void Flash(string icon)
    {
        _bigIcon = icon;
        _bigFlash = 1;
        _big?.QueueRedraw();
    }

    public override void FocusDefault() => GrabFocus();

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } or InputEventScreenTouch { Pressed: true })
        {
            if (_shown < 0.5f)
            {
                Wake();
            }
            else
            {
                TogglePause();
            }
            AcceptEvent();
            return;
        }
        if (e.IsActionPressed(Pad.Accept))
        {
            TogglePause();
        }
        else if (e.IsActionPressed("ui_left", true))
        {
            Seek(-5);
        }
        else if (e.IsActionPressed("ui_right", true))
        {
            Seek(5);
        }
        else if (e.IsActionPressed(Pad.SeekBack, true))
        {
            Frame(-1);
        }
        else if (e.IsActionPressed(Pad.SeekForward, true))
        {
            Frame(1);
        }
        else if (e.IsActionPressed("ui_up") || e.IsActionPressed("ui_down"))
        {
            Wake();
        }
        else
        {
            return;
        }
        AcceptEvent();
    }

    private void TogglePause()
    {
        Wake();
        if (Player.Ended)
        {
            Player.Paused = false;
            Flash("play");
            return;
        }
        Player.Paused = !Player.Paused;
        Flash(Player.Paused ? "pause" : "play");
    }

    private void Seek(double by)
    {
        Wake();
        Player.Seek(Player.Position + by, exact: false);
        _timeline?.Nudge();
        Feedback.Play(Cue.Move);
    }

    private void Frame(int dir)
    {
        Wake();
        if (!Player.Paused)
        {
            Player.Paused = true;
        }
        Player.Step(dir);
        _timeline?.Nudge();
    }

    public override void OnAction(string action)
    {
        Wake();
        if (action == Pad.TabPrev)
        {
            Step(-1);
        }
        else if (action == Pad.TabNext)
        {
            Step(1);
        }
        else if (action == Pad.Tertiary)
        {
            var on = !Item.Favourite;
            App.Library.SetFavourite(Item, on);
            ReplaceItem(Item with { Favourite = on });
            _star!.Visible = on;
            Feedback.Play(on ? Cue.Star : Cue.Toggle);
            App.Toast(on ? "Added to favourites" : "Removed from favourites");
        }
        else if (action == Pad.Secondary)
        {
            Player.Paused = true;
            var item = Item;
            App.Pop();
            ItemMenu.Trim(item, _gallery);
        }
        else if (action == Pad.Menu)
        {
            Player.Paused = true;
            App.Push(ItemMenu.For(Item, _gallery, closeViewer: () => App.Close(this)));
        }
    }

    private void ReplaceItem(ClipItem item)
    {
        var list = _items.ToList();
        list[_index] = item;
        _items = list;
    }

    public override void _Process(double delta)
    {
        if (_timeline == null || !IsVisibleInTree())
        {
            return;
        }
        _timeline.Duration = Player.Duration;
        _timeline.Position_ = Player.Position;
        _time!.Text = $"{Fmt.Duration(Player.Position)} / {Fmt.Duration(Player.Duration)}";
        // Controls hide after a few quiet seconds of playback (never while paused or under a menu).
        _idle += delta;
        var want = Player.Paused || Player.Ended || _idle < 3 || App.TopOrNull != this ? 1f : 0f;
        if (Math.Abs(want - _shown) > 0.001f)
        {
            _shown = Anim.Enabled ? Mathf.MoveToward(_shown, want, (float)delta * (want > _shown ? 8f : 3f)) : want;
            _controls!.Modulate = new Color(1, 1, 1, _shown);
        }
        if (_bigFlash > 0)
        {
            _bigFlash = Math.Max(0, _bigFlash - (float)delta * (Anim.Enabled ? 2.2f : 100f));
            _big!.QueueRedraw();
        }
    }

    private void DrawBig()
    {
        if (_bigFlash <= 0 || _big == null)
        {
            return;
        }
        var c = _big.Size / 2;
        var k = 1 - _bigFlash;
        var r = 46 + k * 22;
        var a = _bigFlash * 0.85f;
        _big.DrawCircle(c, r, new Color(0.07f, 0.06f, 0.1f, 0.7f * a), true, -1, true);
        var white = new Color(1, 1, 1, a);
        switch (_bigIcon)
        {
            case "pause":
                _big.DrawRect(new Rect2(c.X - 17, c.Y - 20, 12, 40), white);
                _big.DrawRect(new Rect2(c.X + 5, c.Y - 20, 12, 40), white);
                break;
            case "replay":
                _big.DrawArc(c, 20, 0.6f, Mathf.Tau - 0.3f, 28, white, 6, true);
                _big.DrawColoredPolygon([c + new Vector2(8, -30), c + new Vector2(24, -18), c + new Vector2(6, -10)], white);
                break;
            default:
                _big.DrawColoredPolygon([c + new Vector2(-14, -22), c + new Vector2(-14, 22), c + new Vector2(24, 0)], white);
                break;
        }
    }
}

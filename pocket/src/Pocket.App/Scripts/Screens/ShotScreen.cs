using Pocket.Core;
using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>A screenshot, full screen. Left and right (or the bumpers) go through the others.</summary>
public partial class ShotScreen : Screen
{
    private IReadOnlyList<ClipItem> _items;
    private int _index;
    private readonly GalleryScreen? _gallery;
    private TextureRect? _rect;
    private Label? _title;
    private Control? _controls;
    private Control? _star;
    private double _idle;
    private float _shown = 1;
    private int _loading;

    public ShotScreen(IReadOnlyList<ClipItem> items, int index, GalleryScreen? gallery)
    {
        _items = items;
        _index = index;
        _gallery = gallery;
        FocusMode = FocusModeEnum.All;
    }

    public override bool FullScreen => true;

    public override bool OwnsBumpers => true;

    private ClipItem Item => _items[_index];

    protected override void Build()
    {
        var bg = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
        bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(bg);
        _rect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear,
        };
        _rect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_rect);
        _controls = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _controls.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_controls);

        var bottom = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        var bar = UiTheme.Box(new Color(0.07f, 0.06f, 0.1f, 0.78f), 0, 22);
        bar.ContentMarginLeft = bar.ContentMarginRight = 22;
        bar.ContentMarginTop = bar.ContentMarginBottom = 10;
        bottom.AddThemeStyleboxOverride("panel", bar);
        bottom.SetAnchorsPreset(LayoutPreset.BottomWide);
        bottom.OffsetLeft = 28;
        bottom.OffsetRight = -28;
        bottom.OffsetBottom = -22;
        bottom.GrowVertical = GrowDirection.Begin;
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 14);
        _star = new Control { CustomMinimumSize = new Vector2(26, 26), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        _star.Draw += () => ClipArt.Star(_star, new Vector2(13, 13), 12, UiTheme.Gold);
        row.AddChild(_star);
        _title = UiTheme.Label("", UiTheme.FontSize - 1, Colors.White);
        _title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _title.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(_title);
        var hints = new HintBar { Modulate = new Color(1, 1, 1, 0.92f), SizeFlagsHorizontal = SizeFlags.ShrinkEnd };
        hints.SetHints([("ui_left", "Others"), (Pad.Tertiary, "Favourite"), (Pad.Menu, "More"), (Pad.Back, "Back")]);
        row.AddChild(hints);
        bottom.AddChild(row);
        _controls.AddChild(bottom);
        Load();
    }

    private async void Load()
    {
        var item = Item;
        var want = ++_loading;
        _title!.Text = $"{item.Display}  ·  {Fmt.When(item.Created)}  ·  {_index + 1}/{_items.Count}";
        _star!.Visible = item.Favourite;
        _idle = 0;
        if (item.IsNew)
        {
            App.Library.MarkSeen(item);
        }
        var image = await Task.Run(() =>
        {
            try
            {
                var img = Image.LoadFromFile(item.Path);
                return img == null || img.IsEmpty() ? null : img;
            }
            catch (Exception)
            {
                return null;
            }
        });
        if (!IsInstanceValid(this) || want != _loading || _rect == null)
        {
            return;
        }
        if (image == null)
        {
            App.Error("This picture can't be opened.");
            return;
        }
        _rect.Texture = ImageTexture.CreateFromImage(image);
        if (Anim.Enabled)
        {
            _rect.Modulate = new Color(1, 1, 1, 0.4f);
            CreateTween().TweenProperty(_rect, "modulate:a", 1f, Anim.Normal);
        }
    }

    public override void _ExitTree()
    {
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

    public override void FocusDefault() => GrabFocus();

    private void Step(int dir)
    {
        var next = _index + dir;
        if (next < 0 || next >= _items.Count)
        {
            Feedback.Play(Cue.Error);
            return;
        }
        _index = next;
        Feedback.Play(Cue.Move);
        Load();
    }

    public override void _GuiInput(InputEvent e)
    {
        _idle = 0;
        if (e.IsActionPressed("ui_left", true))
        {
            Step(-1);
        }
        else if (e.IsActionPressed("ui_right", true))
        {
            Step(1);
        }
        else if (e.IsActionPressed(Pad.Accept) || e is InputEventMouseButton { Pressed: true } or InputEventScreenTouch { Pressed: true })
        {
            // just brings the bar back
        }
        else
        {
            return;
        }
        AcceptEvent();
    }

    public override void OnAction(string action)
    {
        _idle = 0;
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
            var list = _items.ToList();
            list[_index] = Item with { Favourite = on };
            _items = list;
            _star!.Visible = on;
            Feedback.Play(on ? Cue.Star : Cue.Toggle);
        }
        else if (action == Pad.Menu || action == Pad.Secondary)
        {
            App.Push(ItemMenu.For(Item, _gallery, closeViewer: () => App.Close(this)));
        }
    }

    public override void _Process(double delta)
    {
        if (_controls == null)
        {
            return;
        }
        _idle += delta;
        var want = _idle < 3.5 || App.TopOrNull != this ? 1f : 0f;
        if (Math.Abs(want - _shown) > 0.001f)
        {
            _shown = Anim.Enabled ? Mathf.MoveToward(_shown, want, (float)delta * (want > _shown ? 8f : 3f)) : want;
            _controls.Modulate = new Color(1, 1, 1, _shown);
        }
    }
}

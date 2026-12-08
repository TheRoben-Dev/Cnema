using Godot;

namespace Pocket.App.Ui;

/// <summary>
/// Top bar: the Savefile mark, the section tabs (bumpers, or click) with one violet pill that
/// glides behind the current tab, and on the right how the clipping service is doing.
/// </summary>
public partial class Header : HBoxContainer
{
    private readonly List<Label> _tabs = new();
    private readonly List<Control> _cells = new();
    private readonly List<Control> _badges = new();
    private readonly ButtonGlyph _prev = new();
    private readonly ButtonGlyph _next = new();
    private readonly HBoxContainer _tabRow = new();
    private readonly Control _pill = new() { MouseFilter = MouseFilterEnum.Ignore, ShowBehindParent = true };
    private readonly StatusChip _status = new();
    private int _current = -1;
    private Rect2 _pillRect;
    private Tween? _tween;

    public event Action<int>? TabClicked;

    public Header(IEnumerable<string> tabs)
    {
        AddThemeConstantOverride("separation", 14);
        CustomMinimumSize = new Vector2(0, 46);

        var brand = new HBoxContainer { CustomMinimumSize = new Vector2(250, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        brand.AddThemeConstantOverride("separation", 10);
        brand.AddChild(new Logo(34) { SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var name = UiTheme.Heading("Savefile", 23, UiTheme.Text);
        name.VerticalAlignment = VerticalAlignment.Center;
        brand.AddChild(name);
        var pocket = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        pocket.AddThemeStyleboxOverride("panel", UiTheme.Pill(UiTheme.Accent with { A = UiTheme.Spec.Light ? 0.14f : 0.22f }, 10, 2));
        var pl = UiTheme.Heading("POCKET", 12, UiTheme.AccentText);
        pocket.AddChild(pl);
        brand.AddChild(pocket);
        AddChild(brand);

        AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _tabRow.AddThemeConstantOverride("separation", 6);
        _tabRow.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _prev.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _next.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _tabRow.AddChild(_prev);
        _tabRow.AddChild(new Control { CustomMinimumSize = new Vector2(8, 0) });
        foreach (var t in tabs)
        {
            var index = _tabs.Count;
            var cell = new MarginContainer { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.PointingHand };
            cell.AddThemeConstantOverride("margin_left", 20);
            cell.AddThemeConstantOverride("margin_right", 20);
            cell.AddThemeConstantOverride("margin_top", 7);
            cell.AddThemeConstantOverride("margin_bottom", 7);
            cell.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                {
                    TabClicked?.Invoke(index);
                }
            };
            var l = UiTheme.Label(t, 20);
            l.HorizontalAlignment = HorizontalAlignment.Center;
            l.MouseFilter = MouseFilterEnum.Ignore;
            l.AddThemeColorOverride("font_color", UiTheme.Dim);
            var badge = new Dot { Visible = false };
            l.AddChild(badge);
            cell.AddChild(l);
            _tabs.Add(l);
            _cells.Add(cell);
            _badges.Add(badge);
            _tabRow.AddChild(cell);
        }
        _tabRow.AddChild(new Control { CustomMinimumSize = new Vector2(8, 0) });
        _tabRow.AddChild(_next);
        AddChild(_tabRow);
        AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _status.CustomMinimumSize = new Vector2(250, 0);
        _status.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        AddChild(_status);

        _pill.Draw += () => _pill.DrawStyleBox(UiTheme.Pill(UiTheme.Accent, 0, 0), new Rect2(_pillRect.Position, _pillRect.Size));
        _tabRow.AddChild(_pill);
        _tabRow.MoveChild(_pill, 0);
        _tabRow.SortChildren += () => Callable.From(() =>
        {
            if (IsInstanceValid(this) && IsInsideTree() && (_tween == null || !_tween.IsRunning()))
            {
                Place(false);
            }
        }).CallDeferred();
    }

    public void SetBadge(int index, bool on)
    {
        if (index >= 0 && index < _badges.Count)
        {
            _badges[index].Visible = on;
        }
    }

    public void SetTab(int index, bool tabsActive)
    {
        var changed = index != _current;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var color = i == index ? UiTheme.OnAccent : UiTheme.Dim;
            if (changed && Anim.Enabled && IsInsideTree())
            {
                CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic)
                    .TweenProperty(_tabs[i], "theme_override_colors/font_color", color, Anim.Normal);
            }
            else
            {
                _tabs[i].AddThemeColorOverride("font_color", color);
            }
        }
        var from = _current;
        _current = index;
        if (changed)
        {
            Place(from >= 0 && Anim.Enabled && IsInsideTree());
        }
        var dim = tabsActive ? Colors.White : new Color(1, 1, 1, 0.5f);
        _prev.Modulate = dim;
        _next.Modulate = dim;
        _prev.SetGlyph(Pad.Glyph(Pad.TabPrev));
        _next.SetGlyph(Pad.Glyph(Pad.TabNext));
    }

    /// <summary>Moves the pill behind the current tab: it stretches towards the new tab first, then settles.</summary>
    private void Place(bool animate)
    {
        if (_current < 0 || _current >= _cells.Count)
        {
            return;
        }
        var cell = _cells[_current];
        var target = new Rect2(cell.Position, cell.Size);
        if (target.Size.X <= 0)
        {
            return;
        }
        _tween?.Kill();
        if (!animate || _pillRect.Size.X <= 0)
        {
            _pillRect = target;
            _pill.QueueRedraw();
            return;
        }
        var y = target.Position.Y;
        var h = target.Size.Y;
        var (l0, r0) = (_pillRect.Position.X, _pillRect.End.X);
        var (l1, r1) = (target.Position.X, target.End.X);
        var right = l1 > l0;
        float left = l0, rightEdge = r0;
        void Apply()
        {
            _pillRect = new Rect2(left, y, Math.Max(8, rightEdge - left), h);
            _pill.QueueRedraw();
        }
        // The leading edge goes first (the pill stretches), the trailing edge catches up and settles.
        _tween = CreateTween().SetParallel().SetEase(Tween.EaseType.Out);
        _tween.TweenMethod(Callable.From<float>(v => { left = v; Apply(); }), l0, l1, right ? 0.24 : 0.12)
            .SetTrans(right ? Tween.TransitionType.Back : Tween.TransitionType.Cubic);
        _tween.TweenMethod(Callable.From<float>(v => { rightEdge = v; Apply(); }), r0, r1, right ? 0.12 : 0.24)
            .SetTrans(right ? Tween.TransitionType.Cubic : Tween.TransitionType.Back);
    }

    /// <summary>Small accent dot on a tab ("there's something new here").</summary>
    private partial class Dot : Control
    {
        public Dot()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            SetAnchorsPreset(LayoutPreset.TopRight);
            Position = new Vector2(6, -2);
        }

        public override void _Draw() => DrawCircle(new Vector2(0, 0), 5, UiTheme.Gold, true, -1, true);
    }

    /// <summary>The app mark: a violet memory card with a play button on its label. Flat.</summary>
    public partial class Logo : Control
    {
        private readonly float _s;

        public Logo(float size)
        {
            _s = size;
            CustomMinimumSize = new Vector2(size, size);
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public override void _Draw()
        {
            var u = _s / 512f;
            var box = new StyleBoxFlat { BgColor = UiTheme.Violet, AntiAliasing = true };
            box.SetCornerRadiusAll((int)(114 * u));
            DrawStyleBox(box, new Rect2(0, 0, _s, _s));
            // The card: a notched rectangle.
            Vector2[] card =
            [
                new(150, 96), new(330, 96), new(376, 142), new(376, 392), new(368, 412), new(348, 420),
                new(164, 420), new(144, 412), new(136, 392), new(136, 110), new(140, 100),
            ];
            var pts = card.Select(p => p * u).ToArray();
            DrawColoredPolygon(pts, Colors.White);
            DrawPolyline([.. pts, pts[0]], Colors.White, 1.2f, true);
            Vector2[] play = [new Vector2(222, 180) * u, new Vector2(222, 296) * u, new Vector2(318, 238) * u];
            DrawColoredPolygon(play, UiTheme.Violet);
            DrawPolyline([.. play, play[0]], UiTheme.Violet, Math.Max(1.5f, 18 * u), true);
            var contact = UiTheme.Violet with { A = 0.35f };
            for (var i = 0; i < 5; i++)
            {
                DrawRect(new Rect2((176 + i * 36) * u, 356 * u, 18 * u, 40 * u), contact);
            }
        }
    }

    /// <summary>"● Ready to clip · Hades II": follows the clipping service.</summary>
    private partial class StatusChip : HBoxContainer
    {
        private readonly Label _label = UiTheme.Label("", UiTheme.SmallSize + 1, UiTheme.Dim);
        private readonly Control _dot = new() { CustomMinimumSize = new Vector2(12, 12), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        private Color _color = UiTheme.Dim;
        private double _t;
        private bool _live;

        public StatusChip()
        {
            Alignment = AlignmentMode.End;
            AddThemeConstantOverride("separation", 8);
            MouseFilter = MouseFilterEnum.Ignore;
            _label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            _label.HorizontalAlignment = HorizontalAlignment.Right;
            _label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _label.VerticalAlignment = VerticalAlignment.Center;
            _dot.Draw += () =>
            {
                // A soft pulse while recording, like a tally light. Flat: two circles.
                var pulse = _live && Anim.Enabled ? 0.5f + 0.5f * Mathf.Sin((float)_t * 2.4f) : 0;
                _dot.DrawCircle(new Vector2(6, 6), 6, _color with { A = 0.25f * pulse }, true, -1, true);
                _dot.DrawCircle(new Vector2(6, 6), 4, _color, true, -1, true);
            };
            AddChild(_label);
            AddChild(_dot);
        }

        public override void _Ready()
        {
            Main.Instance.Service.Changed += Update;
            Update();
        }

        public override void _ExitTree() => Main.Instance.Service.Changed -= Update;

        private void Update()
        {
            var svc = Main.Instance.Service;
            var (text, color) = svc.Summary();
            _color = color;
            _live = svc.Status?.State == "recording";
            var game = _live && svc.Status!.Game is { Length: > 0 } g ? "  ·  " + g : "";
            _label.Text = Loc.T(text) + game;
            _dot.Visible = text.Length > 0;
            _dot.QueueRedraw();
        }

        public override void _Process(double delta)
        {
            if (_live && Anim.Enabled && Main.Awake && IsVisibleInTree())
            {
                _t += delta;
                _dot.QueueRedraw();
            }
        }
    }
}

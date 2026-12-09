using Pocket.Core;
using Godot;
using Pocket.App.Playback;

namespace Pocket.App.Ui;

/// <summary>
/// A gallery card: the clip's picture (16:9, rounded) with its length, a gold star for
/// favourites and a "new" dot, and two caption lines below. While it has focus the picture comes
/// alive with a silent preview. The tooltip carries the title so tests can identify it.
/// </summary>
public partial class ClipCard : Button
{
    public override string _GetTooltip(Vector2 atPosition) => "";

    public ClipItem Item { get; private set; }

    private readonly ClipArt _art;
    private readonly Label _title;
    private readonly Label _sub;
    private readonly VBoxContainer _col;

    public ClipCard(ClipItem item, Vector2 size, Action<ClipItem> open)
    {
        Item = item;
        Flat = true;
        FocusMode = FocusModeEnum.All;
        SetMeta(Main.NoHelp, true);
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
        {
            AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        }
        MouseDefaultCursorShape = CursorShape.PointingHand;
        _col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _col.AddThemeConstantOverride("separation", 7);
        AddChild(_col);
        _art = new ClipArt(size);
        _col.AddChild(_art);
        SetMeta(FocusHighlight.FrameChild, _art);
        _title = UiTheme.Label("", UiTheme.SmallSize + 3, UiTheme.Text);
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _title.CustomMinimumSize = new Vector2(size.X, 0);
        _title.MouseFilter = MouseFilterEnum.Ignore;
        _col.AddChild(_title);
        _sub = UiTheme.Label("", UiTheme.SmallSize, UiTheme.Dim);
        _sub.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _sub.CustomMinimumSize = new Vector2(size.X, 0);
        _sub.MouseFilter = MouseFilterEnum.Ignore;
        _col.AddChild(_sub);
        _col.AddThemeConstantOverride("separation", 4);
        Bind(item);
        CustomMinimumSize = size;
        _col.MinimumSizeChanged += () => CustomMinimumSize = new Vector2(size.X, _col.GetCombinedMinimumSize().Y);
        Pressed += () => open(Item);
        FocusEntered += () => _title.AddThemeColorOverride("font_color", UiTheme.AccentText);
        FocusExited += () =>
        {
            _title.AddThemeColorOverride("font_color", UiTheme.Text);
            _art.Preview(false);
        };
        Anim.FocusPop(this, 1.035f, press: false);
    }

    /// <summary>Height of art plus caption as laid out now (a grid's row height).</summary>
    public float MeasuredHeight => Math.Max(CustomMinimumSize.Y, _col.GetCombinedMinimumSize().Y);

    /// <summary>Shows another item in this card (a recycled grid cell).</summary>
    public void Bind(ClipItem item)
    {
        var same = Item.Path == item.Path && Item.Size == item.Size;
        Item = item;
        _title.Text = item.Display;
        TooltipText = item.Display + "\n" + item.FileName;
        var parts = new List<string> { Fmt.When(item.Created) };
        if (item.Title.Length > 0 && item.Game != ClipLibrary.Other)
        {
            parts.Insert(0, item.Game);
        }
        _sub.Text = string.Join("  ·  ", parts);
        _art.Bind(item, keepPicture: same);
    }

    /// <summary>Starts (or stops) showing the shared player's picture on this card.</summary>
    public void Preview(bool on) => _art.Preview(on);

    /// <summary>A small celebration when the clip becomes a favourite.</summary>
    public void StarBurst() => _art.Burst();

    public void RedrawBadges() => _art.RedrawBadges();
}

/// <summary>The picture part of a card.</summary>
public partial class ClipArt : Control
{
    private static Shader? _rounded;
    private readonly TextureRect _thumb;
    private readonly TextureRect _video;
    private readonly Control _badges;
    private readonly ShaderMaterial _thumbMat;
    private readonly ShaderMaterial _videoMat;
    private ClipItem? _item;
    private bool _preview;
    private float _fade;
    private float _burst;
    private int _want;

    /// <summary>
    /// While several items are being picked in the gallery: the paths picked so far. Every card then
    /// shows a round mark, filled when it is one of them. Null the rest of the time.
    /// </summary>
    public static HashSet<string>? Selecting { get; set; }

    public void RedrawBadges() => _badges.QueueRedraw();

    /// <summary>Rounded corners and "cover" fitting for any texture, in one small shader.</summary>
    private const string RoundedCode = """
        shader_type canvas_item;
        uniform vec2 size = vec2(320.0, 180.0);
        uniform float radius = 14.0;
        uniform float tex_aspect = 1.7778;
        uniform float alpha = 1.0;
        void fragment() {
            vec2 uv = UV - 0.5;
            float ca = size.x / size.y;
            if (tex_aspect > ca) { uv.x *= ca / tex_aspect; } else { uv.y *= tex_aspect / ca; }
            vec4 c = texture(TEXTURE, uv + 0.5);
            vec2 p = UV * size;
            vec2 d = abs(p - size * 0.5) - (size * 0.5 - radius);
            float dist = length(max(d, vec2(0.0))) - radius;
            COLOR = vec4(c.rgb, alpha * (1.0 - smoothstep(-1.0, 0.5, dist)));
        }
        """;

    public const int Radius = 14;

    public static ShaderMaterial RoundedMaterial(Vector2 size, float radius = Radius)
    {
        _rounded ??= new Shader { Code = RoundedCode };
        var m = new ShaderMaterial { Shader = _rounded };
        m.SetShaderParameter("size", size);
        m.SetShaderParameter("radius", radius);
        return m;
    }

    public ClipArt(Vector2 size)
    {
        CustomMinimumSize = size;
        MouseFilter = MouseFilterEnum.Ignore;
        _thumbMat = RoundedMaterial(size);
        _videoMat = RoundedMaterial(size);
        _thumb = Layer(_thumbMat);
        _video = Layer(_videoMat);
        _video.Visible = false;
        _badges = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _badges.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _badges.Draw += DrawBadges;
        AddChild(_badges);
    }

    private TextureRect Layer(ShaderMaterial mat)
    {
        var r = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            Material = mat,
            MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear,
        };
        r.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(r);
        return r;
    }

    public void Bind(ClipItem item, bool keepPicture)
    {
        _item = item;
        var want = ++_want;
        if (!keepPicture || _thumb.Texture == null)
        {
            Preview(false);
            SetThumb(Thumbs.Instance.Cached(item), fade: false);
            if (_thumb.Texture == null)
            {
                Thumbs.Instance.Request(item, tex =>
                {
                    if (IsInstanceValid(this) && want == _want)
                    {
                        SetThumb(tex, fade: true);
                    }
                });
            }
        }
        QueueRedraw();
        _badges.QueueRedraw();
    }

    private void SetThumb(Texture2D? tex, bool fade)
    {
        _thumb.Texture = tex;
        if (tex != null)
        {
            var s = tex.GetSize();
            _thumbMat.SetShaderParameter("tex_aspect", s.Y > 0 ? s.X / s.Y : 1.7778f);
            _thumbMat.SetShaderParameter("alpha", 1f);
            if (fade && Anim.Enabled && IsInsideTree())
            {
                _thumb.Modulate = Colors.Transparent;
                CreateTween().TweenProperty(_thumb, "modulate:a", 1f, Anim.Slow);
            }
            else
            {
                _thumb.Modulate = Colors.White;
            }
        }
    }

    public void Preview(bool on)
    {
        _preview = on;
        if (!on)
        {
            _video.Visible = false;
            _video.Texture = null;
            _fade = 0;
        }
    }

    public void Burst()
    {
        _burst = 1;
        _badges.QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_burst > 0)
        {
            _burst = Math.Max(0, _burst - (float)delta * 1.8f);
            _badges.QueueRedraw();
        }
        if (!_preview || _item == null)
        {
            return;
        }
        var p = ClipPlayer.Instance;
        if (p.File == _item.Path && p.FrameShown && p.Texture is { } tex)
        {
            if (_video.Texture != tex)
            {
                _video.Texture = tex;
                _video.Visible = true;
            }
            var s = tex.GetSize();
            _videoMat.SetShaderParameter("tex_aspect", s.Y > 0 ? s.X / s.Y : 1.7778f);
            _fade = Anim.Enabled ? Math.Min(1, _fade + (float)delta * 5f) : 1;
            _videoMat.SetShaderParameter("alpha", _fade);
            _video.QueueRedraw();
        }
    }

    public override void _Draw()
    {
        // Behind the picture: a flat colour per game with a play mark, until the picture is ready.
        var box = new StyleBoxFlat { BgColor = UiTheme.TileColor(_item?.Game ?? ""), AntiAliasing = true };
        box.SetCornerRadiusAll(Radius);
        DrawStyleBox(box, new Rect2(Vector2.Zero, Size));
        var c = Size * 0.5f;
        var mark = Colors.White with { A = 0.28f };
        if (_item?.Kind == ClipKind.Screenshot)
        {
            DrawArc(c, 15, 0, Mathf.Tau, 28, mark, 4, true);
            DrawCircle(c, 5, mark, true, -1, true);
        }
        else
        {
            Vector2[] tri = [c + new Vector2(-10, -14), c + new Vector2(-10, 14), c + new Vector2(15, 0)];
            DrawColoredPolygon(tri, mark);
        }
    }

    private void DrawBadges()
    {
        if (_item == null)
        {
            return;
        }
        var font = UiTheme.BoldFont;
        var size = _badges.Size;
        if (_item.Kind == ClipKind.Clip && _item.Duration > 0)
        {
            var text = Fmt.Duration(_item.Duration);
            var w = font.GetStringSize(text, HorizontalAlignment.Left, -1, 14).X;
            var r = new Rect2(size.X - w - 26, size.Y - 32, w + 18, 24);
            _badges.DrawStyleBox(UiTheme.Pill(new Color(0, 0, 0, 0.66f), 0, 0), r);
            _badges.DrawString(font, r.Position + new Vector2(9, 17.5f), text, HorizontalAlignment.Left, -1, 14, Colors.White);
        }
        if (Selecting != null)
        {
            var c = new Vector2(26, 26);
            var on = Selecting.Contains(_item.Path);
            _badges.DrawCircle(c, 16, new Color(0, 0, 0, 0.55f), true, -1, true);
            if (on)
            {
                _badges.DrawCircle(c, 13, UiTheme.Violet, true, -1, true);
                _badges.DrawPolyline([c + new Vector2(-6, 0), c + new Vector2(-2, 5), c + new Vector2(6.5f, -5)], Colors.White, 3, true);
            }
            else
            {
                _badges.DrawArc(c, 12, 0, Mathf.Tau, 32, Colors.White with { A = 0.9f }, 2, true);
            }
        }
        else if (_item.IsNew)
        {
            var text = Loc.T("NEW");
            var w = font.GetStringSize(text, HorizontalAlignment.Left, -1, 12).X;
            var r = new Rect2(8, 8, w + 18, 22);
            _badges.DrawStyleBox(UiTheme.Pill(UiTheme.Violet, 0, 0), r);
            _badges.DrawString(font, r.Position + new Vector2(9, 16), text, HorizontalAlignment.Left, -1, 12, Colors.White);
        }
        if (_item.Favourite || _burst > 0)
        {
            var c = new Vector2(size.X - 24, 24);
            var pop = 1f + Mathf.Sin(_burst * Mathf.Pi) * 0.5f;
            _badges.DrawCircle(c, 15 * pop, new Color(0, 0, 0, 0.5f), true, -1, true);
            Star(_badges, c, 10.5f * pop, UiTheme.Gold);
            if (_burst > 0)
            {
                // One ring of sparks flying out, then gone.
                var k = 1 - _burst;
                for (var i = 0; i < 8; i++)
                {
                    var dir = Vector2.Right.Rotated(i * Mathf.Tau / 8 + 0.3f);
                    _badges.DrawCircle(c + dir * (16 + k * 26), 3.2f * _burst, UiTheme.Gold with { A = _burst }, true, -1, true);
                }
            }
        }
    }

    /// <summary>A five-point star with softened points.</summary>
    public static void Star(CanvasItem on, Vector2 c, float r, Color color)
    {
        var pts = new Vector2[10];
        for (var i = 0; i < 10; i++)
        {
            var rr = i % 2 == 0 ? r : r * 0.46f;
            pts[i] = c + Vector2.Up.Rotated(i * Mathf.Pi / 5) * rr;
        }
        on.DrawColoredPolygon(pts, color);
        on.DrawPolyline([.. pts, pts[0]], color, 2.2f, true);
    }

    public static void ReleaseShared() => _rounded = null;
}

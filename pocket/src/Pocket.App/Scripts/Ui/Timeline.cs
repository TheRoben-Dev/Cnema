using Godot;

namespace Pocket.App.Ui;

/// <summary>
/// The scrub bar of the player, and with a film strip and two handles the trimmer's timeline.
/// Drag or tap to seek (touch and mouse); the controller moves the playhead from the page.
/// </summary>
public partial class Timeline : Control
{
    private double _duration;
    private double _position;
    private double _start;
    private double _end;
    private Texture2D? _strip;
    private float _knob = 1;
    private bool _dragging;
    private float _flashStart;
    private float _flashEnd;

    /// <summary>Trim mode: film strip, start and end handles.</summary>
    public bool Trim { get; init; }

    /// <summary>The user dragged or tapped: seek to this time.</summary>
    public event Action<double>? Scrubbed;

    public Timeline()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    public override void _Ready() => CustomMinimumSize = new Vector2(0, Trim ? 92 : 30);

    public double Duration
    {
        get => _duration;
        set
        {
            if (Math.Abs(_duration - value) > 0.001)
            {
                _duration = value;
                QueueRedraw();
            }
        }
    }

    public double Position_
    {
        get => _position;
        set
        {
            if (Math.Abs(_position - value) > 0.0005)
            {
                _position = value;
                QueueRedraw();
            }
        }
    }

    public double Start
    {
        get => _start;
        set
        {
            _start = value;
            _flashStart = 1;
            QueueRedraw();
        }
    }

    public double End
    {
        get => _end;
        set
        {
            _end = value;
            _flashEnd = 1;
            QueueRedraw();
        }
    }

    public Texture2D? Strip
    {
        get => _strip;
        set
        {
            _strip = value;
            QueueRedraw();
        }
    }

    /// <summary>Makes the knob swell for a moment (a seek happened).</summary>
    public void Nudge() => _knob = 1.6f;

    private float Pad_ => Trim ? 14 : 10;

    private float X(double t) => _duration <= 0 ? Pad_ : Pad_ + (float)(Math.Clamp(t, 0, _duration) / _duration) * (Size.X - Pad_ * 2);

    private double T(float x) => _duration <= 0 ? 0 : Math.Clamp((x - Pad_) / Math.Max(1, Size.X - Pad_ * 2), 0, 1) * _duration;

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } mb:
                _dragging = mb.Pressed;
                if (mb.Pressed)
                {
                    Scrubbed?.Invoke(T(mb.Position.X));
                }
                AcceptEvent();
                break;
            case InputEventMouseMotion mm when _dragging:
                Scrubbed?.Invoke(T(mm.Position.X));
                AcceptEvent();
                break;
            case InputEventScreenTouch st:
                _dragging = st.Pressed;
                if (st.Pressed)
                {
                    Scrubbed?.Invoke(T(st.Position.X));
                }
                AcceptEvent();
                break;
            case InputEventScreenDrag sd:
                Scrubbed?.Invoke(T(sd.Position.X));
                AcceptEvent();
                break;
        }
    }

    public override void _Process(double delta)
    {
        if (_knob > 1 || _flashStart > 0 || _flashEnd > 0)
        {
            _knob = Math.Max(1, _knob - (float)delta * 3.5f);
            _flashStart = Math.Max(0, _flashStart - (float)delta * 2.5f);
            _flashEnd = Math.Max(0, _flashEnd - (float)delta * 2.5f);
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (Trim)
        {
            DrawTrim();
            return;
        }
        var y = Size.Y * 0.5f;
        var (l, r) = (Pad_, Size.X - Pad_);
        var x = X(_position);
        DrawLine(new Vector2(l, y), new Vector2(r, y), new Color(1, 1, 1, 0.25f), 6, true);
        DrawCircle(new Vector2(l, y), 3, new Color(1, 1, 1, 0.25f), true, -1, true);
        DrawCircle(new Vector2(r, y), 3, new Color(1, 1, 1, 0.25f), true, -1, true);
        DrawLine(new Vector2(l, y), new Vector2(x, y), UiTheme.Violet, 6, true);
        DrawCircle(new Vector2(l, y), 3, UiTheme.Violet, true, -1, true);
        DrawCircle(new Vector2(x, y), 9 * _knob, Colors.White, true, -1, true);
        DrawCircle(new Vector2(x, y), 4.5f * _knob, UiTheme.Violet, true, -1, true);
    }

    private void DrawTrim()
    {
        var (l, r) = (Pad_, Size.X - Pad_);
        var top = 10f;
        var h = Size.Y - 20;
        var strip = new Rect2(l, top, r - l, h);
        var bg = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.5f), AntiAliasing = true };
        bg.SetCornerRadiusAll(10);
        DrawStyleBox(bg, strip);
        if (_strip != null)
        {
            DrawTextureRect(_strip, strip.Grow(-2), false);
        }
        var xs = X(_start);
        var xe = X(_end);
        // What gets cut away is dimmed.
        var dim = new Color(0.07f, 0.06f, 0.1f, 0.74f);
        if (xs > l)
        {
            DrawRect(new Rect2(l, top, xs - l, h), dim);
        }
        if (xe < r)
        {
            DrawRect(new Rect2(xe, top, r - xe, h), dim);
        }
        // The kept part: a frame with two grips.
        var keep = new StyleBoxFlat { BgColor = Colors.Transparent, BorderColor = UiTheme.Violet.Lightened(0.15f), AntiAliasing = true };
        keep.SetBorderWidthAll(3);
        keep.SetCornerRadiusAll(8);
        DrawStyleBox(keep, new Rect2(xs, top - 2, Math.Max(6, xe - xs), h + 4));
        Grip(xs, top, h, -1, _flashStart);
        Grip(xe, top, h, 1, _flashEnd);
        // Playhead.
        var x = X(_position);
        DrawLine(new Vector2(x, top - 8), new Vector2(x, top + h + 8), Colors.White, 3, true);
        DrawCircle(new Vector2(x, top - 8), 6 * _knob, Colors.White, true, -1, true);
    }

    private void Grip(float x, float top, float h, int side, float flash)
    {
        var w = 16 + flash * 6;
        var color = UiTheme.Violet.Lightened(0.15f + flash * 0.4f);
        var box = new StyleBoxFlat { BgColor = color, AntiAliasing = true };
        box.SetCornerRadiusAll(7);
        var rect = side < 0 ? new Rect2(x - w + 3, top - 2, w, h + 4) : new Rect2(x - 3, top - 2, w, h + 4);
        DrawStyleBox(box, rect);
        var cx = rect.GetCenter().X;
        var cy = top + h / 2;
        DrawLine(new Vector2(cx, cy - 10), new Vector2(cx, cy + 10), Colors.White, 3, true);
    }
}

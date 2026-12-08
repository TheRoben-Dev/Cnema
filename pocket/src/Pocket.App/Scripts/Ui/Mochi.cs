using Godot;

namespace Pocket.App.Ui;

public enum MochiMood
{
    Idle,
    Happy,
    Curious,
    Sleepy,
    Surprised,
    Sad,
    Proud,
}

/// <summary>
/// Mochi, Savefile's mascot: a low, wide blob of violet gel with two white eyes and no mouth.
/// Nothing here is a looped animation. The body is a soft shape driven by springs (squash,
/// lean, and two jiggle modes that ring after every bump), the eyes follow what you focus, blink
/// on their own time and change shape with the mood, and now and then Mochi does something
/// unprompted: a look around, a little hop, a stretch. Flat colours only.
/// Stops completely while the gallery isn't in front.
/// </summary>
public partial class Mochi : Control
{
    private struct Spring
    {
        public float X, V, Target;
        private readonly float _k, _c;

        public Spring(float k, float c, float rest = 0)
        {
            _k = k;
            _c = c;
            X = Target = rest;
            V = 0;
        }

        public void Step(float dt)
        {
            V += (-_k * (X - Target) - _c * V) * dt;
            X += V * dt;
        }
    }

    private sealed class Drop
    {
        public Vector2 P, V;
        public float R, Life;
    }

    private readonly float _w;
    private Spring _squash = new(170, 9, 1);     // height factor; width compensates
    private Spring _lean = new(120, 10);         // how far the top slides sideways, in widths
    private Spring _jig2 = new(260, 6);          // two-lobed jiggle
    private Spring _jig3 = new(340, 7);          // three-lobed jiggle
    private Spring _lookX = new(90, 14);
    private Spring _lookY = new(90, 14);
    private Spring _eyeOpen = new(420, 30, 1);
    private Spring _mood = new(60, 12);          // 0..1 blend into the mood's eye shape
    private float _height;                       // above the ground while hopping
    private float _vy;
    private bool _air;
    private double _t;
    private double _blinkIn = 2.5;
    private int _blinkAgain;
    private double _blinkHold;
    private double _whimIn = 4;
    private double _moodFor;
    private MochiMood _moodBase = MochiMood.Idle;
    private MochiMood _moodNow = MochiMood.Idle;
    private MochiMood _moodDrawn = MochiMood.Idle;
    private Vector2? _lookAt;
    private double _lookHold;
    private readonly List<Drop> _drops = new();
    private readonly Random _rng = new();
    private readonly Vector2[] _outline = new Vector2[Points];
    private readonly Vector2[] _inner = new Vector2[Points];
    private const int Points = 56;
    private bool _still = true;

    /// <summary>Pressed (A, click or tap) while focusable.</summary>
    public event Action? Poked;

    /// <summary>Eyes follow whatever has focus (default). Off: they rest, or follow <see cref="LookAt"/>.</summary>
    public bool FollowsFocus { get; set; } = true;

    private bool _selected;

    /// <summary>The controller's focus is on Mochi: outlined, with a little hop on the way in.</summary>
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }
            _selected = value;
            if (value)
            {
                Hop(0.6f);
            }
            QueueRedraw();
        }
    }

    public Mochi(float width = 96)
    {
        _w = width;
        CustomMinimumSize = new Vector2(width * 1.5f, width * 1.15f);
        MouseFilter = MouseFilterEnum.Ignore;
        _eyeOpen.Target = 1;
    }

    /// <summary>The standing mood. <see cref="React"/> overrides it for a moment.</summary>
    public MochiMood Mood
    {
        get => _moodBase;
        set
        {
            _moodBase = value;
            if (_moodFor <= 0)
            {
                SetMoodNow(value);
            }
        }
    }

    private void SetMoodNow(MochiMood mood)
    {
        if (mood == _moodNow)
        {
            return;
        }
        _moodNow = mood;
        _mood.X = 0;
        _mood.Target = 1;
        _moodDrawn = mood;
        Wake();
    }

    /// <summary>Shows a mood for a while, with the bump that goes with it, then settles back.</summary>
    public void React(MochiMood mood, double seconds = 2.2)
    {
        _moodFor = seconds;
        SetMoodNow(mood);
        switch (mood)
        {
            case MochiMood.Happy or MochiMood.Proud:
                Hop(mood == MochiMood.Proud ? 1.25f : 1f);
                break;
            case MochiMood.Surprised:
                _squash.V += 7f;
                _jig3.V += 1.6f;
                break;
            case MochiMood.Sad:
                _squash.V -= 3.5f;
                break;
            case MochiMood.Curious:
                _lean.V += (_rng.Next(2) == 0 ? -1 : 1) * 1.6f;
                break;
            default:
                Wiggle();
                break;
        }
    }

    /// <summary>A little jump; lands with a squash and a few drops.</summary>
    public void Hop(float strength = 1)
    {
        if (!Anim.Enabled)
        {
            return;
        }
        if (!_air)
        {
            _air = true;
            _vy = 250f * strength * (_w / 96f);
            _squash.V += 5f;
        }
        Wake();
    }

    public void Wiggle(float strength = 1)
    {
        _jig2.V += 2.2f * strength * (_rng.Next(2) == 0 ? -1 : 1);
        _jig3.V += 1.4f * strength;
        Wake();
    }

    /// <summary>A small pulse, as when saying a syllable.</summary>
    public void Chirp()
    {
        _squash.V += 1.5f + (float)_rng.NextDouble() * 1.2f;
        _jig2.V += ((float)_rng.NextDouble() - 0.5f) * 0.8f;
        Wake();
    }

    /// <summary>Looks at a point on screen for a couple of seconds.</summary>
    public void LookAt(Vector2 globalPoint, double seconds = 2.5)
    {
        _lookAt = globalPoint;
        _lookHold = seconds;
        Wake();
    }

    private void Wake() => _still = false;

    public override void _EnterTree() => GetViewport().GuiFocusChanged += OnFocus;

    public override void _ExitTree()
    {
        if (GetViewport() is { } vp)
        {
            vp.GuiFocusChanged -= OnFocus;
        }
    }

    private void OnFocus(Control c)
    {
        if (c == this)
        {
            return;
        }
        if (FollowsFocus && c.IsInsideTree() && IsVisibleInTree())
        {
            LookAt(c.GetGlobalRect().GetCenter(), 3.5);
        }
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } || e.IsActionPressed(Pad.Accept))
        {
            AcceptEvent();
            Poke();
        }
    }

    /// <summary>A poke: Mochi startles, and listeners (a speech bubble) hear about it.</summary>
    public void Poke()
    {
        _squash.V -= 6f;
        _jig2.V += 2.6f;
        Blink();
        Poked?.Invoke();
        Wake();
    }

    private void Blink(int more = 0)
    {
        _eyeOpen.Target = 0;
        _blinkHold = 0.07;
        _blinkAgain = more;
    }

    public override void _Process(double delta)
    {
        if (!Main.Awake || !IsVisibleInTree())
        {
            return;
        }
        if (!Anim.Enabled)
        {
            if (!_still)
            {
                _still = true;
                QueueRedraw();
            }
            return;
        }
        var dt = (float)Math.Min(delta, 1 / 30.0);
        _t += dt;

        // Breathing: slow, and never quite the same period twice.
        var breath = Mathf.Sin((float)_t * 1.55f + Mathf.Sin((float)_t * 0.31f) * 0.9f) * 0.022f;
        var moodSquash = _moodNow switch
        {
            MochiMood.Sad => 0.9f,
            MochiMood.Sleepy => 0.94f,
            MochiMood.Surprised => 1.07f,
            MochiMood.Proud => 1.05f,
            _ => 1f,
        };
        _squash.Target = moodSquash + breath;
        _lean.Target = _moodNow == MochiMood.Curious ? 0.07f * Mathf.Sign(_lookX.X == 0 ? 1 : _lookX.X) : _lookX.X * 0.035f;

        // Hop: plain gravity, then the landing rings through the springs.
        if (_air)
        {
            _vy -= 980f * (_w / 96f) * dt;
            _height += _vy * dt;
            _squash.Target = 1f + Math.Clamp(Math.Abs(_vy) / 900f, 0, 0.16f);
            if (_height <= 0)
            {
                _height = 0;
                _air = false;
                var hit = Math.Min(1.6f, Math.Abs(_vy) / (250f * (_w / 96f)));
                _squash.V -= 7.5f * hit;
                _jig2.V += 1.6f * hit;
                _jig3.V += 1.1f * hit;
                Splash(hit);
            }
        }

        // Eyes: where to look.
        var look = Vector2.Zero;
        if (_lookAt is { } target && _lookHold > 0)
        {
            _lookHold -= dt;
            var from = GetGlobalRect().GetCenter();
            var d = target - from;
            look = d.Length() > 1 ? d.Normalized() * Math.Min(1f, d.Length() / 260f) : Vector2.Zero;
        }
        _lookX.Target = look.X;
        _lookY.Target = look.Y * 0.7f;

        // Blinks on their own time; sometimes two in a row.
        if (_eyeOpen.Target == 0)
        {
            _blinkHold -= dt;
            if (_blinkHold <= 0)
            {
                _eyeOpen.Target = 1;
                if (_blinkAgain > 0)
                {
                    _blinkIn = 0.16;
                    _blinkAgain--;
                }
            }
        }
        else
        {
            _blinkIn -= dt;
            if (_blinkIn <= 0)
            {
                Blink(_rng.Next(5) == 0 ? 1 : 0);
                _blinkIn = _moodNow == MochiMood.Sleepy ? 1.2 + _rng.NextDouble() * 1.5 : 2.2 + _rng.NextDouble() * 4.5;
            }
        }

        // A reaction runs out: back to the standing mood.
        if (_moodFor > 0)
        {
            _moodFor -= dt;
            if (_moodFor <= 0)
            {
                SetMoodNow(_moodBase);
            }
        }

        // Whims: something small, at uneven intervals.
        _whimIn -= dt;
        if (_whimIn <= 0)
        {
            _whimIn = 5 + _rng.NextDouble() * 9;
            if (_moodNow is MochiMood.Idle or MochiMood.Happy && !_air)
            {
                switch (_rng.Next(6))
                {
                    case 0:
                        Hop(0.55f);
                        break;
                    case 1:
                        Wiggle(0.7f);
                        break;
                    case 2:
                        // A look around: one side, then the other.
                        var side = _rng.Next(2) == 0 ? -1 : 1;
                        LookAt(GetGlobalRect().GetCenter() + new Vector2(side * 300, -40), 1.1);
                        GetTree().CreateTimer(1.2).Timeout += () =>
                        {
                            if (IsInstanceValid(this) && IsInsideTree())
                            {
                                LookAt(GetGlobalRect().GetCenter() + new Vector2(-side * 300, -20), 1.0);
                            }
                        };
                        break;
                    case 3:
                        // A stretch: up tall, then settle.
                        _squash.V += 4.2f;
                        break;
                    case 4:
                        _lean.V += (_rng.Next(2) == 0 ? -1 : 1) * 1.1f;
                        break;
                    default:
                        Blink(1);
                        break;
                }
            }
        }

        _squash.Step(dt);
        _lean.Step(dt);
        _jig2.Step(dt);
        _jig3.Step(dt);
        _lookX.Step(dt);
        _lookY.Step(dt);
        _eyeOpen.Step(dt);
        _mood.Step(dt);
        _squash.X = Math.Clamp(_squash.X, 0.55f, 1.5f);

        for (var i = _drops.Count - 1; i >= 0; i--)
        {
            var d = _drops[i];
            d.V.Y += 900f * dt;
            d.P += d.V * dt;
            d.Life -= dt;
            if (d.P.Y > 0 || d.Life <= 0)
            {
                _drops.RemoveAt(i);
                // Back into the puddle: a tiny ripple.
                _jig3.V += 0.25f;
            }
        }
        QueueRedraw();
    }

    private void Splash(float hit)
    {
        var n = 2 + _rng.Next(3);
        for (var i = 0; i < n; i++)
        {
            var side = i % 2 == 0 ? -1 : 1;
            _drops.Add(new Drop
            {
                P = new Vector2(side * _w * (0.38f + (float)_rng.NextDouble() * 0.12f), -_w * 0.06f),
                V = new Vector2(side * (60 + (float)_rng.NextDouble() * 90), -(150 + (float)_rng.NextDouble() * 130)) * hit * (_w / 96f),
                R = _w * (0.03f + (float)_rng.NextDouble() * 0.025f),
                Life = 0.9f,
            });
        }
    }

    // ---- drawing ----

    private Vector2 Shape(float theta, float a, float h, float squash, float lean, float j2, float j3)
    {
        var s = Mathf.Sin(theta);
        var c = Mathf.Cos(theta);
        float x = a * c, y;
        if (s >= 0)
        {
            // The dome. The jiggle modes only move the top: the base stays on the ground.
            var wob = 1f + (j2 * Mathf.Cos(2 * theta + 0.6f) + j3 * Mathf.Cos(3 * theta)) * s;
            y = -h * Mathf.Pow(s, 0.86f) * wob * squash;
            x *= 1f + j2 * 0.5f * Mathf.Sin(theta * 2) * s;
        }
        else
        {
            // A slightly rounded underside rather than a hard edge.
            y = h * 0.085f * Mathf.Pow(-s, 0.7f);
        }
        var up = Math.Max(0, -y / (h * squash + 0.001f));
        x = x / Mathf.Sqrt(squash) + lean * _w * up;
        return new Vector2(x, y);
    }

    public override void _Draw()
    {
        var a = _w * 0.5f;
        var h = _w * 0.6f;
        var squash = Anim.Enabled ? _squash.X : 1f;
        var lean = Anim.Enabled ? _lean.X : 0f;
        var j2 = Math.Clamp(_jig2.X, -0.12f, 0.12f);
        var j3 = Math.Clamp(_jig3.X, -0.1f, 0.1f);
        // Feet on the ground line, centred.
        var ground = new Vector2(Size.X * 0.5f, Size.Y - _w * 0.1f);
        var origin = ground - new Vector2(0, _height);

        // Shadow: a flat ellipse that shrinks as Mochi leaves the ground.
        var lift = Math.Clamp(_height / (_w * 0.8f), 0, 1);
        var shadow = new Color(0, 0, 0, UiTheme.Spec.Light ? 0.10f : 0.22f) with { A = (UiTheme.Spec.Light ? 0.10f : 0.22f) * (1 - lift * 0.6f) };
        DrawSetTransform(ground + new Vector2(0, _w * 0.035f), 0, new Vector2(1f, 0.16f));
        DrawCircle(Vector2.Zero, a * (1.02f - lift * 0.35f) / Mathf.Sqrt(squash), shadow, true, -1, true);
        DrawSetTransform(Vector2.Zero);

        var body = UiTheme.Violet;
        var lightTone = body.Lightened(0.13f);
        for (var i = 0; i < Points; i++)
        {
            var theta = i * Mathf.Tau / Points;
            var p = Shape(theta, a, h, squash, lean, j2, j3);
            _outline[i] = origin + p;
            // The lighter inside: the same shape, smaller and pushed up and left (two flat tones, no gradient).
            var q = Shape(theta, a * 0.74f, h * 0.7f, squash, lean, j2, j3);
            _inner[i] = origin + q + new Vector2(-_w * 0.04f, -_w * 0.075f * squash);
        }
        if (Selected)
        {
            // In focus: a soft ring hugging the body's own outline (it wobbles along with it).
            var ring = UiTheme.Spec.Light ? UiTheme.Accent.Darkened(0.25f) : UiTheme.Accent.Lightened(0.45f);
            DrawPolyline([.. _outline, _outline[0]], ring with { A = 0.3f }, 12f, true);
            DrawPolyline([.. _outline, _outline[0]], ring, 6f, true);
        }
        DrawColoredPolygon(_outline, body);
        DrawPolyline([.. _outline, _outline[0]], body, 1.6f, true);
        DrawColoredPolygon(_inner, lightTone);
        DrawPolyline([.. _inner, _inner[0]], lightTone, 1.2f, true);

        foreach (var d in _drops)
        {
            DrawCircle(ground + d.P, d.R, body, true, -1, true);
        }

        // The little highlight, top left.
        var hl = origin + new Vector2(-a * 0.5f / Mathf.Sqrt(squash) + lean * _w * 0.8f, -h * 0.74f * squash);
        DrawSetTransform(hl, -0.5f, new Vector2(1f, 0.55f));
        DrawCircle(Vector2.Zero, _w * 0.07f, new Color(1, 1, 1, 0.8f), true, -1, true);
        DrawSetTransform(hl + new Vector2(_w * 0.105f, -_w * 0.035f), -0.5f, new Vector2(1f, 0.6f));
        DrawCircle(Vector2.Zero, _w * 0.026f, new Color(1, 1, 1, 0.8f), true, -1, true);
        DrawSetTransform(Vector2.Zero);

        DrawEyes(origin, a, h, squash, lean);
    }

    private void DrawEyes(Vector2 origin, float a, float h, float squash, float lean)
    {
        var mood = _moodDrawn;
        var m = Anim.Enabled ? Math.Clamp(_mood.X, 0, 1.15f) : 1f;
        var open = Anim.Enabled ? Math.Clamp(_eyeOpen.X, 0.04f, 1.1f) : 1f;
        var look = new Vector2(_lookX.X, _lookY.X) * _w * 0.06f;
        var eyeY = -h * 0.47f * squash;
        var eyeX = _w * 0.165f;
        var centre = origin + new Vector2(lean * _w * 0.47f, eyeY) + look;
        var white = Colors.White;
        var ew = _w * 0.052f;   // half width
        var eh = _w * 0.098f;   // half height
        for (var side = -1; side <= 1; side += 2)
        {
            var c = centre + new Vector2(side * eyeX, 0);
            switch (mood)
            {
                case MochiMood.Happy or MochiMood.Proud:
                {
                    // Smiling eyes: soft arches with round ends (never a sharp tip).
                    var r = _w * 0.07f;
                    var lifted = c + new Vector2(0, -_w * 0.012f * m + r * 0.45f);
                    var pts = new Vector2[13];
                    for (var i = 0; i < pts.Length; i++)
                    {
                        var ang = Mathf.Pi + Mathf.Pi * i / (pts.Length - 1);
                        var arch = Mathf.Lerp(0.2f, 1f, Math.Min(1f, m));
                        pts[i] = lifted + new Vector2(Mathf.Cos(ang) * r, Mathf.Sin(ang) * r * arch);
                    }
                    var thick = _w * 0.048f;
                    DrawPolyline(pts, white, thick, true);
                    DrawCircle(pts[0], thick * 0.5f, white, true, -1, true);
                    DrawCircle(pts[^1], thick * 0.5f, white, true, -1, true);
                    break;
                }
                case MochiMood.Sleepy:
                    Capsule(c + new Vector2(0, eh * 0.35f), ew * 1.1f, eh * Mathf.Lerp(1f, 0.34f, Math.Min(1, m)) * open, white, 0);
                    break;
                case MochiMood.Surprised:
                    Capsule(c, ew * Mathf.Lerp(1f, 1.25f, m), eh * Mathf.Lerp(1f, 1.22f, m) * open, white, 0);
                    break;
                case MochiMood.Sad:
                    // Drooping: lower, tilted down at the outer corners.
                    Capsule(c + new Vector2(0, eh * 0.3f * m), ew, eh * Mathf.Lerp(1f, 0.8f, Math.Min(1, m)) * open, white, side * 0.32f * Math.Min(1, m));
                    break;
                case MochiMood.Curious:
                    // One eye bigger than the other, like a raised brow.
                    var big = side == (_lean.X >= 0 ? 1 : -1);
                    Capsule(c, ew * (big ? Mathf.Lerp(1f, 1.18f, m) : 1f), eh * (big ? Mathf.Lerp(1f, 1.16f, m) : Mathf.Lerp(1f, 0.86f, m)) * open, white, 0);
                    break;
                default:
                    Capsule(c, ew, eh * open, white, 0);
                    break;
            }
        }
    }

    /// <summary>An upright rounded eye: an ellipse squashed to (rx, ry), optionally tilted.</summary>
    private void Capsule(Vector2 c, float rx, float ry, Color color, float tilt)
    {
        ry = Math.Max(ry, rx * 0.16f);
        DrawSetTransform(c, tilt, new Vector2(1f, ry / rx));
        DrawCircle(Vector2.Zero, rx, color, true, -1, true);
        DrawSetTransform(Vector2.Zero);
    }

    /// <summary>Nothing shared to free today; kept so Main's shutdown has one place to call.</summary>
    public static void ReleaseShared()
    {
    }
}

using Godot;

namespace Pocket.App.Ui;

/// <summary>
/// The background: a few big, soft, flat shapes drifting very slowly behind the pages, and they
/// lean a little towards whatever has focus. Purely decorative; stops completely while a clip
/// plays full screen or a game has the screen.
/// </summary>
public partial class Drift : Control
{
    private sealed class Blob
    {
        public Vector2 Home;
        public float Radius;
        public float Phase;
        public float Speed;
        public float Depth;
        public int Tone;
    }

    private readonly List<Blob> _blobs = new();
    private double _t;
    private Vector2 _lean;
    private Vector2 _leanTarget;

    public bool Paused { get; set; }

    public Drift()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var rng = new Random(7);
        (float X, float Y, float R)[] spots = [(0.08f, 0.2f, 260), (0.9f, 0.12f, 190), (0.72f, 0.86f, 320), (0.25f, 0.95f, 170), (0.5f, 0.45f, 120), (1.02f, 0.55f, 150)];
        foreach (var (x, y, r) in spots)
        {
            _blobs.Add(new Blob
            {
                Home = new Vector2(x, y),
                Radius = r,
                Phase = (float)(rng.NextDouble() * Math.Tau),
                Speed = 0.03f + (float)rng.NextDouble() * 0.04f,
                Depth = 0.4f + (float)rng.NextDouble() * 0.9f,
                Tone = _blobs.Count % 3,
            });
        }
    }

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
        var size = GetViewportRect().Size;
        if (size.X <= 0 || !c.IsInsideTree())
        {
            return;
        }
        var centre = c.GetGlobalRect().GetCenter();
        _leanTarget = (centre / size - new Vector2(0.5f, 0.5f)) * -36f;
    }

    public override void _Process(double delta)
    {
        if (Paused || !Anim.Enabled || !Main.Awake || !IsVisibleInTree())
        {
            return;
        }
        _t += delta;
        _lean = _lean.Lerp(_leanTarget, 1f - Mathf.Exp(-(float)delta * 2.2f));
        QueueRedraw();
    }

    public override void _Draw()
    {
        var size = Size;
        var light = UiTheme.Spec.Light;
        Color[] tones =
        [
            light ? UiTheme.Bg.Darkened(0.035f) : UiTheme.Bg.Lightened(0.035f),
            UiTheme.Bg.Lerp(UiTheme.Accent, light ? 0.07f : 0.06f),
            light ? UiTheme.Bg.Lightened(0.5f) : UiTheme.Bg.Darkened(0.12f),
        ];
        foreach (var b in _blobs)
        {
            var t = (float)_t * b.Speed + b.Phase;
            var wander = new Vector2(Mathf.Cos(t * 1.3f), Mathf.Sin(t)) * 46f * b.Depth;
            var p = b.Home * size + wander + _lean * b.Depth;
            var r = b.Radius * (1f + 0.04f * Mathf.Sin(t * 2.1f));
            DrawCircle(p, r, tones[b.Tone], true, -1, true);
        }
    }
}

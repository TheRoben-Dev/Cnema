using Godot;

namespace Pocket.App.Ui;

/// <summary>
/// A speech bubble in the spirit of cosy life-sim games: it pops out of the speaker with a
/// springy overshoot, its outline is soft and never quite still, the text types itself out
/// letter by letter (each letter landing with a small bounce, pausing at commas and full stops,
/// with a pitched syllable of "voice"), words between *stars* are coloured and sway, and a small
/// arrow bobs when there is more to read. The bubble grows and shrinks smoothly to fit each page.
/// </summary>
public partial class SpeechBubble : Control
{
    private sealed record Glyph(string Text, Vector2 Pos, float Width, bool Strong, int Index);

    private readonly float _width;
    private readonly bool _tailLeft;
    private readonly List<string> _pages = new();
    private readonly List<Glyph> _glyphs = new();
    private int _page;
    private double _typed;          // letters shown so far (fractional)
    private double _pause;
    private int _count;
    private double _t;
    private float _open;            // 0..1 pop
    private float _openV;
    private float _height = 76;
    private float _heightV;
    private float _targetHeight = 76;
    private bool _closing;
    private string _name = "Mochi";
    private int _lastVoiced = -1;

    private const float PadX = 26;
    private const float PadTop = 22;
    private const float PadBottom = 20;
    private const float Tail = 20;
    private const int TextSize = 21;
    private const float Line = 31;

    /// <summary>Who is talking: gets a small pulse per syllable.</summary>
    public Mochi? Speaker { get; set; }

    /// <summary>All pages were read to the end.</summary>
    public event Action? Finished;

    /// <summary>Letters per second.</summary>
    public float Speed { get; set; } = 42;

    public bool Voice { get; set; } = true;

    public SpeechBubble(float width = 600, bool tailLeft = true)
    {
        _width = width;
        _tailLeft = tailLeft;
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(width + Tail, 76 + 14);
        Visible = false;
    }

    /// <summary>True while letters are still appearing.</summary>
    public bool Typing => Visible && !_closing && _typed < _count;

    /// <summary>True when the page is complete and another follows.</summary>
    public bool HasMore => _page < _pages.Count - 1;

    public bool Showing => Visible && !_closing;

    /// <summary>Says one or more pages. Words between *stars* are emphasised.</summary>
    public void Say(params string[] pages)
    {
        _pages.Clear();
        _pages.AddRange(pages.Where(p => p.Length > 0).Select(Loc.T));
        if (_pages.Count == 0)
        {
            Close();
            return;
        }
        _page = 0;
        _closing = false;
        if (!Visible)
        {
            Visible = true;
            _open = Anim.Enabled ? 0 : 1;
            _openV = 0;
            Feedback.Play(Cue.Pop);
        }
        Layout();
        QueueRedraw();
    }

    public string Name_
    {
        get => _name;
        set => _name = value;
    }

    /// <summary>A: finish the page at once, or go to the next, or close after the last.</summary>
    public void Advance()
    {
        if (!Showing)
        {
            return;
        }
        if (Typing)
        {
            _typed = _count;
            _pause = 0;
        }
        else if (HasMore)
        {
            _page++;
            Layout();
        }
        else
        {
            Finished?.Invoke();
        }
        QueueRedraw();
    }

    public void Close()
    {
        if (Visible)
        {
            _closing = true;
            if (!Anim.Enabled)
            {
                Visible = false;
            }
        }
    }

    /// <summary>Breaks the page into lines by measuring words; every letter gets its place.</summary>
    private void Layout()
    {
        _glyphs.Clear();
        _typed = 0;
        _pause = 0.12;
        _lastVoiced = -1;
        var font = UiTheme.BoldFont;
        var text = _pages[_page];
        var maxW = _width - PadX * 2;
        var x = 0f;
        var y = 0f;
        var index = 0;
        var strong = false;
        var space = font.GetStringSize(" ", HorizontalAlignment.Left, -1, TextSize).X;
        foreach (var rawWord in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = rawWord;
            var startsStrong = word.StartsWith('*');
            var endsStrong = word.TrimEnd('.', ',', '!', '?', ':').EndsWith('*') && word.Length > 1;
            if (startsStrong)
            {
                strong = true;
            }
            var clean = word.Replace("*", "");
            var w = font.GetStringSize(clean, HorizontalAlignment.Left, -1, TextSize).X;
            if (x > 0 && x + w > maxW)
            {
                x = 0;
                y += Line;
            }
            // Punctuation after a closing star isn't emphasised.
            var strongLen = endsStrong ? clean.TrimEnd('.', ',', '!', '?', ':').Length : clean.Length;
            var cx = x;
            for (var i = 0; i < clean.Length; i++)
            {
                var ch = clean[i].ToString();
                var cw = font.GetStringSize(ch, HorizontalAlignment.Left, -1, TextSize).X;
                _glyphs.Add(new Glyph(ch, new Vector2(cx, y), cw, strong && i < strongLen, index++));
                cx += cw;
            }
            // Use the whole word's width so kerning doesn't drift the next word.
            x += w + space;
            if (endsStrong)
            {
                strong = false;
            }
        }
        _count = index;
        _targetHeight = PadTop + y + Line + PadBottom;
        if (!Anim.Enabled)
        {
            _height = _targetHeight;
            _typed = _count;
        }
        CustomMinimumSize = new Vector2(_width + Tail, Math.Max(CustomMinimumSize.Y, _targetHeight + 14));
    }

    public override void _Process(double delta)
    {
        if (!Visible || !Main.Awake)
        {
            return;
        }
        var dt = (float)Math.Min(delta, 1 / 30.0);
        _t += dt;
        if (!Anim.Enabled)
        {
            _open = _closing ? 0 : 1;
            _height = _targetHeight;
            if (_closing)
            {
                Visible = false;
            }
            return;
        }
        // Pop: a spring with overshoot on the way in, a quick shrink on the way out.
        var target = _closing ? 0f : 1f;
        _openV += ((target - _open) * (_closing ? 420f : 260f) - _openV * (_closing ? 34f : 17f)) * dt;
        _open += _openV * dt;
        if (_closing && _open <= 0.02f)
        {
            Visible = false;
            _closing = false;
            _open = 0;
            return;
        }
        _heightV += ((_targetHeight - _height) * 240f - _heightV * 22f) * dt;
        _height += _heightV * dt;

        if (_typed < _count && _open > 0.6f)
        {
            if (_pause > 0)
            {
                _pause -= dt;
            }
            else
            {
                var before = (int)_typed;
                _typed = Math.Min(_count, _typed + Speed * dt);
                var now = (int)_typed;
                if (now > before && now - 1 < _glyphs.Count)
                {
                    var ch = _glyphs[now - 1].Text[0];
                    _pause = ch switch
                    {
                        // A breath, not a stop: longer pauses read as the bubble freezing.
                        '.' or '!' or '?' => 0.09,
                        ',' or ':' or ';' => 0.04,
                        '…' => 0.12,
                        _ => 0,
                    };
                    if (char.IsLetterOrDigit(ch) && now - _lastVoiced >= 3)
                    {
                        _lastVoiced = now;
                        if (Voice)
                        {
                            Feedback.Play(Cue.Talk);
                        }
                        Speaker?.Chirp();
                    }
                }
            }
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_open <= 0.01f)
        {
            return;
        }
        var light = UiTheme.Spec.Light;
        var fill = light ? Colors.White : UiTheme.PanelHi.Lightened(0.04f);
        var edge = light ? UiTheme.Line : UiTheme.Line.Lightened(0.12f);
        var h = _height;
        var body = new Rect2(_tailLeft ? Tail : 0, 12, _width, h);
        // Grow out of the tail's tip, where the speaker is.
        var pivot = new Vector2(_tailLeft ? 0 : _width + Tail, 12 + Math.Min(h * 0.5f, 40));
        var s = Math.Max(0.001f, _open);
        DrawSetTransform(pivot * (1 - s), 0, new Vector2(s, s));

        // The outline: a rounded box whose edge drifts a pixel or so, like something soft.
        var pts = Outline(body, 26, pivot);
        DrawColoredPolygon(pts, fill);
        DrawPolyline([.. pts, pts[0]], edge, 2f, true);

        // Name tag: a tilted pill sitting on the top edge.
        var font = UiTheme.BoldFont;
        var nameSize = font.GetStringSize(_name, HorizontalAlignment.Left, -1, 16);
        var tagPos = new Vector2(body.Position.X + 22, body.Position.Y - 13);
        var tag = new Rect2(Vector2.Zero, new Vector2(nameSize.X + 26, 27));
        var wob = Mathf.Sin((float)_t * 1.9f) * 0.012f;
        DrawSetTransform(pivot * (1 - s) + tagPos * s, -0.055f + wob, new Vector2(s, s));
        DrawStyleBox(UiTheme.Pill(UiTheme.Accent, 0, 0), tag);
        DrawString(font, new Vector2(13, 19.5f), _name, HorizontalAlignment.Left, -1, 16, UiTheme.OnAccent);
        DrawSetTransform(pivot * (1 - s), 0, new Vector2(s, s));

        // Letters.
        var origin = body.Position + new Vector2(PadX, PadTop);
        var ascent = font.GetAscent(TextSize);
        var shown = Anim.Enabled ? _typed : _count;
        foreach (var g in _glyphs)
        {
            var age = (float)(shown - g.Index);
            if (age <= 0)
            {
                break;
            }
            // Each letter lands: starts small and a little low, overshoots, settles.
            var k = Math.Clamp(age / 5f, 0, 1);
            var pop = Anim.Enabled ? 1f + 0.35f * Mathf.Sin(k * Mathf.Pi) * (1 - k) : 1f;
            var drop = Anim.Enabled ? (1 - k) * (1 - k) * 7f : 0f;
            var sway = g.Strong && Anim.Enabled ? Mathf.Sin((float)_t * 5.2f + g.Index * 0.55f) * 1.8f : 0f;
            var color = g.Strong ? UiTheme.AccentText : UiTheme.Text;
            if (light && g.Strong)
            {
                color = UiTheme.Accent;
            }
            color.A = Math.Clamp(age / 1.5f, 0, 1);
            var p = origin + g.Pos + new Vector2(0, ascent + drop + sway);
            var size = (int)Math.Round(TextSize * pop);
            DrawString(font, p - new Vector2((size - TextSize) * g.Width / TextSize * 0.5f, 0), g.Text, HorizontalAlignment.Left, -1, size, color);
        }

        // "More" arrow: bobs once the page is complete.
        if (!Typing && Visible && !_closing)
        {
            var bob = Anim.Enabled ? Mathf.Abs(Mathf.Sin((float)_t * 4.2f)) * 5f : 0f;
            var c = new Vector2(body.End.X - 26, body.End.Y - 16 + bob);
            var col = HasMore ? UiTheme.Accent : UiTheme.Dim with { A = 0.6f };
            Vector2[] tri = [c + new Vector2(-8, -5), c + new Vector2(8, -5), c + new Vector2(0, 6)];
            DrawColoredPolygon(tri, col);
            DrawPolyline([.. tri, tri[0]], col, 2.5f, true);
        }
        DrawSetTransform(Vector2.Zero);
    }

    private Vector2[] Outline(Rect2 r, float radius, Vector2 tip)
    {
        var pts = new List<Vector2>(64);
        var t = (float)_t;
        var n = 0;
        void Add(Vector2 p, Vector2 normal)
        {
            var w = Anim.Enabled ? Mathf.Sin(t * 1.7f + n * 0.61f) * 1.3f + Mathf.Sin(t * 0.9f + n * 1.7f) * 0.7f : 0;
            pts.Add(p + normal * w);
            n++;
        }
        void Corner(Vector2 c, float from)
        {
            for (var i = 0; i <= 6; i++)
            {
                var a = from + Mathf.Pi * 0.5f * i / 6f;
                var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                Add(c + dir * radius, dir);
            }
        }
        void Edge(Vector2 a, Vector2 b, Vector2 normal, int steps)
        {
            for (var i = 1; i < steps; i++)
            {
                Add(a.Lerp(b, i / (float)steps), normal);
            }
        }
        radius = Math.Min(radius, r.Size.Y * 0.5f);
        var (l, tp, rt, bt) = (r.Position.X, r.Position.Y, r.End.X, r.End.Y);
        Corner(new Vector2(l + radius, tp + radius), Mathf.Pi);            // top left
        Edge(new Vector2(l + radius, tp), new Vector2(rt - radius, tp), Vector2.Up, 8);
        Corner(new Vector2(rt - radius, tp + radius), -Mathf.Pi * 0.5f);   // top right
        if (!_tailLeft)
        {
            TailPoints(pts, new Vector2(rt, tip.Y), 1);
        }
        Edge(new Vector2(rt, tp + radius), new Vector2(rt, bt - radius), Vector2.Right, 3);
        Corner(new Vector2(rt - radius, bt - radius), 0);                   // bottom right
        Edge(new Vector2(rt - radius, bt), new Vector2(l + radius, bt), Vector2.Down, 8);
        Corner(new Vector2(l + radius, bt - radius), Mathf.Pi * 0.5f);     // bottom left
        if (_tailLeft)
        {
            TailPoints(pts, new Vector2(l, tip.Y), -1);
        }
        return pts.ToArray();
    }

    /// <summary>The tail: a small soft point towards the speaker that sways a little.</summary>
    private void TailPoints(List<Vector2> pts, Vector2 at, int dir)
    {
        var sway = Anim.Enabled ? Mathf.Sin((float)_t * 2.3f) * 2.5f : 0;
        var tipP = at + new Vector2(dir * (Tail - 2), 6 + sway);
        if (dir < 0)
        {
            pts.Add(at + new Vector2(0, 10));
            pts.Add(tipP);
            pts.Add(at + new Vector2(0, -8));
        }
        else
        {
            pts.Add(at + new Vector2(0, -8));
            pts.Add(tipP);
            pts.Add(at + new Vector2(0, 10));
        }
    }
}

using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Cnema.Services;

namespace Cnema.Controls;

// The Nightgrid dossier pieces (Settings › General › Look › Nightgrid). Each one draws nothing extra, or the
// plain Savefile version, outside Nightgrid, so the views can carry them in every look.
//
//   Hairline frame + crosshairs  DossierFrame round any control
//   Indexed sections             SectionHead ("02  EVERYTHING ────")
//   Leader lines                 Leader (Mochi points at what Mochi says), LeaderRow (label ····· value)
//   Barcodes                     Barcode (Code 128 of real data: version, host, a clip's file)
//   Diagonal hatch               Hatch (empty space)
//   Traces                       Trace (Savefile's own load, 1 px line, red square = now)
//   Line circles                 TickRing (a gauge with degree ticks)
//   Live dot                     LiveDot (step blink, 0.5 Hz)
//   Ghost words                  GhostWord (outline, ≤ 5 % opacity)
//
// Motion budget: live dot 0.5 Hz, traces and ticks redraw at 1 Hz, and all of it stops while the window is
// hidden or a game is in front (MotionBudget).

/// <summary>
/// When Nightgrid's small motions may run: never while the window is hidden or minimised, and never while a game
/// is the app in front ("game mode"). MainWindow keeps it up to date.
/// </summary>
public static class MotionBudget
{
    private static bool _hidden, _game;

    public static bool Hidden { get => _hidden; set { if (_hidden == value) return; _hidden = value; Changed?.Invoke(); } }
    public static bool Game { get => _game; set { if (_game == value) return; _game = value; Changed?.Invoke(); } }

    /// <summary>Nothing runs.</summary>
    public static bool Paused => _hidden || _game;

    public static event Action? Changed;
}

/// <summary>Brushes and fonts the dossier controls share, read from the app's resources so they follow the look.</summary>
internal static class Ink
{
    public static IBrush Brush(string key, string fallback) =>
        Application.Current?.TryGetResource(key, null, out var v) == true && v is IBrush b ? b : new SolidColorBrush(Color.Parse(fallback));

    public static IBrush Rule => Brush("Line", ThemeService.Ng.Rule);
    public static IBrush Paper => Brush("Text", ThemeService.Ng.Paper);
    public static IBrush Paper2 => Brush("TextDim", ThemeService.Ng.Paper2);
    public static IBrush Paper3 => Brush("LabelInk", ThemeService.Ng.Paper3);
    public static IBrush Signal => Brush("Signal", ThemeService.Ng.Signal);

    public static FontFamily Mono =>
        Application.Current?.TryGetResource("DataFont", null, out var v) == true && v is FontFamily f ? f : FontFamily.Default;
    public static FontFamily Display =>
        Application.Current?.TryGetResource("DisplayFont", null, out var v) == true && v is FontFamily f ? f : FontFamily.Default;

    public static FormattedText Text(string s, double size, IBrush brush, FontFamily? family = null, double tracking = 0) =>
        new(tracking > 0 ? Track(s) : s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(family ?? Mono), size, brush);

    // FormattedText has no letter spacing: thin spaces between capitals read the same at caption sizes.
    private static string Track(string s) => string.Join(" ", s.ToCharArray());

    /// <summary>Pixel-aligned for a 1 px line.</summary>
    public static double Snap(double v) => Math.Floor(v) + 0.5;
}

/// <summary>
/// The hairline frame and crosshair marks round its child: <c>Frame</c> draws a 1 px frame (optionally with one
/// chamfered corner) with "+" marks just outside its outer corners; <c>Marks</c> alone suits a child that has its
/// own border. Drawn round the child's own bounds, so the child keeps its margins and alignment, and nothing is
/// drawn while the child is hidden. Nightgrid only: there they replace glows and shadows.
/// </summary>
public sealed class DossierFrame : Decorator
{
    public static readonly StyledProperty<bool> FrameProperty = AvaloniaProperty.Register<DossierFrame, bool>(nameof(Frame));
    public static readonly StyledProperty<bool> ChamferProperty = AvaloniaProperty.Register<DossierFrame, bool>(nameof(Chamfer));

    static DossierFrame() => AffectsRender<DossierFrame>(FrameProperty, ChamferProperty);

    public bool Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    public bool Chamfer { get => GetValue(ChamferProperty); set => SetValue(ChamferProperty, value); }

    public DossierFrame() => ClipToBounds = false;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeService.Applied += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ThemeService.Applied -= InvalidateVisual;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        InvalidateVisual(); // the marks follow the child
        return size;
    }

    public override void Render(DrawingContext ctx)
    {
        if (!ThemeService.IsNightgrid || Child is not { IsVisible: true } child) return;
        var r = child.Bounds;
        if (r.Width < 4 || r.Height < 4) return;
        if (Frame)
        {
            var rule = new Pen(Ink.Rule, 1);
            double l = Ink.Snap(r.X), t = Ink.Snap(r.Y), rt = Ink.Snap(r.Right - 1), b = Ink.Snap(r.Bottom - 1);
            if (Chamfer)
            {
                // Square, with one chamfered corner (top right), like the memory card in the logo.
                var cut = Math.Min(10, Math.Min(r.Width, r.Height) / 4);
                var g = new StreamGeometry();
                using (var s = g.Open())
                {
                    s.BeginFigure(new Point(l, t), false);
                    s.LineTo(new Point(rt - cut, t));
                    s.LineTo(new Point(rt, t + cut));
                    s.LineTo(new Point(rt, b));
                    s.LineTo(new Point(l, b));
                    s.EndFigure(true);
                }
                ctx.DrawGeometry(null, rule, g);
            }
            else ctx.DrawRectangle(null, rule, new Rect(new Point(l, t), new Point(rt, b)));
        }
        // "+" marks just outside the four corners.
        var mark = new Pen(Ink.Paper3, 1);
        const double off = 7, arm = 4.5;
        foreach (var (x, y) in new[] { (r.X - off, r.Y - off), (r.Right + off, r.Y - off), (r.X - off, r.Bottom + off), (r.Right + off, r.Bottom + off) })
        {
            var cx = Ink.Snap(x);
            var cy = Ink.Snap(y);
            ctx.DrawLine(mark, new Point(cx - arm, cy), new Point(cx + arm, cy));
            ctx.DrawLine(mark, new Point(cx, cy - arm), new Point(cx, cy + arm));
        }
    }
}

/// <summary>
/// A section label. Savefile's looks: <c>// EVERYTHING</c> (or the small sidebar label with Compact). Nightgrid:
/// an indexed section, two-digit number, mono caps label and a rule out to the edge: <c>02  EVERYTHING ─────</c>.
/// </summary>
public sealed class SectionHead : Grid
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SectionHead, string?>(nameof(Text));
    public static readonly StyledProperty<string?> IndexProperty = AvaloniaProperty.Register<SectionHead, string?>(nameof(Index));
    public static readonly StyledProperty<bool> CompactProperty = AvaloniaProperty.Register<SectionHead, bool>(nameof(Compact));

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>"01", "02"… (Nightgrid).</summary>
    public string? Index { get => GetValue(IndexProperty); set => SetValue(IndexProperty, value); }
    /// <summary>The small sidebar label (LIBRARY, TOOLS…) instead of the // header.</summary>
    public bool Compact { get => GetValue(CompactProperty); set => SetValue(CompactProperty, value); }

    private readonly TextBlock _slashes = new() { Text = "//", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _index = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _rule = new() { Height = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };

    public SectionHead()
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*");
        _slashes.Classes.Add("slashes");
        _index.Classes.Add("ngindex");
        SetColumn(_index, 1);
        SetColumn(_label, 2);
        SetColumn(_rule, 3);
        _rule.Bind(Border.BackgroundProperty, this.GetResourceObservable("Line"));
        Children.Add(_slashes);
        Children.Add(_index);
        Children.Add(_label);
        Children.Add(_rule);
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeService.Applied += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ThemeService.Applied -= Refresh;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == IndexProperty || change.Property == CompactProperty) Refresh();
    }

    private void Refresh()
    {
        var ng = ThemeService.IsNightgrid;
        _label.Text = Text;
        _index.Text = Index;
        _label.Classes.Set("label", Compact && !ng);
        _label.Classes.Set("section", !Compact || ng);
        _label.Classes.Set("ngsection", ng);
        _slashes.IsVisible = !ng && !Compact;
        _index.IsVisible = ng && !string.IsNullOrEmpty(Index);
        _rule.IsVisible = ng;
    }
}

/// <summary>
/// A leader line: from a small square at the start, along, an elbow, then straight to a ring node at the end.
/// Mochi points at what Mochi is saying with one in Nightgrid.
/// </summary>
public sealed class Leader : Control
{
    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 8 || h < 4) return;
        var pen = new Pen(Ink.Paper2, 1);
        var y0 = Ink.Snap(h * 0.72);
        var y1 = Ink.Snap(h * 0.28);
        ctx.DrawRectangle(Ink.Paper2, null, new Rect(0, y0 - 1.5, 3, 3));
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(3, y0), false);
            s.LineTo(new Point(w * 0.32, y0));
            s.LineTo(new Point(w * 0.62, y1));
            s.LineTo(new Point(w - 7, y1));
            s.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
        ctx.DrawEllipse(null, pen, new Point(w - 3.5, y1), 3, 3);
    }
}

/// <summary>A row of data: label on the left, a dotted leader, the value in mono on the right.</summary>
public sealed class LeaderRow : Control
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<LeaderRow, string?>(nameof(Label));
    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<LeaderRow, string?>(nameof(Value));

    static LeaderRow() => AffectsRender<LeaderRow>(LabelProperty, ValueProperty);

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(0, 22);

    public override void Render(DrawingContext ctx)
    {
        var label = Ink.Text(Label ?? "", 13, Ink.Paper, FontFamily.Default);
        var value = Ink.Text(Value ?? "", 12, Ink.Paper);
        var w = Bounds.Width;
        var mid = Bounds.Height / 2;
        ctx.DrawText(label, new Point(0, mid - label.Height / 2));
        ctx.DrawText(value, new Point(w - value.Width, mid - value.Height / 2));
        var from = label.Width + 8;
        var to = w - value.Width - 8;
        if (to - from < 8) return;
        var dots = new Pen(Ink.Rule, 1, new DashStyle(new double[] { 1, 3 }, 0));
        var y = Ink.Snap(mid + label.Height * 0.25);
        ctx.DrawLine(dots, new Point(from, y), new Point(to, y));
    }
}

/// <summary>
/// A Code 128 barcode of real data (Savefile's version and this computer's name, a clip's file…), never decoration
/// only, with the encoded text as a tracked caption under it.
/// </summary>
public sealed class Barcode : Control
{
    public static readonly StyledProperty<string?> DataProperty = AvaloniaProperty.Register<Barcode, string?>(nameof(Data));
    public static readonly StyledProperty<bool> CaptionProperty = AvaloniaProperty.Register<Barcode, bool>(nameof(Caption), true);
    public static readonly StyledProperty<HorizontalAlignment> AlignProperty =
        AvaloniaProperty.Register<Barcode, HorizontalAlignment>(nameof(Align), HorizontalAlignment.Left);

    static Barcode() => AffectsRender<Barcode>(DataProperty, CaptionProperty, AlignProperty);

    public string? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public bool Caption { get => GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public HorizontalAlignment Align { get => GetValue(AlignProperty); set => SetValue(AlignProperty, value); }

    // Bar/space widths of the 107 Code 128 symbols (0–102 data, 103–105 start A/B/C, 106 stop).
    private static readonly string[] Patterns =
    {
        "212222","222122","222221","121223","121322","131222","122213","122312","132212","221213","221312","231212",
        "112232","122132","122231","113222","123122","123221","223211","221132","221231","213212","223112","312131",
        "311222","321122","321221","312212","322112","322211","212123","212321","232121","111323","131123","131321",
        "112313","132113","132311","211313","231113","231311","112133","112331","132131","113123","113321","133121",
        "313121","211331","231131","213113","213311","213131","311123","311321","331121","312113","312311","332111",
        "314111","221411","431111","111224","111422","121124","121421","141122","141221","112214","112412","122114",
        "122411","142112","142211","241211","221114","413111","241112","134111","111242","121142","121241","114212",
        "124112","124211","411212","421112","421211","212141","214121","412121","111143","111341","131141","114113",
        "114311","411113","411311","113141","114131","311141","411131","211412","211214","211232","2331112",
    };

    /// <summary>The module widths (bar, space, bar…) for a text in Code 128 set B, with its check symbol and quiet zones left out.</summary>
    public static IReadOnlyList<int> Encode(string text)
    {
        var codes = new List<int> { 104 };
        foreach (var ch in text) codes.Add(ch is >= ' ' and <= '~' ? ch - 32 : '?' - 32);
        var sum = codes[0];
        for (var i = 1; i < codes.Count; i++) sum += i * codes[i];
        codes.Add(sum % 103);
        codes.Add(106);
        var widths = new List<int>();
        foreach (var c in codes) widths.AddRange(Patterns[c].Select(d => d - '0'));
        return widths;
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Caption ? 34 : 22);

    public override void Render(DrawingContext ctx)
    {
        var data = Data;
        if (string.IsNullOrEmpty(data)) return;
        var widths = Encode(data);
        var modules = widths.Sum();
        var caption = Caption ? Ink.Text(data.ToUpperInvariant(), 8.5, Ink.Paper3) : null;
        var barsH = Bounds.Height - (caption is null ? 0 : 13);
        // Whole device pixels per module where it fits, so the bars stay crisp.
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var px = Math.Max(1, Math.Floor(Bounds.Width * scale / modules)) / scale;
        var total = px * modules;
        if (total > Bounds.Width) { px = Bounds.Width / modules; total = Bounds.Width; }
        var x = Align switch
        {
            HorizontalAlignment.Right => Bounds.Width - total,
            HorizontalAlignment.Center => (Bounds.Width - total) / 2,
            _ => 0,
        };
        var x0 = x;
        var ink = Ink.Paper2;
        for (var i = 0; i < widths.Count; i++)
        {
            var wd = widths[i] * px;
            if (i % 2 == 0) ctx.DrawRectangle(ink, null, new Rect(x, 0, wd, barsH));
            x += wd;
        }
        if (caption is null) return;
        var cx = Align switch
        {
            HorizontalAlignment.Right => x0 + total - caption.Width,
            HorizontalAlignment.Center => x0 + (total - caption.Width) / 2,
            _ => x0,
        };
        ctx.DrawText(caption, new Point(Math.Max(0, cx), barsH + 4));
    }
}

/// <summary>Diagonal hatch: empty space, free storage, disabled or reserved areas. Optionally framed.</summary>
public sealed class Hatch : Control
{
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<Hatch, double>(nameof(Gap), 7);
    public static readonly StyledProperty<bool> FramedProperty = AvaloniaProperty.Register<Hatch, bool>(nameof(Framed));

    static Hatch() => AffectsRender<Hatch>(GapProperty, FramedProperty);

    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public bool Framed { get => GetValue(FramedProperty); set => SetValue(FramedProperty, value); }

    public Hatch() => IsHitTestVisible = false;

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 2 || h < 2) return;
        var pen = new Pen(Ink.Rule, 1);
        using (ctx.PushClip(new Rect(0, 0, w, h)))
            for (var x = -h; x < w; x += Math.Max(3, Gap))
                ctx.DrawLine(pen, new Point(x, h), new Point(x + h, 0));
        if (Framed) ctx.DrawRectangle(null, pen, new Rect(0.5, 0.5, w - 1, h - 1));
    }
}

/// <summary>Something that redraws on a slow clock and must stop with the motion budget.</summary>
public abstract class BudgetedControl : Control
{
    private DispatcherTimer? _timer;
    protected abstract TimeSpan Period { get; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer = new DispatcherTimer(Period, DispatcherPriority.Background, (_, _) => OnTick());
        MotionBudget.Changed += Reconsider;
        Reconsider();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        MotionBudget.Changed -= Reconsider;
        _timer?.Stop();
        _timer = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) Reconsider();
    }

    protected bool Running => _timer?.IsEnabled == true;

    private void Reconsider()
    {
        if (_timer is null) return;
        var run = IsVisible && !MotionBudget.Paused && Wanted;
        if (run == _timer.IsEnabled) return;
        if (run) _timer.Start();
        else _timer.Stop();
        InvalidateVisual();
    }

    protected virtual bool Wanted => true;

    protected void Reconsider(bool _) => Reconsider();

    protected abstract void OnTick();
}

/// <summary>The live dot: a small square in signal red, a step blink at 0.5 Hz (one second on, one off). Solid while paused.</summary>
public sealed class LiveDot : BudgetedControl
{
    private bool _off;
    protected override TimeSpan Period => TimeSpan.FromSeconds(1);

    public LiveDot()
    {
        Width = 6;
        Height = 6;
        IsHitTestVisible = false;
    }

    protected override void OnTick()
    {
        _off = !_off;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        if (Running && _off) return;
        ctx.DrawRectangle(Ink.Signal, null, new Rect(Bounds.Size));
    }
}

/// <summary>
/// A trace: Savefile's own processor load as a single 1 px line, newest on the right, with a small signal-red
/// square marking now. One sample a second, shared by every trace; nothing is sampled while paused.
/// </summary>
public sealed class Trace : BudgetedControl
{
    private const int Keep = 90;
    private static readonly double[] Samples = new double[Keep];
    private static int _count, _head;
    private static TimeSpan _cpu;
    private static DateTime _at;
    private static int _lastTick = -1;

    protected override TimeSpan Period => TimeSpan.FromSeconds(1);

    public Trace() => IsHitTestVisible = false;

    /// <summary>Takes one sample, at most once a second however many traces are showing.</summary>
    private static void Sample()
    {
        var tick = Environment.TickCount / 1000;
        if (tick == _lastTick) return;
        _lastTick = tick;
        try
        {
            using var p = Process.GetCurrentProcess();
            var cpu = p.TotalProcessorTime;
            var now = DateTime.UtcNow;
            if (_at != default)
            {
                var wall = (now - _at).TotalSeconds * Environment.ProcessorCount;
                var load = wall <= 0 ? 0 : Math.Clamp((cpu - _cpu).TotalSeconds / wall, 0, 1);
                Samples[_head] = load;
                _head = (_head + 1) % Keep;
                _count = Math.Min(Keep, _count + 1);
            }
            _cpu = cpu;
            _at = now;
        }
        catch { /* no reading this second */ }
    }

    protected override void OnTick()
    {
        Sample();
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 10 || h < 4) return;
        var floor = Ink.Snap(h - 1);
        ctx.DrawLine(new Pen(Ink.Rule, 1, new DashStyle(new double[] { 1, 2 }, 0)), new Point(0, floor), new Point(w - 4, floor));
        if (_count < 2) return;
        var step = (w - 4) / (Keep - 1);
        // Loads are small most of the time: a square-root scale keeps the shape readable without clipping spikes.
        double Y(double v) => floor - Math.Sqrt(v) * (h - 3);
        var g = new StreamGeometry();
        Point last = default;
        using (var s = g.Open())
        {
            for (var i = 0; i < _count; i++)
            {
                var v = Samples[(_head - _count + i + Keep) % Keep];
                var p = new Point((Keep - _count + i) * step, Y(v));
                if (i == 0) s.BeginFigure(p, false);
                else s.LineTo(p);
                last = p;
            }
            s.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Ink.Paper2, 1), g);
        ctx.DrawRectangle(Ink.Signal, null, new Rect(last.X - 1.5, last.Y - 1.5, 3, 3));
    }
}

/// <summary>
/// A line circle: a ring with degree ticks, a 2 px arc for the value and the value in mono in the middle. With
/// Spin, the tick layer steps round one tick a second (one layer only), within the motion budget.
/// </summary>
public sealed class TickRing : BudgetedControl
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<TickRing, double>(nameof(Value));
    public static readonly StyledProperty<bool> SpinProperty = AvaloniaProperty.Register<TickRing, bool>(nameof(Spin));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<TickRing, string?>(nameof(Text));

    static TickRing() => AffectsRender<TickRing>(ValueProperty, TextProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool Spin { get => GetValue(SpinProperty); set => SetValue(SpinProperty, value); }
    /// <summary>What the middle says; the value as a percentage when unset.</summary>
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private int _step;
    protected override TimeSpan Period => TimeSpan.FromSeconds(1);
    protected override bool Wanted => Spin;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SpinProperty) Reconsider(true);
    }

    protected override void OnTick()
    {
        _step = (_step + 1) % 60;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 16) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var outer = size / 2 - 1;
        var ring = outer - 6;
        var rule = new Pen(Ink.Rule, 1);
        ctx.DrawEllipse(null, rule, c, ring, ring);
        // Degree ticks: every 6°, longer every 30°; the layer turns one tick a second while spinning.
        var tick = new Pen(Ink.Paper3, 1);
        for (var i = 0; i < 60; i++)
        {
            var a = (i + _step) * Math.PI / 30;
            var len = i % 5 == 0 ? 5 : 2.5;
            var (sn, cs) = Math.SinCos(a);
            ctx.DrawLine(tick, new Point(c.X + cs * (outer - len), c.Y + sn * (outer - len)), new Point(c.X + cs * outer, c.Y + sn * outer));
        }
        var v = Math.Clamp(Value, 0, 1);
        if (v > 0.001)
        {
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                var start = -Math.PI / 2;
                var end = start + v * 2 * Math.PI * 0.9999;
                s.BeginFigure(new Point(c.X + Math.Cos(start) * ring, c.Y + Math.Sin(start) * ring), false);
                s.ArcTo(new Point(c.X + Math.Cos(end) * ring, c.Y + Math.Sin(end) * ring), new Size(ring, ring), 0, v > 0.5, SweepDirection.Clockwise);
                s.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(Ink.Paper, 2), g);
        }
        var text = Ink.Text(Text ?? $"{Math.Round(v * 100)}%", Math.Max(9, size * 0.17), Ink.Paper);
        ctx.DrawText(text, new Point(c.X - text.Width / 2, c.Y - text.Height / 2));
    }
}

/// <summary>A ghost word: big display type as an outline at ≤ 5 % opacity, behind an empty page.</summary>
public sealed class GhostWord : Control
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<GhostWord, string?>(nameof(Text));

    static GhostWord() => AffectsRender<GhostWord>(TextProperty);

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public GhostWord()
    {
        IsHitTestVisible = false;
        Opacity = 0.05;
    }

    public override void Render(DrawingContext ctx)
    {
        if (string.IsNullOrEmpty(Text) || Bounds.Width < 20) return;
        var probe = Ink.Text(Text, 100, Ink.Paper, Ink.Display);
        var size = Math.Clamp(100 * Bounds.Width / Math.Max(1, probe.Width), 40, Bounds.Height * 0.9);
        var ft = Ink.Text(Text, size, Ink.Paper, Ink.Display);
        var geo = ft.BuildGeometry(new Point((Bounds.Width - ft.Width) / 2, (Bounds.Height - ft.Height) / 2));
        if (geo is not null) ctx.DrawGeometry(null, new Pen(Ink.Paper, 1.2), geo);
    }
}

/// <summary>
/// Storage as one hairline strip: your videos in paper, everything else on the drive as a ruled fill, and the free
/// space hatched (the dossier's mark for empty space).
/// </summary>
public sealed class StorageStrip : Control
{
    public static readonly StyledProperty<double> MineProperty = AvaloniaProperty.Register<StorageStrip, double>(nameof(Mine));
    public static readonly StyledProperty<double> OtherProperty = AvaloniaProperty.Register<StorageStrip, double>(nameof(Other));

    static StorageStrip() => AffectsRender<StorageStrip>(MineProperty, OtherProperty);

    public double Mine { get => GetValue(MineProperty); set => SetValue(MineProperty, value); }
    public double Other { get => GetValue(OtherProperty); set => SetValue(OtherProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 10 || h < 4) return;
        // Your videos always get a visible sliver, however small they are next to the drive.
        var mine = Mine <= 0 ? 0 : Math.Max(2, Math.Round(w * Math.Clamp(Mine, 0, 1)));
        var other = Math.Round(w * Math.Clamp(Other, 0, 1));
        ctx.DrawRectangle(Ink.Paper, null, new Rect(0, 0, mine, h));
        ctx.DrawRectangle(Ink.Brush("Bg3", ThemeService.Ng.Ink3), null, new Rect(mine, 0, other, h));
        var rule = new Pen(Ink.Rule, 1);
        var free = new Rect(mine + other, 0, Math.Max(0, w - mine - other), h);
        using (ctx.PushClip(free))
            for (var x = free.X - h; x < free.Right; x += 6)
                ctx.DrawLine(rule, new Point(x, h), new Point(x + h, 0));
        ctx.DrawLine(rule, new Point(Ink.Snap(mine + other), 0), new Point(Ink.Snap(mine + other), h));
        ctx.DrawRectangle(null, rule, new Rect(0.5, 0.5, w - 1, h - 1));
    }
}

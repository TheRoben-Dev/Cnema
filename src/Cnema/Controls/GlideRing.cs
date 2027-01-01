using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Cnema.Controls;

/// <summary>
/// One shared highlight that glides from card to card instead of each card lighting up on its own, like a
/// console menu cursor: a flat accent tint and a crisp accent border round the card under the pointer (or the
/// one with keyboard focus). It follows its card every frame while it moves, so it stays attached while the
/// grid scrolls, and it is clipped to the list the card is in. The gaps between cards count as still being on the
/// last card, so crossing one never breaks the glide. With Reduced motion it jumps instead of gliding.
/// Lives in an overlay over the library and never takes a click.
/// </summary>
public sealed class GlideRing : Control
{
    public static readonly StyledProperty<bool> SnapProperty = AvaloniaProperty.Register<GlideRing, bool>(nameof(Snap));
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<GlideRing, IBrush?>(nameof(Accent));

    /// <summary>Jump straight to the card (Reduced motion).</summary>
    public bool Snap { get => GetValue(SnapProperty); set => SetValue(SnapProperty, value); }
    /// <summary>The ring colour; the theme's Accent when unset.</summary>
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    /// <summary>The class of the buttons the ring goes to.</summary>
    public string CardClass { get; set; } = "card";

    /// <summary>How far outside its card the pointer may be, in a gap, with the ring still holding on to it.</summary>
    private const double GapReach = 20;
    /// <summary>How long the ring waits on its card once the pointer has gone elsewhere, before it fades (seconds).</summary>
    private const double Linger = 0.12;

    private Control? _target;
    private bool _leaving;
    private double _leftFor;
    /// <summary>Where the pointer is, in the window; null when it's outside, or when the keyboard moved the ring last.</summary>
    private Point? _pointer;
    private Rect _shown;
    private Rect _clip;
    private double _alpha;
    private double _press;
    private bool _ticking;
    private TimeSpan? _last;
    private TopLevel? _top;

    public GlideRing()
    {
        IsHitTestVisible = false;
        ClipToBounds = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top is null) return;
        _top.AddHandler(PointerMovedEvent, OnPointer, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _top.AddHandler(PointerExitedEvent, OnLeft, Avalonia.Interactivity.RoutingStrategies.Direct, handledEventsToo: true);
        _top.AddHandler(PointerPressedEvent, OnPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _top.AddHandler(GotFocusEvent, OnFocus, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_top is null) return;
        _top.RemoveHandler(PointerMovedEvent, OnPointer);
        _top.RemoveHandler(PointerExitedEvent, OnLeft);
        _top.RemoveHandler(PointerPressedEvent, OnPressed);
        _top.RemoveHandler(GotFocusEvent, OnFocus);
        _top = null;
    }

    private Control? CardOf(object? source)
    {
        for (var v = source as Visual; v is not null; v = v.GetVisualParent())
        {
            if (v is Button b && b.Classes.Contains(CardClass)) return b;
        }
        return null;
    }

    private void OnPointer(object? sender, PointerEventArgs e)
    {
        if (!IsEffectivelyVisible) return;
        _pointer = e.GetPosition(_top);
        FollowPointer();
    }

    private void FollowPointer()
    {
        if (_top is null || _pointer is not { } at) return;
        // What's under the pointer, not the event's source (a card's child may have captured it).
        var hit = _top.InputHitTest(at) as Visual;
        if (CardOf(hit) is { } card) MoveTo(card);
        else if (_target is not null && !InGap(hit)) Leave();
        else _leaving = false;
    }

    /// <summary>
    /// The pointer is in the gap beside the ring's card, on its way to the next one. Only the list behind the card
    /// counts: a panel or menu over it is somewhere else.
    /// </summary>
    private bool InGap(Visual? hit) =>
        _target is not null && hit is not null && hit.IsVisualAncestorOf(_target)
        && PointerHere() is { } p && Measure(_target) is { } m
        && m.Clip.Contains(p) && m.Rect.Inflate(GapReach).Contains(p);

    /// <summary>The pointer in this control's space.</summary>
    private Point? PointerHere() => _pointer is { } at ? _top?.TranslatePoint(at, this) : null;

    private void OnLeft(object? sender, PointerEventArgs e)
    {
        _pointer = null;
        Leave();
    }

    private void Leave()
    {
        if (_target is null || _leaving) return;
        _leaving = true;
        _leftFor = 0;
        Kick();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_target is not null && CardOf(e.Source) == _target)
        {
            _press = 1;
            Kick();
        }
    }

    private void OnFocus(object? sender, GotFocusEventArgs e)
    {
        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional && CardOf(e.Source) is { } card)
        {
            _pointer = null;
            MoveTo(card);
        }
    }

    private void MoveTo(Control card)
    {
        _leaving = false;
        if (card == _target) return;
        _target = card;
        Kick();
    }

    /// <summary>The card's rectangle in this control's space, and the visible part of the list it sits in.</summary>
    private (Rect Rect, Rect Clip)? Measure(Control card)
    {
        if (!card.IsEffectivelyVisible || card.GetVisualRoot() is null) return null;
        var tl = card.TranslatePoint(default, this);
        if (tl is null) return null;
        var rect = new Rect(tl.Value, card.Bounds.Size);
        var clip = new Rect(Bounds.Size);
        if (card.FindAncestorOfType<ScrollViewer>() is { } sv && sv.TranslatePoint(default, this) is { } o)
            clip = clip.Intersect(new Rect(o, sv.Bounds.Size));
        return (rect, clip);
    }

    private void Kick()
    {
        if (_ticking || _top is null) return;
        _ticking = true;
        _last = null;
        _top.RequestAnimationFrame(Tick);
    }

    private void Tick(TimeSpan now)
    {
        var dt = _last is { } l ? Math.Clamp((now - l).TotalSeconds, 0, 1 / 30.0) : 1 / 60.0;
        _last = now;
        if (_leaving && (_leftFor += dt) >= Linger)
        {
            _target = null;
            _leaving = false;
        }
        // The list scrolled under a still pointer, or was refreshed and gave this card another video: go to the
        // card that's under the pointer now, and wait where we are until that's known instead of chasing this one.
        var strayed = false;
        if (!_leaving && PointerHere() is { } p && _target is not null && Measure(_target) is { } was && !was.Rect.Contains(p))
        {
            FollowPointer();
            strayed = _target is not null && Measure(_target) is { } next && !next.Rect.Inflate(GapReach).Contains(p);
        }
        var wantAlpha = 0.0;
        // A card scrolled out of its list (or handed back for reuse, parked far away) hides the ring where it is.
        if (_target is not null && Measure(_target) is { } m && m.Rect.Intersects(m.Clip))
        {
            wantAlpha = 1;
            _clip = m.Clip;
            // Arriving from nowhere: start right on the card (fading in), don't fly in from the last place.
            if (Snap || _alpha <= 0.01) _shown = m.Rect;
            else if (!strayed)
            {
                // Critically damped-ish ease: quick to set off, soft on arrival.
                var k = 1 - Math.Exp(-dt * 22);
                _shown = new Rect(
                    _shown.X + (m.Rect.X - _shown.X) * k, _shown.Y + (m.Rect.Y - _shown.Y) * k,
                    _shown.Width + (m.Rect.Width - _shown.Width) * k, _shown.Height + (m.Rect.Height - _shown.Height) * k);
            }
        }
        else if (_target is { } gone && (!gone.IsEffectivelyVisible || gone.GetVisualRoot() is null)) _target = null;

        _alpha += (wantAlpha - _alpha) * (Snap ? 1 : 1 - Math.Exp(-dt * 16));
        _press = Math.Max(0, _press - dt * 5);
        InvalidateVisual();

        var settled = _target is null ? _alpha < 0.01 : false;
        if (settled)
        {
            _alpha = 0;
            _ticking = false;
            return;
        }
        // Keep following the card while it is shown (it may scroll or grow); a frame is cheap.
        _top?.RequestAnimationFrame(Tick);
    }

    public override void Render(DrawingContext ctx)
    {
        if (_alpha <= 0.01 || _shown.Width < 2) return;
        var accent = Accent ?? (this.TryFindResource("Accent", ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.MediumPurple);
        var color = accent is ISolidColorBrush s ? s.Color : Colors.MediumPurple;
        // A quick squeeze on press, so a click has a visible answer.
        var inset = _press * 3;
        var r = _shown.Deflate(inset - 1.5);
        if (Cnema.Services.ThemeService.IsDossier)
        {
            RenderDossier(ctx, color);
            return;
        }
        using (ctx.PushClip(_clip))
        using (ctx.PushOpacity(_alpha))
        {
            var fill = new SolidColorBrush(color, 0.10);
            ctx.DrawRectangle(fill, new Pen(new SolidColorBrush(color), 3), new RoundedRect(r, 12));
        }
    }

    /// <summary>
    /// Dossier: the cursor is a hairline frame in paper (2 px: it is the active one) with "+" marks just outside
    /// its corners, the dossier's frame-and-crosshairs, and no fill or glow.
    /// </summary>
    private void RenderDossier(DrawingContext ctx, Color paper)
    {
        var inset = _press * 2;
        var r = _shown.Deflate(inset);
        var clip = _clip.Inflate(12);
        using (ctx.PushClip(clip))
        using (ctx.PushOpacity(_alpha))
        {
            static double S(double v) => Math.Round(v);
            var frame = new Rect(new Point(S(r.X) + 1, S(r.Y) + 1), new Point(S(r.Right) - 1, S(r.Bottom) - 1));
            ctx.DrawRectangle(null, new Pen(new SolidColorBrush(paper), 2), frame);
            var mark = new Pen(new SolidColorBrush(paper, 0.7), 1);
            const double off = 8, arm = 5;
            foreach (var (x, y) in new[] { (r.X - off, r.Y - off), (r.Right + off, r.Y - off), (r.X - off, r.Bottom + off), (r.Right + off, r.Bottom + off) })
            {
                var cx = Math.Floor(x) + 0.5;
                var cy = Math.Floor(y) + 0.5;
                ctx.DrawLine(mark, new Point(cx - arm, cy), new Point(cx + arm, cy));
                ctx.DrawLine(mark, new Point(cx, cy - arm), new Point(cx, cy + arm));
            }
        }
    }
}

using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>
/// A card that opens over the page behind (which stays visible, dimmed and blurred): menus,
/// questions, progress. It pops in with a small overshoot and shrinks away.
/// </summary>
public abstract partial class CardPage : Screen
{
    public override bool IsOverlay => true;

    protected PanelContainer? Card { get; private set; }

    protected virtual float CardWidth => 620;

    /// <summary>Builds the card and returns the column to fill.</summary>
    protected VBoxContainer MakeCard(string? title = null, string? message = null)
    {
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        Card = new PanelContainer { CustomMinimumSize = new Vector2(CardWidth, 0) };
        var box = UiTheme.Box(UiTheme.Panel, 1, 24, UiTheme.Line);
        box.ContentMarginLeft = box.ContentMarginRight = 26;
        box.ContentMarginTop = 24;
        box.ContentMarginBottom = 24;
        Card.AddThemeStyleboxOverride("panel", box);
        center.AddChild(Card);
        var col = Column(10);
        Card.AddChild(col);
        if (title != null)
        {
            var t = UiTheme.Heading(title, 24);
            t.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            col.AddChild(t);
        }
        if (message != null)
        {
            var m = UiTheme.Label(message, UiTheme.FontSize - 1, UiTheme.Dim, wrap: true);
            col.AddChild(m);
        }
        if (title != null || message != null)
        {
            col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        }
        return col;
    }

    public override void AnimateOpen()
    {
        if (Card == null || !Anim.Enabled)
        {
            return;
        }
        Card.PivotOffset = Card.Size / 2;
        Card.Resized += () => Card.PivotOffset = Card.Size / 2;
        Card.Scale = new Vector2(0.9f, 0.9f);
        Card.Modulate = Colors.Transparent;
        var t = CreateTween().SetParallel();
        t.TweenProperty(Card, "scale", Vector2.One, 0.22).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        t.TweenProperty(Card, "modulate:a", 1f, 0.12);
    }

    public override void AnimateClose(Action done)
    {
        if (Card == null || !Anim.Enabled || !IsInsideTree())
        {
            done();
            return;
        }
        var t = CreateTween().SetParallel();
        t.TweenProperty(Card, "scale", new Vector2(0.94f, 0.94f), 0.1).SetEase(Tween.EaseType.In);
        t.TweenProperty(Card, "modulate:a", 0f, 0.1);
        t.Chain().TweenCallback(Callable.From(done));
    }
}

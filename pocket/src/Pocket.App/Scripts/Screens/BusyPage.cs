using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>A card with a progress bar while something runs (saving a trim, an update). Mochi keeps you company.</summary>
public partial class BusyPage : CardPage
{
    private readonly string _title;
    private readonly CancellationTokenSource? _cts;
    private ProgressBar? _bar;
    private Button? _cancel;

    public BusyPage(string title, CancellationTokenSource? cts)
    {
        _title = title;
        _cts = cts;
    }

    public override IEnumerable<(string Action, string Label)> Hints => [];

    public override bool ShowsAccept => _cts != null;

    protected override float CardWidth => 560;

    protected override void Build()
    {
        var col = MakeCard();
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 14);
        if (App.Settings.Current.Mochi)
        {
            head.AddChild(new Mochi(64) { Mood = MochiMood.Curious, FollowsFocus = false, SizeFlagsVertical = SizeFlags.ShrinkCenter });
        }
        var title = UiTheme.Heading(_title, 24);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        head.AddChild(title);
        col.AddChild(head);
        _bar = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, Indeterminate = true, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 12) };
        col.AddChild(_bar);
        if (_cts != null)
        {
            col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
            _cancel = new ActionButton("Cancel", () => _cts.Cancel());
            col.AddChild(_cancel);
        }
    }

    public void SetProgress(double p)
    {
        if (_bar == null || !IsInstanceValid(_bar))
        {
            return;
        }
        _bar.Indeterminate = p < 0;
        if (p >= 0)
        {
            _bar.Value = p;
        }
    }

    public override void FocusDefault() => _cancel?.GrabFocus();

    public override bool OnBack()
    {
        _cts?.Cancel();
        return true;  // the busy page closes itself when the work stops
    }
}

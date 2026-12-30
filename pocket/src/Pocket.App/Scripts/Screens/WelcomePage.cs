using Pocket.Core;
using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>The first start: Mochi says hello and explains, in a few speech bubbles, how clipping works.</summary>
public partial class WelcomePage : Screen
{
    private Mochi? _mochi;
    private SpeechBubble? _bubble;
    private Button? _next;

    public override bool FullScreen => true;

    public override bool ShowsAccept => false;

    protected override void Build()
    {
        var bg = new ColorRect { Color = UiTheme.Bg, MouseFilter = MouseFilterEnum.Ignore };
        bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(bg);
        AddChild(new Drift());
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(860, 0) };
        col.AddThemeConstantOverride("separation", 22);
        center.AddChild(col);

        var brand = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        brand.AddThemeConstantOverride("separation", 14);
        brand.AddChild(new Header.Logo(54) { SizeFlagsVertical = SizeFlags.ShrinkCenter });
        brand.AddChild(UiTheme.Heading("Savefile Pocket", 40));
        col.AddChild(brand);
        var tag = UiTheme.Label("Some saves you never overwrite.", UiTheme.FontSize, UiTheme.Dim);
        tag.HorizontalAlignment = HorizontalAlignment.Center;
        col.AddChild(tag);
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 10) });

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, CustomMinimumSize = new Vector2(0, 210) };
        row.AddThemeConstantOverride("separation", 8);
        _mochi = new Mochi(170) { SizeFlagsVertical = SizeFlags.ShrinkEnd, Mood = MochiMood.Happy, FollowsFocus = false };
        row.AddChild(_mochi);
        _bubble = new SpeechBubble(560) { Speaker = _mochi, SizeFlagsVertical = SizeFlags.ShrinkCenter, Voice = App.Settings.Current.SoundVolume > 0 };
        row.AddChild(_bubble);
        col.AddChild(row);

        _next = new ActionButton("Next", Next) { Alignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(320, 56), SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        col.AddChild(_next);

        var s = App.Settings.Current;
        var bubble = _bubble;
        GetTree().CreateTimer(0.5).Timeout += () =>
        {
            if (IsInstanceValid(bubble) && bubble.IsInsideTree())
            {
                if (DesktopApp.Used)
                {
                    bubble.Say(
                        "Hi! I'm *Mochi*. I look after your clips.",
                        Loc.F("*Savefile*, the desktop app, remembers the last *{0} seconds* while you play. Nothing is saved until you ask.", s.ClipSeconds),
                        Loc.F("Something great happened? Press *{0}* and it's a clip. *{1}* takes a screenshot.", MochiTalk.ClipBind(), MochiTalk.ShotBind()),
                        App.Service.Desktop is DesktopState.Missing
                            ? "Savefile isn't on this computer yet. *Settings*, then *Clipping*, shows you where to get it."
                            : "You can change those buttons in *Settings*, and use keyboard shortcuts too.",
                        "Everything stays on this device. Ready?");
                    return;
                }
                bubble.Say(
                    "Hi! I'm *Mochi*. I look after your clips.",
                    Loc.F("While you play, I quietly remember the last *{0} seconds*. Nothing is saved until you ask.", s.ClipSeconds),
                    Loc.F("Something great happened? Press *{0}* and it's a clip. *{1}* takes a screenshot.", MochiTalk.ClipBind(), MochiTalk.ShotBind()),
                    "You can change those buttons in *Settings*, and use keyboard shortcuts too.",
                    "Everything stays on this device. Ready?");
            }
        };
    }

    private void Next()
    {
        if (_bubble == null)
        {
            return;
        }
        if (!_bubble.Showing)
        {
            return;
        }
        if (_bubble.Typing || _bubble.HasMore)
        {
            _bubble.Advance();
            if (!_bubble.HasMore)
            {
                _next!.Text = "Let's go";
            }
            return;
        }
        App.Settings.Save(App.Settings.Current with { Welcomed = true, LastSeenVersion = Pocket.Core.Updates.AppUpdater.DisplayVersion(App.Updater.CurrentVersion) });
        _mochi?.Hop(1.2f);
        App.Close(this);
        if (DesktopApp.Used)
        {
            return;  // nothing to set up: Savefile records
        }
        var (recorder, _) = Setup.Missing(App.Paths);
        if (recorder && ServiceLink.Cli(App.Updater) != null)
        {
            App.Push(new SetupPage());
        }
    }

    public override bool OnBack() => true;  // no way out but through: it's five short bubbles

    public override void FocusDefault() => _next?.GrabFocus();
}

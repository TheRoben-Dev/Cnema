using Godot;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>
/// The one step that needs the password: letting the recorder read the screen in Game Mode, and
/// letting keyboard shortcuts be seen. Explains what it does and why, and runs it (in Desktop
/// Mode, where a password window can open).
/// </summary>
public partial class SetupPage : CardPage
{
    private Control? _first;

    protected override float CardWidth => 760;

    protected override void Build()
    {
        var (recorder, keyboards) = Setup.Missing(App.Paths);
        var bundled = Setup.StageRecorder(App.Paths) != null;
        var col = MakeCard("One step for Game Mode");
        void Line(bool ok, string text)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 12);
            row.AddChild(UiTheme.Heading(ok ? "✓" : "•", 20, ok ? UiTheme.Good : UiTheme.Warn));
            var l = UiTheme.Label(text, UiTheme.FontSize - 1, UiTheme.Text, wrap: true);
            l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(l);
            col.AddChild(row);
        }
        col.AddChild(UiTheme.Label("Game Mode doesn't let apps look at the screen or the keyboard on their own. Savefile Pocket asks for that once, with your password. It changes two small things and nothing else:", UiTheme.FontSize - 1, UiTheme.Dim, wrap: true));
        Line(!recorder, recorder ? "The recorder may read the screen (needed to clip in Game Mode)." : "The recorder may read the screen.");
        Line(!keyboards, keyboards ? "Keyboard shortcuts can be seen (needed for binds on keys and back buttons)." : "Keyboard shortcuts can be seen.");
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        var rows = new List<Control>();
        if (!recorder && !keyboards)
        {
            col.AddChild(UiTheme.Label("Everything is set up. Nothing more to do here.", UiTheme.FontSize - 1, UiTheme.Good, wrap: true));
        }
        else if (!bundled)
        {
            col.AddChild(UiTheme.Label("This copy has no recorder bundled (a development build). Install gpu-screen-recorder from your distribution instead.", UiTheme.FontSize - 1, UiTheme.Warn, wrap: true));
        }
        else if (SteamSetup.InGameMode)
        {
            col.AddChild(UiTheme.Label("A password window can't open in Game Mode. Do this once:\n1. Press the Steam button, choose Power, then Switch to Desktop.\n2. Open Savefile Pocket from the app menu and come back to this page.\n\nNo password yet on your Steam Deck? In Desktop Mode open Konsole and type: passwd", UiTheme.FontSize - 1, UiTheme.Text, wrap: true));
        }
        else
        {
            var go = new ActionButton("Ask for my password and set it up", Run);
            col.AddChild(go);
            rows.Add(go);
        }
        var close = new ActionButton(recorder || keyboards ? "Not now" : "Close", () => App.Close(this));
        col.AddChild(close);
        rows.Add(close);
        _first = rows[0];
        Focus.Column(rows);
    }

    private void Run()
    {
        App.Busy(Loc.T("Waiting for your password"), (_, _) => Task.Run(() => Setup.Grant(App.Paths) ?? ""), problem =>
        {
            if (problem.Length > 0)
            {
                App.Error(problem);
                return;
            }
            App.Service.RestartAfterUpdate();
            App.Service.Poke();
            App.Success("Done. Clipping works in Game Mode now.");
            if (App.TopOrNull == this)
            {
                Rebuild();
            }
        }, cancellable: false);
    }

    public override void FocusDefault() => _first?.GrabFocus();
}

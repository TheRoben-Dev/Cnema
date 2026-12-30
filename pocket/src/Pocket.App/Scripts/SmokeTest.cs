using Godot;
using Pocket.App.Screens;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App;

/// <summary>
/// `SavefilePocket -- --smoke &lt;dir&gt;`: drives the gallery with scripted controller and keyboard
/// input, saves a screenshot after each step and quits. CI runs it under Xvfb against a made-up
/// library (see tools/smoke/run-ui-smoke.sh). Exit code 1 if a step throws or lands somewhere else.
/// </summary>
public partial class SmokeTest : Node
{
    private static readonly string? Only = OS.GetEnvironment("SMOKE_ONLY") is { Length: > 0 } o ? o : null;

    private readonly string _outDir;
    private readonly Queue<(string Name, Action Act, double Wait, string? Expect, string? Tab, Type? Top)> _steps = new();
    private double _wait = 1.5;
    private int _shot;
    private int _failures;

    private static Main App => Main.Instance;

    public SmokeTest(string outDir)
    {
        _outDir = outDir;
        Directory.CreateDirectory(outDir);

        // First start: Mochi says hello and walks through the buttons.
        Step("welcome", () => App.Push(new WelcomePage()), wait: 2.5, top: typeof(WelcomePage));
        Step("welcome-2", () => Tap(JoyButton.A, 2), wait: 1.8, top: typeof(WelcomePage));
        Step("welcome-3", () => Tap(JoyButton.A, 2), wait: 1.8, top: typeof(WelcomePage));
        Step("welcome-done", () =>
        {
            for (var i = 0; i < 14 && App.Top is WelcomePage; i++)
            {
                Tap(JoyButton.A);
            }
        }, wait: 2.0, tab: "Clips");
        // A build with its recorder bundled goes on to the one-time setup page, as a new install does.
        Step("welcome-setup", () => BackTo<GalleryScreen>(), wait: 1.0, tab: "Clips", top: typeof(GalleryScreen));

        // The clip grid: real joypad events through Pad's translation layer.
        Step("clips", () => { }, wait: 2.5, tab: "Clips");
        Step("clips-right", () => Tap(JoyButton.DpadRight), tab: "Clips");
        Step("clips-preview", () => { }, wait: 2.2, tab: "Clips");
        Step("clips-down", () => Tap(JoyButton.DpadDown), tab: "Clips");
        Step("clips-stick", () => { Stick(1f, 0f); Stick(0f, 0f); Input.FlushBufferedEvents(); }, tab: "Clips");
        Step("clips-favourite", () => Tap(JoyButton.X), wait: 1.2, tab: "Clips");
        Step("clips-filter", () => Tap(JoyButton.Start), wait: 1.0, top: typeof(ChoicePage));
        Step("clips-filter-closed", () => Tap(JoyButton.B), wait: 0.8, top: typeof(GalleryScreen));
        Step("clips-menu", () => Tap(JoyButton.Y), wait: 1.0, top: typeof(ChoicePage));
        Step("clips-menu-closed", () => Tap(JoyButton.B), wait: 0.8, top: typeof(GalleryScreen));
        // Picking several: start on the focused card, add its neighbour, open the actions, back out twice.
        Step("clips-select", () =>
        {
            var gallery = (GalleryScreen)App.TopOrNull!;
            gallery.StartSelecting(((ClipCard)GetViewport().GuiGetFocusOwner()).Item);
        }, wait: 1.0, tab: "Clips", top: typeof(GalleryScreen));
        Step("clips-select-more", () => { Tap(JoyButton.DpadLeft); Tap(JoyButton.A); }, wait: 1.0, top: typeof(GalleryScreen));
        Step("clips-select-actions", () => Tap(JoyButton.Y), wait: 1.0, top: typeof(ChoicePage));
        Step("clips-select-back", () => Tap(JoyButton.B), wait: 0.8, top: typeof(GalleryScreen));
        Step("clips-select-stopped", () =>
        {
            Tap(JoyButton.B);
            Input.FlushBufferedEvents();
        }, wait: 0.8, tab: "Clips", top: typeof(GalleryScreen));
        Step("clips-select-off", () =>
        {
            if (ClipArt.Selecting != null)
            {
                throw new InvalidOperationException("B didn't stop the selection");
            }
        }, wait: 0.3, top: typeof(GalleryScreen));
        Step("clips-mochi", () => Tap(JoyButton.DpadUp, 3), wait: 1.0, tab: "Clips");
        Step("clips-mochi-talk", () => Tap(JoyButton.A), wait: 2.2, tab: "Clips");
        Step("clips-back-down", () => Tap(JoyButton.DpadDown), wait: 0.8, tab: "Clips");

        // The player.
        Step("player", () => Tap(JoyButton.A), wait: 3.0, top: typeof(PlayerScreen));
        Step("player-pause", () => Tap(JoyButton.A), wait: 1.0, top: typeof(PlayerScreen));
        Step("player-seek", () => Trigger(JoyAxis.TriggerRight), wait: 1.2, top: typeof(PlayerScreen));
        Step("player-step", () => Tap(JoyButton.DpadRight, 2), wait: 1.0, top: typeof(PlayerScreen));
        Step("player-next", () => Tap(JoyButton.RightShoulder), wait: 2.0, top: typeof(PlayerScreen));
        Step("player-trim", () => Tap(JoyButton.Y), wait: 2.5, top: typeof(TrimScreen));

        // Trimming: move the play head, mark both ends, preview, save as a new clip.
        Step("trim-start", () =>
        {
            Tap(JoyButton.DpadRight, 4);
            Tap(JoyButton.LeftShoulder);
        }, wait: 1.2, top: typeof(TrimScreen));
        Step("trim-end", () =>
        {
            Tap(JoyButton.DpadRight, 6);
            Tap(JoyButton.RightShoulder);
        }, wait: 1.2, top: typeof(TrimScreen));
        Step("trim-preview", () => Tap(JoyButton.A), wait: 1.5, top: typeof(TrimScreen));
        Step("trim-save", () => Tap(JoyButton.Y), wait: 1.0, top: typeof(ChoicePage));
        Step("trim-saved", () =>
        {
            _clipsBefore = App.Library.Clips.Count();
            Tap(JoyButton.A);
            // Encoding takes as long as the machine needs; a trim that never ends still fails the next step.
            WaitFor("the trimmed clip", () => App.Library.Clips.Count() > _clipsBefore, 45);
        }, wait: 5.0);
        Step("trim-in-library", () =>
        {
            if (App.Library.Clips.Count() != _clipsBefore + 1)
            {
                throw new InvalidOperationException($"trimming made {App.Library.Clips.Count() - _clipsBefore} new clips, expected 1");
            }
            BackTo<GalleryScreen>();
        }, wait: 1.5, tab: "Clips", top: typeof(GalleryScreen));

        // Delete goes to the bin; the bin gives it back.
        Step("delete-ask", () =>
        {
            var card = GetViewport().GuiGetFocusOwner() as ClipCard ?? throw new InvalidOperationException("no clip in focus");
            ItemMenu.Delete(card.Item, App.Top as GalleryScreen);
        }, wait: 1.0);
        Step("delete-done", () =>
        {
            if (App.Top is ConfirmPage)
            {
                Tap(JoyButton.A);
            }
        }, wait: 1.5, tab: "Clips", top: typeof(GalleryScreen));

        // Screenshots.
        Step("shots", () => Tap(JoyButton.RightShoulder), wait: 2.0, tab: "Screenshots");
        Step("shot-open", () => Tap(JoyButton.A), wait: 1.5, top: typeof(ShotScreen));
        Step("shot-zoom", () => Tap(JoyButton.A), wait: 1.2, top: typeof(ShotScreen));
        Step("shot-next", () => { Tap(JoyButton.A); Tap(JoyButton.RightShoulder); }, wait: 1.2, top: typeof(ShotScreen));
        Step("shot-closed", () => Tap(JoyButton.B), wait: 1.0, tab: "Screenshots", top: typeof(GalleryScreen));

        // Settings, pane by pane.
        Step("settings", () => Tap(JoyButton.RightShoulder), wait: 1.5, tab: "Settings");
        foreach (var pane in new[] { "buttons", "sound", "storage", "backup", "look", "updates", "about" })
        {
            Step("settings-" + pane, () => Tap(JoyButton.DpadDown), wait: 1.0, tab: "Settings");
        }
        Step("settings-into-pane", () =>
        {
            Tap(JoyButton.DpadUp, 2);  // Look and feel
            Tap(JoyButton.DpadRight);
        }, wait: 1.0, tab: "Settings");
        Step("settings-left-stays", () => Tap(JoyButton.DpadLeft), wait: 0.8, tab: "Settings");
        Step("settings-right-steps", () => Tap(JoyButton.DpadRight), wait: 0.8, tab: "Settings");
        Step("settings-left-steps", () => Tap(JoyButton.DpadLeft), wait: 0.8, tab: "Settings");
        Step("settings-still-on-row", () =>
        {
            // Left and right only change the value, also when the change rebuilds the page (theme).
            if (GetViewport().GuiGetFocusOwner() is not Stepper)
            {
                throw new InvalidOperationException("left on an option row moved focus away from the row");
            }
        }, wait: 0.4, tab: "Settings");
        Step("bind-pad", () => App.Push(new BindPage("Save a clip", keys: false, _ => { })), wait: 1.2, top: typeof(BindPage));
        Step("bind-pad-held", () =>
        {
            Joy(JoyButton.Back, true);
            Joy(JoyButton.RightStick, true);
            Input.FlushBufferedEvents();
        }, wait: 0.8, top: typeof(BindPage));
        Step("bind-pad-done", () =>
        {
            Joy(JoyButton.Back, false);
            Joy(JoyButton.RightStick, false);
            Input.FlushBufferedEvents();
        }, wait: 2.0, tab: "Settings");
        if (!DesktopApp.Used)  // Windows has no raw devices to read a back button from
        {
            Step("bind-back", () => App.Push(new BindPage("Save a screenshot", keys: false, _ => { })), wait: 1.2, top: typeof(BindPage));
            Step("bind-back-done", () =>
            {
                var page = (BindPage)App.TopOrNull!;
                page.RawForTest(Pocket.Core.Binds.PadCodes["l4"], true);
                page.RawForTest(Pocket.Core.Binds.PadCodes["l4"], false);
            }, wait: 2.0, tab: "Settings");  // the page only closes when the bind was accepted
        }
        Step("bind-keys", () => App.Push(new BindPage("Save a clip", keys: true, _ => { })), wait: 1.2, top: typeof(BindPage));
        Step("bind-keys-done", () =>
        {
            Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.Ctrl, PhysicalKeycode = Godot.Key.Ctrl, Pressed = true });
            Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.F9, PhysicalKeycode = Godot.Key.F9, CtrlPressed = true, Pressed = true });
            Input.FlushBufferedEvents();
            Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.F9, PhysicalKeycode = Godot.Key.F9, CtrlPressed = true, Pressed = false });
            Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.Ctrl, PhysicalKeycode = Godot.Key.Ctrl, Pressed = false });
            Input.FlushBufferedEvents();
        }, wait: 2.0, tab: "Settings");
        Step("bin", () => App.Push(new BinScreen()), wait: 1.2, top: typeof(BinScreen));
        Step("bin-item", () => Tap(JoyButton.A), wait: 1.0, top: typeof(ChoicePage));
        Step("bin-restore", () => Tap(JoyButton.A), wait: 1.5, top: typeof(BinScreen));
        Step("bin-closed", () =>
        {
            BackTo<SettingsScreen>();
            if (App.Library.Clips.Count() != _clipsBefore + 1)
            {
                throw new InvalidOperationException($"the bin gave back {App.Library.Clips.Count() - _clipsBefore - 1 + 1} clips, expected 1");
            }
        }, wait: 1.0, tab: "Settings");
        // Send to a device: the run script has a stand-in LocalSend receiver listening.
        Step("send", () => App.Push(new SendPage([App.Library.Clips.First()])), wait: 2.5, top: typeof(SendPage));
        Step("send-go", () => Tap(JoyButton.A), wait: 3.0);
        Step("send-closed", () => BackTo<SettingsScreen>(), wait: 0.8);
        if (!DesktopApp.Used)
        {
            Step("setup", () => App.Push(new SetupPage()), wait: 1.2, top: typeof(SetupPage));
            Step("setup-closed", () => Tap(JoyButton.B), wait: 0.8, tab: "Settings");
        }
        Step("changelog", () => App.ShowChangelog(), wait: 1.2, top: typeof(ChangelogPage));
        Step("changelog-closed", () => Tap(JoyButton.B), wait: 0.8, tab: "Settings");
        Step("folders", () => App.Push(new FolderPage("Export folder", App.Paths.Home, _ => { })), wait: 1.2, top: typeof(FolderPage));
        Step("folders-closed", () => Tap(JoyButton.B), wait: 0.8, tab: "Settings");

        // Export everything to a folder: the copies must be there afterwards.
        Step("export", () =>
        {
            var dir = Path.Combine(App.Paths.Home, "Exported");
            App.Settings.Save(App.Settings.Current with { ExportDir = dir });
            App.Transfers.Export(all: true, quiet: false);
        }, wait: 4.0);
        Step("export-done", () =>
        {
            var dir = Path.Combine(App.Paths.Home, "Exported");
            var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length : 0;
            var want = App.Library.Clips.Count() + App.Library.Screenshots.Count();
            if (files != want)
            {
                throw new InvalidOperationException($"export copied {files} files, expected {want}");
            }
            BackTo<SettingsScreen>();
        }, wait: 1.0, tab: "Settings");

        // Out of focus (a game in front): the gallery goes to sleep; back in front it wakes.
        Step("asleep", () => App.Notification((int)NotificationApplicationFocusOut), wait: 1.0);
        Step("awake", () => App.Notification((int)NotificationApplicationFocusIn), wait: 1.0);

        // Light theme and Swedish, on the clip grid.
        Step("light", () =>
        {
            App.Settings.Save(App.Settings.Current with { Theme = "light" });
            App.ApplyLook();
            Tap(JoyButton.LeftShoulder, 2);
        }, wait: 2.5, tab: "Clips");
        Step("light-settings", () => Tap(JoyButton.LeftShoulder), wait: 1.5, tab: "Settings");
        Step("swedish", () =>
        {
            App.Settings.Save(App.Settings.Current with { Theme = "dark", Language = "sv" });
            Loc.Apply("sv");
            App.ApplyLook();
        }, wait: 2.0, tab: "Settings");
        Step("swedish-clips", () => Tap(JoyButton.RightShoulder), wait: 2.5, tab: "Clips");
        Step("swedish-menu", () => Tap(JoyButton.Y), wait: 1.0, top: typeof(ChoicePage));

        // Together with desktop Savefile (SMOKE_DESKTOP): it is switched on from here, records, and what it saves shows up.
        if (OS.GetEnvironment("SMOKE_DESKTOP").Length > 0)
        {
            Step("desktop-on", () =>
            {
                BackTo<GalleryScreen>();
                _clipsBefore = App.Library.Clips.Count();
                App.Settings.Save(App.Settings.Current with { Language = "en", Clipping = true, ClipSeconds = 15, Height = 720, Fps = 30 });
                Loc.Apply("en");
                App.ApplyLook();
            }, wait: 18.0, tab: "Clips");
            Step("desktop-clip", () =>
            {
                if (App.Service.Status is not { State: "recording" } s)
                {
                    throw new InvalidOperationException($"Savefile isn't recording: {App.Service.Desktop}, {App.Service.Status}");
                }
                _ = App.Service.Command("clip");
            }, wait: 10.0, tab: "Clips");
            Step("desktop-clip-there", () =>
            {
                var made = App.Library.Clips.Count() - _clipsBefore;
                if (made != 1)
                {
                    throw new InvalidOperationException($"Savefile's clip: {made} new ones in the gallery, expected 1");
                }
                _clipsBefore = App.Library.Screenshots.Count();
                if (OperatingSystem.IsWindows())
                {
                    _ = App.Service.Command("screenshot");
                }
            }, wait: 5.0, tab: "Clips");
            Step("desktop-shot-there", () =>
            {
                if (OperatingSystem.IsWindows() && App.Library.Screenshots.Count() - _clipsBefore != 1)
                {
                    throw new InvalidOperationException("Savefile's screenshot isn't in the gallery");
                }
                Tap(JoyButton.LeftShoulder);
            }, wait: 2.0, tab: "Settings");
        }
    }

    private int _clipsBefore;

    private static void BackTo<T>() where T : Screens.Screen
    {
        for (var i = 0; i < 8 && App.Top is not T; i++)
        {
            App.Pop();
        }
    }

    private void Step(string name, Action act, double wait = 1.0, string? expect = null, string? tab = null, Type? top = null)
    {
        // SMOKE_ONLY=trim runs just the steps whose names start with it (quick visual checks).
        if (Only == null || name.StartsWith(Only, StringComparison.Ordinal))
        {
            _steps.Enqueue((name, act, wait, expect, tab, top));
        }
    }

    private static void Joy(JoyButton b, bool pressed) =>
        Input.ParseInputEvent(new InputEventJoypadButton { Device = 0, ButtonIndex = b, Pressed = pressed });

    private static void Tap(JoyButton b, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            Joy(b, true);
            Joy(b, false);
            Input.FlushBufferedEvents();
        }
    }

    private static void Trigger(JoyAxis axis)
    {
        Input.ParseInputEvent(new InputEventJoypadMotion { Device = 0, Axis = axis, AxisValue = 1f });
        Input.FlushBufferedEvents();
        Input.ParseInputEvent(new InputEventJoypadMotion { Device = 0, Axis = axis, AxisValue = 0f });
        Input.FlushBufferedEvents();
    }

    private static void Stick(float x, float y)
    {
        Input.ParseInputEvent(new InputEventJoypadMotion { Device = 0, Axis = JoyAxis.LeftX, AxisValue = x });
        Input.ParseInputEvent(new InputEventJoypadMotion { Device = 0, Axis = JoyAxis.LeftY, AxisValue = y });
    }

    private (string What, Func<bool> Done, ulong Since, double Seconds)? _until;

    /// <summary>Holds the next step until something slow is done, at most <paramref name="seconds"/>.</summary>
    private void WaitFor(string what, Func<bool> done, double seconds) => _until = (what, done, Time.GetTicksMsec(), seconds);

    public override void _Process(double delta)
    {
        _wait -= delta;
        if (_until is { } u)
        {
            var took = (Time.GetTicksMsec() - u.Since) / 1000.0;
            var done = u.Done();
            if (done || took > u.Seconds)
            {
                GD.Print($"smoke: {u.What}: {(done ? "there" : "NOT there")} after {took:0.0} s");
                _until = null;
            }
            else
            {
                return;
            }
        }
        if (_wait > 0)
        {
            return;
        }
        if (_steps.Count == 0)
        {
            GD.Print($"smoke: done, {_shot} screenshots, {_failures} failures");
            GetTree().Quit(_failures == 0 ? 0 : 1);
            SetProcess(false);
            return;
        }
        var (name, act, wait, expect, tab, top) = _steps.Dequeue();
        try
        {
            act();
        }
        catch (Exception e)
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: {e}");
        }
        // Give layout and focus a few frames to settle, then capture.
        _wait = wait;
        GetTree().CreateTimer(wait - 0.15).Timeout += () => Capture(name, expect, tab, top);
    }

    private void Capture(string name, string? expect, string? tab, Type? top)
    {
        if (tab != null && App.CurrentTab != tab)
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: expected the {tab} tab, got {App.CurrentTab}");
        }
        if (top != null && App.TopOrNull?.GetType() != top)
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: expected {top.Name} on top, got {App.TopOrNull?.GetType().Name ?? "nothing"}");
        }
        var focus = GetViewport().GuiGetFocusOwner();
        var text = focus is Button { Text: { Length: > 0 } t } ? t : focus?.TooltipText ?? "";
        if (expect != null && !text.Contains(expect))
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: expected focus on '{expect}', got '{text.Split('\n')[0]}'");
        }
        GD.Print($"smoke: {name}: top={App.TopOrNull?.GetType().Name} focus={(focus == null ? "none" : focus.GetType().Name + " '" + text.Split('\n')[0] + "'")}");
        var img = GetViewport().GetTexture().GetImage();
        img?.SavePng(Path.Combine(_outDir, $"{++_shot:00}-{name}.png"));
    }
}

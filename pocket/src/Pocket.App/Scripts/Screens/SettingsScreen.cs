using Godot;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>
/// Settings: sections on the left, the section's rows on the right. Every change applies at once
/// (the clipping service picks it up within a moment); there is no Save button.
/// </summary>
public partial class SettingsScreen : Screen
{
    private static readonly string[] Panes = ["Clipping", "Buttons", "Sound", "Storage", "Backup", "Look and feel", "Updates", "About"];

    private static string _pane = "Clipping";
    private readonly List<Control> _tabs = new();
    private readonly List<Control> _rows = new();
    private VBoxContainer? _body;
    private ListRow? _statusRow;
    private ListRow? _transferRow;

    /// <summary>Open on this section ("updates", "buttons"…), for links from elsewhere and screenshots.</summary>
    public string? StartIn { get; init; }

    private static PocketSettings S => Main.Instance.Settings.Current;

    private void Set(Func<PocketSettings, PocketSettings> change) => App.Settings.Save(change(S));

    protected override void Build()
    {
        if (StartIn != null && Panes.FirstOrDefault(p => p.StartsWith(StartIn, StringComparison.OrdinalIgnoreCase)) is { } start)
        {
            _pane = start;
        }
        _tabs.Clear();
        _rows.Clear();
        _statusRow = null;
        _transferRow = null;
        var split = new HBoxContainer();
        split.AddThemeConstantOverride("separation", 22);
        AddChild(split);

        var side = new VBoxContainer { CustomMinimumSize = new Vector2(250, 0) };
        side.AddThemeConstantOverride("separation", 6);
        split.AddChild(side);
        foreach (var name in Panes)
        {
            var n = name;
            var b = new ActionButton(name, () => FocusRows()) { TooltipText = "" };
            b.SetMeta(Main.NoHelp, true);
            b.FocusEntered += () =>
            {
                if (_pane != n)
                {
                    _pane = n;
                    Callable.From(ShowPane).CallDeferred();
                }
                Mark();
            };
            side.AddChild(b);
            _tabs.Add(b);
            b.FocusEntered += () => _focusRow = -1;
        }
        if (S.Mochi)
        {
            side.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });
            side.AddChild(new Mochi(84) { SizeFlagsHorizontal = SizeFlags.ShrinkCenter, Mood = MochiMood.Curious });
        }

        _body = Column(8);
        split.AddChild(Faded(Scroller(_body)));
        ShowPane();
    }

    private void Mark()
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            ((Button)_tabs[i]).AddThemeColorOverride("font_color", Panes[i] == _pane ? UiTheme.AccentText : UiTheme.Text);
        }
    }

    private void FocusRows() => _rows.FirstOrDefault()?.GrabFocus();

    public override void FocusDefault() => _tabs.ElementAtOrDefault(Math.Max(0, Array.IndexOf(Panes, _pane)))?.GrabFocus();

    public override bool OnBack()
    {
        // B from a row goes back to the section list first.
        if (GetViewport().GuiGetFocusOwner() is { } f && _rows.Contains(f))
        {
            FocusDefault();
            return true;
        }
        return false;
    }

    public override void _EnterTree()
    {
        App.Service.Changed += OnService;
        App.Transfers.Changed += OnTransfer;
    }

    public override void _ExitTree()
    {
        App.Service.Changed -= OnService;
        App.Transfers.Changed -= OnTransfer;
    }

    private void OnService()
    {
        if (_statusRow != null && IsInstanceValid(_statusRow) && _pane == "Clipping")
        {
            var (text, color) = App.Service.Summary();
            _statusRow.SetStatus(Loc.T(text), color);
            // Other rows come and go with Savefile (Windows).
            if (DesktopApp.Used && App.Service.Desktop != _shownFor)
            {
                ShowPaneSoon();
            }
        }
    }

    private void OnTransfer()
    {
        if (_transferRow != null && IsInstanceValid(_transferRow))
        {
            _transferRow.SetStatus(App.Transfers.Busy ? Loc.T("Working…") : "", UiTheme.AccentText);
            _transferRow.TooltipText = App.Transfers.Status;
        }
        if (GetViewport()?.GuiGetFocusOwner() == _transferRow)
        {
            App.UpdateChrome();
        }
    }

    private void ShowPane()
    {
        if (_body == null || !IsInstanceValid(_body))
        {
            return;
        }
        var hadRowFocus = GetViewport()?.GuiGetFocusOwner() is { } f && _rows.Contains(f);
        var index = hadRowFocus ? _rows.IndexOf(GetViewport()!.GuiGetFocusOwner()) : -1;
        foreach (var c in _body.GetChildren())
        {
            _body.RemoveChild(c);
            c.QueueFree();
        }
        _rows.Clear();
        _statusRow = null;
        _transferRow = null;
        switch (_pane)
        {
            case "Buttons":
                Buttons();
                break;
            case "Sound":
                Sound();
                break;
            case "Storage":
                Storage();
                break;
            case "Backup":
                Backup();
                break;
            case "Look and feel":
                Look();
                break;
            case "Updates":
                Updates();
                break;
            case "About":
                About();
                break;
            default:
                Clipping();
                break;
        }
        var tab = _tabs[Math.Max(0, Array.IndexOf(Panes, _pane))];
        Focus.Column(_rows, left: tab);
        Focus.Column(_tabs, right: _rows.FirstOrDefault());
        Mark();
        if (hadRowFocus && _rows.Count > 0)
        {
            _rows[Math.Clamp(index, 0, _rows.Count - 1)].GrabFocus();
        }
        if (Anim.Enabled && _body.IsInsideTree())
        {
            _body.Modulate = new Color(1, 1, 1, 0.2f);
            CreateTween().TweenProperty(_body, "modulate:a", 1f, Anim.Normal);
        }
    }

    // ---- row builders ----

    private void Head(string text, string? blurb = null)
    {
        _body!.AddChild(UiTheme.Heading(text, 28));
        if (blurb != null)
        {
            _body.AddChild(UiTheme.Label(blurb, UiTheme.SmallSize + 1, UiTheme.Dim, wrap: true));
        }
        _body.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });
    }

    private void Sub(string text) => _body!.AddChild(Section(text));

    private void Note(string text, Color? color = null) => _body!.AddChild(UiTheme.Label(text, UiTheme.SmallSize + 1, color ?? UiTheme.Dim, wrap: true));

    private T Row<T>(T row) where T : Control
    {
        _body!.AddChild(row);
        var index = _rows.Count;
        _rows.Add(row);
        row.FocusEntered += () => _focusRow = index;
        return row;
    }

    // Which row has focus, kept by hand: a change of theme or language rebuilds the whole app, and by the
    // time this page is rebuilt the row that was focused is already gone.
    private int _focusRow = -1;

    protected override string? FocusKey() => _focusRow >= 0 ? "row:" + _focusRow : null;

    protected override bool RestoreFocusKey(string key)
    {
        var index = int.Parse(key[4..]);
        if (_rows.Count == 0)
        {
            return false;
        }
        _rows[Math.Clamp(index, 0, _rows.Count - 1)].GrabFocus();
        return true;
    }

    private void Switch(string caption, bool value, Func<PocketSettings, bool, PocketSettings> change, string help = "", Action? after = null) =>
        Row(Toggle.Create(caption, value, v =>
        {
            Set(s => change(s, v));
            after?.Invoke();
        }, help));

    private void Pick(string caption, (string Value, string Label)[] options, string current, Func<PocketSettings, string, PocketSettings> change, string help = "", Action? after = null)
    {
        var s = new Stepper(caption, options, current, help) { Wrap = false };
        s.Changed += v =>
        {
            Set(x => change(x, v));
            after?.Invoke();
        };
        Row(s);
    }

    private ListRow Link(string title, string detail, Action press, string help = "", string? status = null, Color? color = null) =>
        Row(new ListRow(title, detail, status, color ?? UiTheme.AccentText, onPress: press, help: help));

    private void Do(string text, Action press, string help = "") => Row(new ActionButton(text, press, help));

    // ---- sections ----

    private void Clipping()
    {
        if (DesktopApp.Used)
        {
            ClippingDesktop();
            return;
        }
        Head("Clipping", "Savefile Pocket quietly remembers the last moments of your game. Press your clip button and they become a clip.");
        var svc = App.Service;
        var (text, color) = svc.Summary();
        var st = svc.Status;
        var detail = st == null
            ? ServiceLink.Cli(App.Updater) == null ? "This is a development build: start the service by hand." : "The clipping service isn't running. Press to start it."
            : st.Error.Length > 0 ? Loc.T(st.Error) + (st.Detail.Length > 0 && st.Detail != st.Error ? "\n" + (st.Detail.Length > 240 ? "…" + st.Detail[^240..] : st.Detail) : "")
            : st.State == "recording" && st.Detail.Length > 0 ? Loc.T(st.Detail)
            : st.State == "recording" ? Loc.F("Controllers seen: {0}. Keyboards seen: {1}.", st.Pads, st.Keyboards) + (st.Game.Length > 0 ? "  " + Loc.T("Playing:") + " " + st.Game : "")
            : st.Detail;
        _statusRow = Link("Status", detail, () =>
        {
            if (st?.State == "setup" || st is { KeyboardsBlocked: true })
            {
                App.Push(new SetupPage());
            }
            else if (st == null && ServiceLink.Cli(App.Updater) != null)
            {
                App.Service.EnsureRunning(App.Updater);
                App.Service.RestartAfterUpdate();
                App.Toast("Starting the clipping service…");
                GetTree().CreateTimer(2.5).Timeout += () => App.Service.Poke();
            }
            else
            {
                App.Service.Poke();
            }
        }, "How the clipping service is doing right now.", Loc.T(text), color);
        var (needRecorder, needKeys) = Setup.Missing(App.Paths);
        if ((needRecorder || needKeys) && ServiceLink.Cli(App.Updater) != null)
        {
            Link("Finish setup", needRecorder ? "One step with your password, so clipping works in Game Mode." : "One step with your password, so keyboard shortcuts work.",
                () => App.Push(new SetupPage()), "Explains what it does before it asks.", Loc.T("Needed"), UiTheme.Warn);
        }
        Switch("Clip my games", S.Clipping, (s, v) => s with { Clipping = v }, "Off: nothing is recorded and the clip button does nothing. Screenshots still work.");
        Pick("Clip length", [("15", "15 seconds"), ("30", "30 seconds"), ("60", "1 minute"), ("120", "2 minutes"), ("180", "3 minutes"), ("300", "5 minutes")],
            S.ClipSeconds.ToString(), (s, v) => s with { ClipSeconds = int.Parse(v) }, "How far back a clip reaches. Longer uses more memory while you play.", ShowPaneSoon);
        Pick("Quality", [("low", "Low"), ("medium", "Medium"), ("high", "High"), ("ultra", "Very high")], S.Quality, (s, v) => s with { Quality = v },
            "Higher looks better and makes bigger files.", ShowPaneSoon);
        Pick("Frames per second", [("30", "30"), ("60", "60")], S.Fps.ToString(), (s, v) => s with { Fps = int.Parse(v) }, "60 is smooth. 30 halves the file size and is gentler on the battery.", ShowPaneSoon);
        Pick("Picture size", [("0", "Same as the screen"), ("720", "720p"), ("1080", "1080p")], S.Height.ToString(), (s, v) => s with { Height = int.Parse(v) },
            "Smaller than the screen saves space. Bigger than the screen gains nothing.", ShowPaneSoon);
        Pick("Video format", [("h264", "H.264"), ("hevc", "HEVC"), ("av1", "AV1")], S.Codec, (s, v) => s with { Codec = v },
            "H.264 plays everywhere. HEVC and AV1 make smaller files, if this device's chip can encode them.");
        Switch("Only while a game is running", S.OnlyInGames, (s, v) => s with { OnlyInGames = v }, "Pauses the recorder on the Steam menus, which saves a little battery.");
        Switch("Lighter on battery", S.BatterySaver, (s, v) => s with { BatterySaver = v },
            "On battery, clips are recorded at 30 frames a second and one step lower quality. Plugging in or unplugging restarts the recorder, which empties what it had ready.");
        var screen = Recorder.ScreenSize();
        var mb = Recorder.BufferMegabytes(S, screen);
        var kbps = Recorder.BitrateKbps(S.Quality, screen.Width, S.Height > 0 ? S.Height : screen.Height, S.Fps);
        Note(Loc.F("With these choices a clip is about {0}, and the recorder keeps about {1} MB in memory while you play.", Fmt.Size((long)kbps * 1000 / 8 * S.ClipSeconds), mb));
        Sub("Try it");
        Do("Save a test clip now", () => Try("clip"), "Saves what was just on screen, as the clip button would.");
        Do("Take a test screenshot", () => Try("screenshot"));
    }

    private bool _refresh;

    /// <summary>Rebuilds the section after the current input is done (a value changed that other rows describe).</summary>
    private void ShowPaneSoon()
    {
        if (_refresh)
        {
            return;
        }
        _refresh = true;
        GetTree().CreateTimer(0.6).Timeout += () =>
        {
            _refresh = false;
            if (IsInstanceValid(this) && IsInsideTree() && GetViewport().GuiGetFocusOwner() is not Stepper)
            {
                ShowPane();
            }
        };
    }

    private async void Try(string cmd)
    {
        var status = await App.Service.Command(cmd);
        if (!IsInstanceValid(this))
        {
            return;
        }
        if (status == null)
        {
            App.Error("The clipping service didn't answer.");
        }
        else if (status.Result.Length > 0 && status.Result != "ok")
        {
            App.Error(status.Result);
        }
        else
        {
            App.Success(cmd == "clip" ? "Saved a clip. It's in your gallery." : "Screenshot taken. It's in your gallery.");
            App.Rescan();
        }
    }

    private void Buttons()
    {
        Head("Buttons", "What you press in a game to save a clip or take a screenshot. Each has a controller combo and a keyboard shortcut; both work at the same time.");
        Sub("Save a clip");
        Link("Controller", "Hold these buttons together in a game.", () => App.Push(new BindPage("Clip: controller buttons", false, c => Set(s => s with { ClipPad = c }))),
            status: S.ClipPad.Count > 0 ? MochiTalk.PadCombo(S.ClipPad) : Loc.T("Not set"));
        Link("Keyboard", "For keyboards, and for back buttons you map to keys.", () => App.Push(new BindPage("Clip: keyboard shortcut", true, c => Set(s => s with { ClipKeys = string.Join('+', c) }))),
            status: S.ClipKeys.Length > 0 ? Binds.ShowKeys(S.ClipKeys) : Loc.T("Not set"));
        Sub("Take a screenshot");
        Link("Controller", "Hold these buttons together in a game.", () => App.Push(new BindPage("Screenshot: controller buttons", false, c => Set(s => s with { ShotPad = c }))),
            status: S.ShotPad.Count > 0 ? MochiTalk.PadCombo(S.ShotPad) : Loc.T("Not set"));
        Link("Keyboard", "For keyboards, and for back buttons you map to keys.", () => App.Push(new BindPage("Screenshot: keyboard shortcut", true, c => Set(s => s with { ShotKeys = string.Join('+', c) }))),
            status: S.ShotKeys.Length > 0 ? Binds.ShowKeys(S.ShotKeys) : Loc.T("Not set"));
        Do("Back to the usual buttons", () =>
        {
            var d = new PocketSettings();
            Set(s => s with { ClipPad = d.ClipPad, ClipKeys = d.ClipKeys, ShotPad = d.ShotPad, ShotKeys = d.ShotKeys });
            ShowPane();
        });
        var st = App.Service.Status;
        if (DesktopApp.Used && st == null)
        {
            Note("These work once Savefile is running: it is the one listening while you play.", UiTheme.Warn);
        }
        if (st is { KeyboardsBlocked: true })
        {
            Link("Keyboard shortcuts need one step", "Game Mode hides the keyboard from apps until you allow it once.", () => App.Push(new SetupPage()), status: Loc.T("Needed"), color: UiTheme.Warn);
        }
        if (DesktopApp.Used)
        {
            if (st is { RefusedKeys.Count: > 0 })
            {
                Note(Loc.F("Another program already uses {0}, so it does nothing here. Pick a different shortcut.", string.Join(", ", st.RefusedKeys.Select(Binds.ShowKeys))), UiTheme.Warn);
            }
            Note("Controller buttons work with Xbox controllers and the built-in controls of Windows handhelds. Windows doesn't pass on back buttons (M1, M2 and the like): give them a key such as F13 in Armoury Crate, Legion Space or your controller's own app, and pick that key here under Keyboard.");
        }
        else
        Note("Back buttons and paddles (L4, R4, M1, M2 and the like) can be picked right here, on their own or in a combo. They work even when they are set to nothing in Steam.");
        Sub("When a clip is saved");
        Switch("Rumble", S.SaveRumble, (s, v) => s with { SaveRumble = v }, "A short rumble on the controller: two for a clip, one for a screenshot, three if it failed.");
        Switch("Play a sound", S.SaveSound, (s, v) => s with { SaveSound = v }, "A short jingle so you know it worked, without leaving the game.");
        Pick("Which sound", [("crystal", "Crystal"), ("powerup", "Power-up"), ("checkpoint", "Checkpoint"), ("fanfare", "Fanfare"), ("quest", "Quest"), ("loot", "Loot"), ("coins", "Coins")],
            S.SaveSoundStyle, (s, v) => s with { SaveSoundStyle = v }, "Press A to hear the next one.", () => SaveSound.Play(S.SaveSoundStyle, S.SaveSoundVolume));
        if (!DesktopApp.Used)
        Pick("How loud", [("12", "Quiet"), ("30", "Medium"), ("60", "Loud"), ("100", "Full")], Nearest(S.SaveSoundVolume, 12, 30, 60, 100), (s, v) => s with { SaveSoundVolume = int.Parse(v) },
            "On top of the system volume. Applies to the screenshot sound too.", () => SaveSound.Play(S.SaveSoundStyle, S.SaveSoundVolume));
    }

    private void Sound()
    {
        Head("Sound", "What's heard in your clips.");
        Switch("Game sound", S.GameSound, (s, v) => s with { GameSound = v }, "Everything the device plays: the game, voice chat, music.");
        Switch("Microphone", S.Microphone, (s, v) => s with { Microphone = v }, DesktopApp.Used ? "Your own voice. Which microphone it is can be changed in Savefile." : "Your own voice, from the microphone the system uses.");
        Switch("Keep them on separate tracks", S.SeparateTracks, (s, v) => s with { SeparateTracks = v },
            "Game sound and microphone as two tracks in the file, for editing on a computer later. Most players only play the first track.");
        if (!DesktopApp.Used)  // Savefile keeps its own sounds out of the recording
        {
            Note("The save sound may be heard at the very end of a clip, since it plays on the same speakers.");
        }
        Sub("This app");
        Pick("Menu sounds", [("0", "Off"), ("20", "Quiet"), ("40", "Medium"), ("70", "Loud"), ("100", "Full")], Nearest(S.SoundVolume, 0, 20, 40, 70, 100), (s, v) => s with { SoundVolume = int.Parse(v) },
            "The little sounds of the menus, and Mochi's voice.", () => App.ApplyFeedback(S.SoundVolume, S.Haptics));
        Switch("Rumble", S.Haptics, (s, v) => s with { Haptics = v }, "A light rumble as you move through the menus.", () => App.ApplyFeedback(S.SoundVolume, S.Haptics));
    }

    private static string Nearest(int value, params int[] steps) => steps.MinBy(s => Math.Abs(s - value)).ToString();

    private void Storage()
    {
        Head("Storage", "Where clips and screenshots are kept, and getting them off this device.");
        long clipBytes = 0, shotBytes = 0;
        var (clips, shots) = (0, 0);
        foreach (var i in App.Library.All)
        {
            if (i.Kind == ClipKind.Clip)
            {
                clips++;
                clipBytes += i.Size;
            }
            else
            {
                shots++;
                shotBytes += i.Size;
            }
        }
        var free = "";
        try
        {
            var dir = App.Settings.ClipsDir;
            while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is { Length: > 0 } up)
            {
                dir = up;
            }
            free = "  " + Loc.F("Free space there: {0}.", Fmt.Size(new DriveInfo(dir).AvailableFreeSpace));
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
        }
        Note(Loc.F("{0} clips ({1}) and {2} screenshots ({3}).", clips, Fmt.Size(clipBytes), shots, Fmt.Size(shotBytes)) + free);
        if (DesktopApp.Used && S.DesktopExe.Length > 0)
        {
            Link("Clips folder", Fmt.Folder(App.Settings.ClipsDir), OpenSavefile, "This is Savefile's clips folder. Change it in Savefile, under Settings, Clipping.", status: Loc.T("Set in Savefile"), color: UiTheme.Dim);
        }
        else
        Link("Clips folder", Fmt.Folder(App.Settings.ClipsDir), () => App.Push(new FolderPage("Where should clips go?", App.Settings.ClipsDir, d =>
        {
            Set(s => s with { ClipsDir = d });
            App.Rescan();
            ShowPane();
        })), "New clips are saved here, in a folder per game. Clips already saved stay where they are.");
        Link("Screenshots folder", Fmt.Folder(App.Settings.ShotsDir), () => App.Push(new FolderPage("Where should screenshots go?", App.Settings.ShotsDir, d =>
        {
            Set(s => s with { ShotsDir = d });
            App.Rescan();
            ShowPane();
        })));
        var binCount = App.Bin.Items().Count;
        Link("Bin", "Deleted clips and screenshots wait here before they're gone.", () => App.Push(new BinScreen()), status: binCount > 0 ? binCount.ToString() : Loc.T("Empty"), color: UiTheme.Dim);
        Pick("Keep deleted items for", [("1", "1 hour"), ("24", "24 hours"), ("72", "3 days"), ("168", "7 days"), ("0", "Until I empty the bin")], S.BinHours.ToString(),
            (s, v) => s with { BinHours = int.Parse(v) });
        Sub("Sharing");
        Switch("I have Discord Nitro", S.DiscordNitro, (s, v) => s with { DiscordNitro = v }, "A clip's menu can make a small copy for Discord: under 10 MB, or under 50 MB with Nitro.");
        if (DesktopApp.Used && S.DesktopExe.Length > 0)
        {
            Sub("Keep it tidy");
            Note("Savefile has limits for how much room clips may take and how long they stay (Settings, Clipping, Storage). Favourites you mark here are kept there too.");
        }
        else
        {
        Sub("Keep it tidy");
        Pick("Clips may take up", [("0", "No limit"), ("5", "5 GB"), ("10", "10 GB"), ("20", "20 GB"), ("50", "50 GB"), ("100", "100 GB")], Nearest(S.StorageLimitGb, 0, 5, 10, 20, 50, 100),
            (s, v) => s with { StorageLimitGb = int.Parse(v) }, "Past this, the oldest clips move to the bin when you open the gallery. Favourites always stay.");
        Pick("Keep clips for", [("0", "For ever"), ("30", "30 days"), ("90", "90 days"), ("180", "6 months"), ("365", "1 year")], Nearest(S.StorageMaxDays, 0, 30, 90, 180, 365),
            (s, v) => s with { StorageMaxDays = int.Parse(v) }, "Older clips move to the bin when you open the gallery. Favourites always stay.");
        }
        Sub("Export");
        Note("Copies everything to a folder you choose, for example on an SD card or a shared drive, sorted by game. It only runs while this gallery is open, and waits while a game is on screen.");
        Link("Export folder", S.ExportDir.Length > 0 ? Fmt.Folder(S.ExportDir) : Loc.T("Not chosen yet"), () => App.Push(new FolderPage("Export to which folder?", S.ExportDir.Length > 0 ? S.ExportDir : App.Paths.Home, d =>
        {
            Set(s => s with { ExportDir = d });
            App.Library.ClearExported();
            ShowPane();
        })));
        Switch("Export new items when the gallery opens", S.ExportOnOpen, (s, v) => s with { ExportOnOpen = v }, "Each time you open Savefile Pocket, what's new since last time is copied over.");
        _transferRow = Link("Export everything now", App.Transfers.Status.Length > 0 ? App.Transfers.Status : "Copies what isn't in the export folder yet.", () =>
        {
            if (App.Transfers.Busy)
            {
                App.Transfers.Cancel();
            }
            else
            {
                App.Transfers.Export(all: true);
            }
        }, status: App.Transfers.Busy ? Loc.T("Working…") : "");
        Sub("Send to a device");
        Switch("Send with LocalSend", S.LocalSend, (s, v) => s with { LocalSend = v },
            "Adds \"Send to a device\" to the menu of a clip or screenshot. It goes straight to a phone or computer on the same Wi-Fi that has the free LocalSend app open. Nothing runs until you open that menu.");
    }

    private void Backup()
    {
        Head("Backup", "Keeps a copy of your clips and screenshots on your own server, over SFTP (the file part of SSH). Nothing goes anywhere else.");
        Note("The backup only runs while this gallery is open, and waits while a game is on screen. It never deletes anything on the server.");
        Switch("Back up when the gallery opens", S.Backup, (s, v) => s with { Backup = v }, "Each time you open Savefile Pocket, what's new is uploaded.");
        void Text(string title, string value, string ask, Func<PocketSettings, string, PocketSettings> change, string help = "", bool secret = false) =>
            Link(title, help, () => App.Push(new TextEntryPage(ask, secret ? "" : value, v =>
            {
                Set(s => change(s, v.Trim()));
                ShowPane();
            }, help, secret)), status: value.Length > 0 ? (secret ? "••••••" : value) : Loc.T("Not set"), color: value.Length > 0 ? UiTheme.AccentText : UiTheme.Dim);
        Text("Server address", S.BackupHost, "Server address", (s, v) => s with { BackupHost = v, BackupHostKey = v == s.BackupHost ? s.BackupHostKey : "" }, "A name or an IP address, for example 192.168.1.20.");
        Text("Port", S.BackupPort.ToString(), "Port", (s, v) => s with { BackupPort = int.TryParse(v, out var p) && p is > 0 and < 65536 ? p : 22 }, "22 unless you changed it on the server.");
        Text("User name", S.BackupUser, "User name", (s, v) => s with { BackupUser = v });
        var secret = App.Transfers.Secret;
        Link("Password", App.Transfers.KeyFile != null ? "Optional: an SSH key was found in ~/.ssh and is tried first." : "Kept in a file only you can read on this device.",
            () => App.Push(new TextEntryPage("Password", "", v =>
            {
                App.Guard(() => App.Transfers.Secret = v);
                ShowPane();
            }, "The password of that user on the server. Leave empty to remove it.", secret: true)), status: secret.Length > 0 ? "••••••" : Loc.T("Not set"), color: secret.Length > 0 ? UiTheme.AccentText : UiTheme.Dim);
        Text("Folder on the server", S.BackupFolder, "Folder on the server", (s, v) => s with { BackupFolder = v }, "Created if it isn't there. Relative to the user's home folder unless it starts with /.");
        Do("Test the connection", async () =>
        {
            App.Toast("Connecting…");
            var problem = await App.Transfers.Test();
            if (!IsInstanceValid(this))
            {
                return;
            }
            if (problem == null)
            {
                App.Success("Connected, and the folder can be written to.");
                ShowPane();
            }
            else
            {
                App.Error(problem);
            }
        });
        _transferRow = Link("Back up now", App.Transfers.Status.Length > 0 ? App.Transfers.Status : "Uploads what the server doesn't have yet.", () =>
        {
            if (App.Transfers.Busy)
            {
                App.Transfers.Cancel();
            }
            else
            {
                App.Transfers.Backup();
            }
        }, status: App.Transfers.Busy ? Loc.T("Working…") : "");
        if (S.BackupHostKey.Length > 0)
        {
            Link("Forget the server's key", S.BackupHostKey, () =>
            {
                Set(s => s with { BackupHostKey = "" });
                ShowPane();
            }, "Savefile Pocket remembers the server's fingerprint from the first connection and refuses a different one. Forget it after reinstalling the server.");
        }
    }

    private void Look()
    {
        Head("Look and feel");
        Pick("Theme", [("dark", "Dark"), ("light", "Light"), ("system", "Same as the system")], S.Theme is "dark" or "light" ? S.Theme : "system", (s, v) => s with { Theme = v }, "", App.ApplyLook);
        Pick("Language", Loc.Choices, S.Language, (s, v) => s with { Language = v }, "", App.ApplyLook);
        Pick("Button labels", [("auto", "Automatic"), ("xbox", "Xbox"), ("playstation", "PlayStation"), ("nintendo", "Nintendo"), ("deck", "Steam Deck")], S.GlyphStyle,
            (s, v) => s with { GlyphStyle = v }, "Which controller's buttons the hints show.", () => Pad.GlyphStyle = S.GlyphStyle);
        if (Platform.IsWindows)
        {
            Pick("Fill the screen", [("auto", "Automatic"), ("on", "On"), ("off", "Off")], S.FullScreen, (s, v) => s with { FullScreen = v },
                "Automatic: on handhelds and in Steam's Big Picture.", App.ApplyFullScreenChoice);
        }
        Sub("Mochi");
        Switch("Mochi", S.Mochi, (s, v) => s with { Mochi = v }, "The little mascot in the gallery.", App.ApplyLook);
        Switch("Mochi talks", S.MochiTalks, (s, v) => s with { MochiTalks = v }, "Speech bubbles about your clips. Off: Mochi stays quiet unless you press A on them.");
        Sub("Motion");
        Switch("Live previews", S.Previews, (s, v) => s with { Previews = v }, "The focused clip plays silently in its card.");
        Switch("Moving background", S.Background, (s, v) => s with { Background = v }, "Soft shapes drifting behind the pages.", App.RefreshBackground);
        Switch("Reduce motion", S.ReduceMotion, (s, v) => s with { ReduceMotion = v }, "Turns off animations, previews and Mochi's wobble.", App.ApplyLook);
        Note("All of this only runs while the gallery is on screen. When a game is in front, the gallery stands still.");
    }

    private void Updates()
    {
        Head("Updates");
        var u = App.Updater;
        Link("Version", u.Packaged ? "Installed by your system's package manager, which also updates it." : u.CanSelfUpdate ? "Updates come from the project's page on GitHub." : "This copy can't update itself (not installed from a release).",
            App.ShowChangelog, "Press to see what changed in each version.", u.CurrentDisplay);
        if (!u.Packaged)
        {
            if (App.UpdateFound is { } found && u.CanSelfUpdate)
            {
                Link(Loc.F("Install version {0}", found.Display), "The app restarts into the new version. Your clips and settings are not touched.", () => App.InstallAppUpdate(found), status: Loc.T("New"), color: UiTheme.Good);
            }
            Do("Check for updates now", () => App.CheckForAppUpdate(silent: false));
            Switch("Update automatically", S.AutoUpdate, (s, v) => s with { AutoUpdate = v }, "A new version is installed when you open the gallery. It takes a few seconds.");
            Switch("Look for updates when the gallery opens", S.CheckForUpdates, (s, v) => s with { CheckForUpdates = v });
            Switch("Test builds", S.TestChannel || u.IsTestBuild, (s, v) => s with { TestChannel = v }, "Get builds before they are released. They may have rough edges.");
            if (u.CanRollback)
            {
                Do(Loc.F("Go back to version {0}", u.PreviousVersion ?? "?"), () => App.Confirm("Go back to the version from before the last update?", "Go back", App.RollbackApp));
            }
        }
    }

    private void About()
    {
        Head("About", "Savefile Pocket is Savefile for handhelds: clips and screenshots of your games, kept on your device.");
        Link("Add to Steam", DesktopApp.Used ? "So the gallery opens from your Steam library and Big Picture." : "So the gallery opens from your Steam library in Game Mode.", () =>
        {
            if (DesktopApp.Used && InstalledForSteam && Pocket.Core.Steam.SteamShortcuts.SteamRunning(App.Paths.Home))
            {
                App.Confirm("Steam has to close for a moment, so it sees the new entry. Close it and start it again?", "Restart Steam", AddAndRestartSteam);
                return;
            }
            if (!InstalledForSteam)
            {
                App.Error("This copy isn't installed from a release.");
                return;
            }
            if (App.Guard(() => SteamSetup.Add(App.Paths.Home, App.Updater.InstallDir)))
            {
                App.Success("Added. Start Steam again to see Savefile Pocket in your library.");
            }
        }, status: InstalledForSteam && SteamSetup.IsAdded(App.Paths.Home, App.Updater.InstallDir) ? Loc.T("Added") : "");
        Do("Show the welcome again", () => App.Push(new WelcomePage()));
        Do("App log", () => App.Push(new LogPage()), "What the gallery did, for troubleshooting.");
        if (DesktopApp.Used)
        {
            Do("Savefile's log", () => App.Push(new LogPage(Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Cnema", "logs", "cnema.log"))),
                "What the desktop app did, which records your clips.");
        }
        else
        {
            Do("Clipping service log", () => App.Push(new LogPage("service.log")), "What the clipping service did.");
        }
        Do("Quit", () => GetTree().Quit(), "Closes the gallery. Clipping keeps working.");
        Sub("Thanks");
        if (DesktopApp.Used)
        {
            Note("Built with Godot (MIT). Video by mpv and FFmpeg (LGPL/GPL). Clipping by Savefile, the desktop app. Nunito typeface (SIL OFL). The full notices are in the app's folder.");
            return;
        }
        Note("Built with Godot (MIT). Video by mpv and FFmpeg (LGPL/GPL). Clipping by gpu-screen-recorder (GPL-3.0), which runs as its own program. Nunito typeface (SIL OFL). The full notices are in the app's folder.");
    }
}

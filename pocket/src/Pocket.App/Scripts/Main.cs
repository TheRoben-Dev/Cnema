using Godot;
using Pocket.App.Playback;
using Pocket.App.Screens;
using Pocket.App.Ui;
using Pocket.Core;
using Pocket.Core.Updates;

namespace Pocket.App;

/// <summary>
/// Root node: the screen stack, input routing and the chrome around it (header with section tabs,
/// hint bar). The gallery only does work while it is in front: when a game has the screen, every
/// animation, preview and timer here stops, so the only thing running beside the game is the
/// clipping service.
/// </summary>
public partial class Main : Control
{
    public static readonly string[] TabNames = ["Clips", "Screenshots", "Settings"];

    private static Screen NewTab(int index) => TabNames[index] switch
    {
        "Screenshots" => new GalleryScreen(ClipKind.Screenshot),
        "Settings" => new SettingsScreen(),
        _ => new GalleryScreen(ClipKind.Clip),
    };

    private readonly List<Screen> _stack = new();
    private Control _chrome = null!;
    private Control _content = null!;
    private MarginContainer _margin = null!;
    private Control _overlay = null!;
    private Backdrop _backdrop = null!;
    private Header? _header;
    private HintBar? _hints;
    private Control _bgLayer = null!;
    private FocusHighlight _highlight = null!;
    private Toast _toast = null!;
    private ClipPlayer _player = null!;
    private Drift? _drift;
    private int _tab;
    private bool _appFocused = true;
    private bool _windowFocused = true;
    private GamescopeFocus? _gamescope;
    private bool? _gamescopeSaid;
    private bool _gamescopeOverruled;
    private ulong _navAtMs;
    private Feedback? _feedback;
    private AppInstance? _instance;
    private string _pidFile = "";

    public static Main Instance { get; private set; } = null!;

    public AppPaths Paths { get; private set; } = null!;
    public SettingsStore Settings { get; private set; } = null!;
    public ClipLibrary Library { get; private set; } = null!;
    public ClipBin Bin { get; private set; } = null!;
    public AppUpdater Updater { get; private set; } = null!;
    public ServiceLink Service { get; private set; } = null!;
    public Transfers Transfers { get; private set; } = null!;

    /// <summary>The update found by the last check, if any (Settings shows it).</summary>
    public AppRelease? UpdateFound { get; private set; }

    /// <summary>True while the gallery is in front and may animate. False while a game has the screen.</summary>
    public static bool Awake => Instance is { _appFocused: true };

    /// <summary>Raised when <see cref="Awake"/> changes.</summary>
    public event Action<bool>? AwakeChanged;

    public string CurrentTab => TabNames[_tab];

    public Screen Top => _stack[^1];

    public Screen? TopOrNull => _stack.Count > 0 ? _stack[^1] : null;

    public bool FullScreenActive => _stack.Any(s => s.FullScreen && s.Visible);

    /// <summary>A handheld's Game Mode (or `--fullscreen`): full screen, no mouse pointer.</summary>
    public static bool Handheld { get; private set; }

    public static bool Smoke { get; private set; }

    public override void _Ready()
    {
        Instance = this;
        var args = OS.GetCmdlineUserArgs();
        Smoke = args.Contains("--smoke");
        Pad.Setup();
        Pad.FamilyChanged += UpdateChrome;
        Paths = new AppPaths();
        AppLog.Open(Paths.LogsDir);
        if (args.Contains("--forget"))
        {
            // Uninstalling on Windows: Savefile stops listening for our buttons.
            DesktopApp.Send(new DesktopRequest { Cmd = "forget" }, 3000);
            SetProcess(false);
            GetTree().Quit(0);
            return;
        }
        // Opened again while it already runs (the Steam shortcut, the desktop icon): that one comes forward.
        if (!Smoke && AppInstance.TryForward(AppInstance.SocketPath(Paths), new InstanceMessage([])))
        {
            SetProcess(false);
            GetTree().Quit(0);
            return;
        }
        if (RendererPick.RestartIfNeeded())
        {
            SetProcess(false);
            GetTree().Quit();
            return;
        }
        Settings = new SettingsStore(Paths);
        Library = new ClipLibrary(Settings);
        Bin = new ClipBin(Settings);
        Updater = new AppUpdater { TestChannel = Settings.Current.TestChannel || AppUpdater.CurrentAppTestBuild() != null };
        var s = Settings.Current;
        Handheld = SteamSetup.InGameMode || args.Contains("--fullscreen") || Smoke || Platform.IsWindows && WantsFullScreen(s.FullScreen);
        if (DesktopApp.Used && s.DesktopExe.Length == 0 && s.ClipsDir.Length == 0
            && DesktopApp.ClipsDirFromSettings(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData)) is { } clips)
        {
            Settings.Save(s with { ClipsDir = clips });  // before the first contact: the folder Savefile already uses
            s = Settings.Current;
        }
        UiTheme.Use(s.Theme);
        Anim.Enabled = !s.ReduceMotion;
        Loc.Apply(s.Language);
        Pad.GlyphStyle = s.GlyphStyle;
        AppLog.Info($"Savefile Pocket {Updater.CurrentDisplay}, theme {UiTheme.Name}, language {Loc.Current}, window {DisplayServer.WindowGetSize()}, "
                    + $"driver {RenderingServer.GetCurrentRenderingDriverName()} on {DisplayServer.GetName()}, GPU {RendererPick.Describe()}, pads: {Pad.DescribePads()}");
        StartFocusWatch();
        Theme = UiTheme.Build();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        RenderingServer.SetDefaultClearColor(UiTheme.Bg);

        if (!Handheld || args.Contains("--windowed"))
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
        else
        {
            Input.MouseMode = Input.MouseModeEnum.Hidden;  // never drawn; touch still works
        }

        try
        {
            Library.Scan();
            var emptied = Bin.Empty(s.BinHours);
            if (emptied > 0)
            {
                AppLog.Info($"bin: {emptied} item(s) deleted for good");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("library: " + e.Message);
        }

        _bgLayer = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _bgLayer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_bgLayer);
        BuildBackground();
        _player = new ClipPlayer();
        AddChild(_player);
        Service = new ServiceLink(Paths);
        AddChild(Service);
        Transfers = new Transfers();
        AddChild(Transfers);
        AddChild(new Thumbs());

        _chrome = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _chrome.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_chrome);
        _content = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _overlay = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_overlay);
        _backdrop = new Backdrop();
        _backdrop.Clicked += () =>
        {
            if (_stack.Count > 1 && _stack[^1].IsOverlay)
            {
                Pop();
            }
        };
        _overlay.AddChild(_backdrop);
        _highlight = new FocusHighlight();
        AddChild(_highlight);
        _toast = new Toast();
        AddChild(_toast);
        _feedback = new Feedback("pocket") { Volume = s.SoundVolume, Haptics = s.Haptics };
        AddChild(_feedback);
        BuildChrome();

        GetViewport().GuiFocusChanged += c => _hints?.SetHelp(c.HasMeta(Stepper.ExpandsMeta) || c.HasMeta(NoHelp) ? "" : c.TooltipText.Split('\n')[0]);
        GetViewport().GuiFocusChanged += _ => CallDeferred(MethodName.UpdateChrome);
        GetViewport().GuiFocusChanged += _ =>
        {
            if (Time.GetTicksMsec() - _navAtMs < 250)
            {
                Feedback.Play(Cue.Move);
            }
        };

        _pidFile = Path.Combine(Paths.Runtime, "gallery.pid");
        if (!Smoke)
        {
            CrashReport.CheckPrevious(_pidFile, Paths.LogsDir);
            WritePidFile();
            _instance = AppInstance.Listen(AppInstance.SocketPath(Paths), _ => Callable.From(ComeForward).CallDeferred());
        }
        Library.Changed += () => Callable.From(RefreshGalleries).CallDeferred();
        Service.NewCapture += () => Callable.From(Rescan).CallDeferred();
        Settings.Changed += () =>
        {
            if (Service.WantsReload)
            {
                Callable.From(() => Service.Reload()).CallDeferred();
            }
        };
        Library.Marked += () => Service.SyncMarks();

        if (args.FirstOrDefault(a => a.StartsWith("--open=", StringComparison.Ordinal) && a.Length > 7) is { } openPane)
        {
            _tab = Array.IndexOf(TabNames, "Settings");
            var screen = new SettingsScreen { StartIn = openPane[7..] };
            _stack.Add(screen);
            _content.AddChild(screen);
            UpdateChrome();
        }
        else
        {
            SwitchTab(0);
        }

        var smoke = Array.IndexOf(args, "--smoke");
        if (smoke >= 0 && smoke + 1 < args.Length)
        {
            AddChild(new SmokeTest(args[smoke + 1]));
            return;
        }
        Service.EnsureRunning(Updater);
        if (!s.Welcomed)
        {
            Push(new WelcomePage());
        }
        else if (!ShowWhatsNew() && s.CheckForUpdates && Updater.CanSelfUpdate)
        {
            CheckForAppUpdate(silent: true);
        }
        Tidy();
        Transfers.OnOpen();
    }

    /// <summary>Meta on controls whose tooltip only identifies them (tests): no help line for it.</summary>
    public const string NoHelp = "sp_no_help";

    /// <summary>Windows: a handheld, or Steam's Big Picture, gets the whole screen unless Settings says otherwise.</summary>
    public static bool WantsFullScreen(string choice) => choice == "on"
        || choice != "off" && (Pad.IsHandheld || OS.GetEnvironment("SteamTenfoot") == "1" || OS.GetEnvironment("SteamGamepadUI") == "1");

    /// <summary>Windows: the "Fill the screen" setting, at once.</summary>
    public void ApplyFullScreenChoice()
    {
        if (Smoke)
        {
            return;
        }
        Handheld = WantsFullScreen(Settings.Current.FullScreen);
        DisplayServer.WindowSetMode(Handheld ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
        Input.MouseMode = Handheld ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
    }

    /// <summary>Windows, full screen: the pointer goes when a controller is used and is back when the mouse moves.</summary>
    private static void FollowPointer(InputEvent e)
    {
        if (e is InputEventMouseMotion { Device: >= 0 } or InputEventMouseButton { Device: >= 0 })
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
        else if (e is InputEventJoypadButton { Pressed: true })
        {
            Input.MouseMode = Input.MouseModeEnum.Hidden;
        }
    }

    private void ComeForward()
    {
        var w = GetWindow();
        if (w.Mode == Window.ModeEnum.Minimized)
        {
            w.Mode = Handheld ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
        }
        w.GrabFocus();
        Rescan();
    }

    private void WritePidFile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_pidFile)!);
            File.WriteAllText(_pidFile, System.Environment.ProcessId.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("pid file: " + e.Message);
        }
    }

    private void BuildChrome()
    {
        _content.GetParent()?.RemoveChild(_content);
        foreach (var c in _chrome.GetChildren())
        {
            _chrome.RemoveChild(c);
            c.QueueFree();
        }
        _margin = new MarginContainer();
        _margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _chrome.AddChild(_margin);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 14);
        _margin.AddChild(root);
        _header = new Header(TabNames);
        _header.TabClicked += i =>
        {
            if (CanSwitchTabs)
            {
                PopAll();
                SwitchTab(i);
            }
        };
        root.AddChild(_header);
        root.AddChild(_content);
        _hints = new HintBar();
        root.AddChild(_hints);
        _overlay.OffsetBottom = -56;
        ApplyFullScreen();
        UpdateChrome();
    }

    /// <summary>Full-screen pages (the player, the trimmer) hide the chrome and the margins.</summary>
    private void ApplyFullScreen()
    {
        var full = _stack.Count > 0 && _stack.Any(s => s.FullScreen && s.Visible);
        if (_header != null)
        {
            _header.Visible = !full;
        }
        if (_hints != null)
        {
            _hints.Visible = !full;
        }
        _margin.AddThemeConstantOverride("margin_left", full ? 0 : 40);
        _margin.AddThemeConstantOverride("margin_right", full ? 0 : 40);
        _margin.AddThemeConstantOverride("margin_top", full ? 0 : 18);
        _margin.AddThemeConstantOverride("margin_bottom", full ? 0 : 12);
        _overlay.OffsetBottom = full ? 0 : -56;
        _highlight.Suspended = _stack.Count > 0 && _stack[^1] is PlayerScreen or ShotScreen or TrimScreen;
        PauseBackground();
    }

    private void PauseBackground()
    {
        if (_drift != null && IsInstanceValid(_drift))
        {
            _drift.Paused = !_appFocused || _stack.Any(s => s.FullScreen);
        }
    }

    private void BuildBackground()
    {
        foreach (var c in _bgLayer.GetChildren())
        {
            _bgLayer.RemoveChild(c);
            c.QueueFree();
        }
        var fill = new ColorRect { Color = UiTheme.Bg, MouseFilter = MouseFilterEnum.Ignore };
        fill.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _bgLayer.AddChild(fill);
        _drift = null;
        if (Settings.Current.Background)
        {
            _drift = new Drift();
            _bgLayer.AddChild(_drift);
        }
    }

    public void RefreshBackground() => BuildBackground();

    /// <summary>Applies a theme, language or motion change: everything is rebuilt in place.</summary>
    public void ApplyLook()
    {
        var s = Settings.Current;
        UiTheme.Use(s.Theme);
        Anim.Enabled = !s.ReduceMotion;
        Loc.Apply(s.Language);
        Pad.GlyphStyle = s.GlyphStyle;
        Theme = UiTheme.Build();
        RenderingServer.SetDefaultClearColor(UiTheme.Bg);
        BuildBackground();
        _highlight.Restyle();
        _toast.Restyle();
        BuildChrome();
        foreach (var screen in _stack)
        {
            screen.Rebuild();
        }
        // Each rebuild keeps focus where it was (the row whose value just changed); only step in when nothing has it.
        if (GetViewport().GuiGetFocusOwner() is not { } kept || !_stack[^1].IsAncestorOf(kept))
        {
            _stack[^1].Restore();
        }
    }

    /// <summary>
    /// The storage limits the user set (Settings, Storage): the oldest clips past them go to the bin,
    /// never a favourite. Only runs here, in the gallery, so nothing disappears behind your back in a game.
    /// </summary>
    public void Tidy()
    {
        var s = Settings.Current;
        if (DesktopApp.Used && s.DesktopExe.Length > 0)
        {
            return;  // Savefile looks after its own clips folder, with limits of its own
        }
        if (s.StorageLimitGb <= 0 && s.StorageMaxDays <= 0)
        {
            return;
        }
        var picked = Cleanup.Pick(Library.All, s.StorageLimitGb * 1_000_000_000L, s.StorageMaxDays, DateTime.Now);
        var moved = 0;
        foreach (var item in picked)
        {
            try
            {
                Bin.Delete(item.Path);
                Thumbs.Instance.Forget(item.Path);
                moved++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"tidy: {item.Path}: {e.Message}");
            }
        }
        if (moved > 0)
        {
            AppLog.Info($"tidy: {moved} clip(s) moved to the bin (limits: {s.StorageLimitGb} GB, {s.StorageMaxDays} days)");
            Library.Scan();
            Toast(Loc.F("{0} old clips moved to the bin to stay within your limits.", moved));
        }
    }

    public void ApplyFeedback(int volume, bool haptics)
    {
        if (_feedback != null)
        {
            _feedback.Volume = volume;
            _feedback.Haptics = haptics;
        }
    }

    private bool _rescanning;

    /// <summary>Looks for new clips and screenshots (in the background), then refreshes the pages.</summary>
    public async void Rescan()
    {
        if (_rescanning)
        {
            return;
        }
        _rescanning = true;
        try
        {
            await Task.Run(() => Library.Scan());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("library: " + e.Message);
        }
        finally
        {
            _rescanning = false;
        }
    }

    private void RefreshGalleries()
    {
        foreach (var s in _stack)
        {
            if (s is GalleryScreen or BinScreen)
            {
                s.Refresh();
            }
        }
        UpdateChrome();
    }

    // ---- updates ----

    private bool ShowWhatsNew()
    {
        var current = AppUpdater.DisplayVersion(Updater.CurrentVersion);
        var seen = Settings.Current.LastSeenVersion;
        if (seen == current)
        {
            return false;
        }
        Settings.Save(Settings.Current with { LastSeenVersion = current });
        var from = AppUpdater.ParseVersion(seen);
        if (from == null || from >= Updater.CurrentVersion)
        {
            return false;
        }
        var entries = Changelog.Between(Changelog.Bundled, from, Updater.CurrentVersion);
        if (entries.Count == 0)
        {
            return false;
        }
        Push(new ChangelogPage("What's new", entries, whatsNew: true));
        return true;
    }

    public void ShowChangelog() => Push(new ChangelogPage("Changelog", Changelog.Bundled));

    /// <summary>
    /// Looks for a newer build. With automatic updates on (the default) it is installed right away
    /// and the app restarts into it; otherwise Settings offers it.
    /// </summary>
    public async void CheckForAppUpdate(bool silent)
    {
        try
        {
            Updater.TestChannel = Settings.Current.TestChannel || Updater.IsTestBuild;
            var release = await Updater.CheckAsync();
            UpdateFound = release;
            if (release == null)
            {
                if (!silent)
                {
                    Toast("You have the newest version.");
                }
                return;
            }
            AppLog.Info($"update available: {release.Display}");
            if (!Updater.CanSelfUpdate)
            {
                if (!silent)
                {
                    Toast("A newer version is out. Run the installer again to get it.");
                }
                return;
            }
            // Never in the middle of something: only from the gallery's root pages.
            if (silent && (!Settings.Current.AutoUpdate || _stack.Count != 1 || Transfers.Busy))
            {
                _header?.SetBadge(Array.IndexOf(TabNames, "Settings"), true);
                return;
            }
            InstallAppUpdate(release);
        }
        catch (Exception e) when (IsUserFacing(e))
        {
            AppLog.Warn("update check: " + e.Message);
            if (!silent)
            {
                Error("Couldn't check for updates: " + e.Message);
            }
        }
    }

    public void InstallAppUpdate(AppRelease release)
    {
        Busy(Loc.T("Updating to") + " " + release.Display, (p, ct) => Updater.InstallAsync(release, p, ct), exe =>
        {
            AppLog.Info($"updated to {release.Display}; restarting");
            // The clipping service is part of the same folder: it restarts into the new version too.
            Service.RestartAfterUpdate();
            Restart(exe);
        });
    }

    public void RollbackApp()
    {
        if (Guard(() => Restart(Updater.Rollback())))
        {
            Service.RestartAfterUpdate();
        }
    }

    public void RestartApp(params string[] extra)
    {
        var exe = OS.GetExecutablePath();
        Restart(exe, extra);
    }

    private void Restart(string exe, params string[] extra)
    {
        _instance?.Dispose();
        _instance = null;
        var args = OS.GetCmdlineArgs().Concat(extra).ToList();
        AppUpdater.Relaunch(exe, args);
        GetTree().Quit();
    }

    public override void _ExitTree()
    {
        if (Paths == null)
        {
            return;
        }
        AppLog.Info("quit");
        try
        {
            Library?.Flush();
        }
        catch (IOException)
        {
        }
        IdleInhibit.Release();
        _gamescope?.Dispose();
        _instance?.Dispose();
        try
        {
            if (_pidFile.Length > 0 && File.Exists(_pidFile))
            {
                File.Delete(_pidFile);
            }
        }
        catch (IOException)
        {
        }
        Theme = null;
        Mochi.ReleaseShared();
        UiTheme.ReleaseFonts();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut)
        {
            _windowFocused = false;
            UpdateFocus("window lost focus");
        }
        else if (what == NotificationApplicationFocusIn)
        {
            _windowFocused = true;
            UpdateFocus("window got focus");
        }
    }

    // ---- focus ----
    // Godot reads controllers even when another window is in front, so controller input only
    // counts while we have focus. In Game Mode the window's own focus can't be trusted: gamescope
    // gives each app its own X server and doesn't tell an app it was switched away from or
    // covered by Steam's Quick Access menu, so GamescopeFocus reads what gamescope focused.

    private void StartFocusWatch()
    {
        if (DisplayServer.GetName() != "X11")
        {
            return;
        }
        uint window = 0;
        try
        {
            window = (uint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        }
        catch (Exception e)
        {
            AppLog.Warn($"focus: no X window id ({e.Message})");
        }
        _gamescope = GamescopeFocus.Start(window);
        if (_gamescope != null)
        {
            AppLog.Info($"focus: following gamescope's focus (window 0x{window:x})");
        }
    }

    private void UpdateFocus(string why)
    {
        var said = _gamescope?.Focused;
        if (said != _gamescopeSaid)
        {
            _gamescopeSaid = said;
            _gamescopeOverruled = false;
            if (_gamescope != null)
            {
                why = $"gamescope: {(said == null ? "unknown" : said.Value ? "ours" : "elsewhere")} ({_gamescope.Detail})";
            }
        }
        // (The smoke test drives the app with no window manager: it always counts as in front.)
        var focused = Smoke || _windowFocused && (said != false || _gamescopeOverruled);
        if (focused == _appFocused)
        {
            return;
        }
        _appFocused = focused;
        AppLog.Info($"gallery {(focused ? "awake" : "asleep")}: {why}");
        if (focused)
        {
            if (Handheld)
            {
                Input.MouseMode = Input.MouseModeEnum.Hidden;
            }
            // Something may have been clipped while we were away.
            Rescan();
            Service.Poke();
        }
        else
        {
            // Nothing stays held, plays or animates while a game has the screen.
            Pad.ReleaseAll();
            TouchScroll.StopMomentum();
            if (_player.Active && !_player.Paused)
            {
                _player.Paused = true;
            }
        }
        // A game in front gets the machine: the gallery idles at a few frames a second.
        Engine.MaxFps = focused ? 0 : 4;
        PauseBackground();
        AwakeChanged?.Invoke(focused);
    }

    // ---- input ----

    public override void _Input(InputEvent e)
    {
        if (Handheld && Platform.IsWindows)
        {
            FollowPointer(e);
        }
        if (e is InputEventJoypadButton or InputEventJoypadMotion && !_appFocused)
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (!_appFocused && _windowFocused && _gamescopeSaid == false && !_gamescopeOverruled
            && e is InputEventKey { Pressed: true } or InputEventScreenTouch { Pressed: true } or InputEventMouseButton { Pressed: true })
        {
            // gamescope only sends keys, touches and clicks to the app it focused, so one arriving
            // means we do have it after all: trust that over our reading of gamescope's state.
            _gamescopeOverruled = true;
            UpdateFocus("a key, touch or click arrived, so gamescope's state was misread");
        }
        if (e is InputEventAction or InputEventKey && e.IsPressed() && !e.IsEcho())
        {
            if (e.IsAction("ui_up") || e.IsAction("ui_down") || e.IsAction("ui_left") || e.IsAction("ui_right"))
            {
                _navAtMs = Time.GetTicksMsec();
            }
            else if (e.IsAction(Pad.Accept) && GetViewport().GuiGetFocusOwner() is BaseButton and not Stepper)
            {
                Feedback.Play(Cue.Confirm);
            }
        }
        if (_stack.Count > 0 && e is InputEventKey { Pressed: true, CtrlPressed: true } key && _stack[^1].OnShortcut(key))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (TouchScroll.Handle(GetViewport(), e))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (Pad.Translate(e))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (_gamescope != null)
        {
            UpdateFocus("gamescope");
        }
        // No screen dimming or sleep while a clip plays.
        IdleInhibit.Update(_appFocused && _player.Active && !_player.Paused && _stack.Any(s => s.FullScreen));
        if (_appFocused)
        {
            TouchScroll.Process(delta);
            Pad.Process(delta);
            KeepFocus(delta);
        }
    }

    private double _strayFor;

    /// <summary>
    /// Focus must always sit inside the page on top: something that grabs it late on a page
    /// underneath (a grid that finished loading) would leave the controller steering nothing.
    /// </summary>
    private void KeepFocus(double delta)
    {
        if (_stack.Count == 0 || !IsInstanceValid(Top) || !Top.IsVisibleInTree())
        {
            return;
        }
        var owner = GetViewport().GuiGetFocusOwner();
        if (owner != null && (owner == Top || Top.IsAncestorOf(owner)) && owner.IsVisibleInTree())
        {
            _strayFor = 0;
            return;
        }
        _strayFor += delta;
        if (_strayFor > 0.2)
        {
            _strayFor = 0;
            Top.Restore();
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (_stack.Count == 0)
        {
            return;
        }
        var top = _stack[^1];
        if (e.IsActionPressed(Pad.Back))
        {
            var handled = top.OnBack();
            if (!handled && _stack.Count > 1)
            {
                Pop();
                handled = true;
            }
            if (handled)
            {
                Feedback.Play(Cue.Back);
            }
        }
        else if (e.IsActionPressed(Pad.TabPrev) && CanSwitchTabs)
        {
            PopAll();
            SwitchTab((_tab + TabNames.Length - 1) % TabNames.Length);
        }
        else if (e.IsActionPressed(Pad.TabNext) && CanSwitchTabs)
        {
            PopAll();
            SwitchTab((_tab + 1) % TabNames.Length);
        }
        else if (e.IsActionPressed(Pad.TabPrev) || e.IsActionPressed(Pad.TabNext))
        {
            top.OnAction(e.IsActionPressed(Pad.TabPrev) ? Pad.TabPrev : Pad.TabNext);
        }
        else if (e.IsActionPressed(Pad.Secondary) || e.IsActionPressed(Pad.Tertiary))
        {
            top.OnAction(e.IsActionPressed(Pad.Secondary) ? Pad.Secondary : Pad.Tertiary);
        }
        else if (e.IsActionPressed(Pad.Menu) || e.IsActionPressed(Pad.Switch))
        {
            top.OnAction(e.IsActionPressed(Pad.Menu) ? Pad.Menu : Pad.Switch);
        }
        else
        {
            return;
        }
        GetViewport().SetInputAsHandled();
    }

    private string StackNames() => string.Join(" > ", _stack.Select(x => x.GetType().Name));

    public void SwitchTab(string name)
    {
        var i = Array.IndexOf(TabNames, name);
        if (i >= 0)
        {
            PopAll();
            SwitchTab(i);
        }
    }

    private void SwitchTab(int index)
    {
        AppLog.Info($"tab -> {TabNames[index]}");
        if (index != _tab)
        {
            Feedback.Play(Cue.Tab);
        }
        var dir = index == _tab ? 0 : index > _tab ? 1 : -1;
        if (Math.Abs(index - _tab) == TabNames.Length - 1)
        {
            dir = -dir;  // wrapped around
        }
        _tab = index;
        foreach (var s in _stack)
        {
            if (dir != 0 && s.Visible && !s.IsOverlay)
            {
                SetFocusable(s, false);
                Anim.Exit(s, -dir);
            }
            else
            {
                s.QueueFree();
            }
        }
        _stack.Clear();
        var screen = NewTab(index);
        _stack.Add(screen);
        _content.AddChild(screen);
        if (dir != 0)
        {
            Anim.Enter(screen, dir);
        }
        else
        {
            Anim.FadeIn(screen);
        }
        if (TabNames[index] == "Settings")
        {
            _header?.SetBadge(index, false);
        }
        UpdateChrome();
    }

    private void PopAll()
    {
        while (_stack.Count > 1)
        {
            var top = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            top.QueueFree();
        }
        if (_stack.Count == 1)
        {
            _stack[0].Visible = true;
            SetFocusable(_stack[0], true);
            _backdrop.FadeTo(false);
        }
        ApplyFullScreen();
    }

    private bool OverlayOpen => _stack.Any(x => x.IsOverlay);

    private bool CanSwitchTabs => _stack.Count > 0 && !_stack.Any(x => x.IsOverlay || x.FullScreen || x.OwnsBumpers);

    public void Push(Screen screen)
    {
        AppLog.Info($"push {screen.GetType().Name} over {StackNames()}");
        var top = _stack.Count > 0 ? _stack[^1] : null;
        top?.Remember();
        if (screen.IsOverlay)
        {
            if (top != null)
            {
                SetFocusable(top, false);
            }
            _stack.Add(screen);
            _overlay.AddChild(screen);
            _backdrop.FadeTo(true);
            screen.AnimateOpen();
        }
        else
        {
            if (top != null)
            {
                top.Visible = false;
            }
            _stack.Add(screen);
            (OverlayOpen ? _overlay : _content).AddChild(screen);
            if (screen.FullScreen)
            {
                Anim.FadeIn(screen);
            }
            else
            {
                Anim.Enter(screen, 1);
            }
        }
        ApplyFullScreen();
        UpdateChrome();
    }

    public void Pop()
    {
        AppLog.Info($"pop ({StackNames()})");
        if (_stack.Count <= 1)
        {
            return;
        }
        var top = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        var prev = _stack[^1];
        if (top.IsOverlay)
        {
            top.AnimateClose(top.QueueFree);
            SetFocusable(prev, true);
            if (!OverlayOpen)
            {
                _backdrop.FadeTo(false);
            }
        }
        else
        {
            SetFocusable(top, false);
            if (top.FullScreen)
            {
                top.QueueFree();
            }
            else
            {
                Anim.Exit(top, 1);
            }
            prev.Visible = true;
            if (top.FullScreen)
            {
                Anim.FadeIn(prev);
            }
            else
            {
                Anim.Enter(prev, -1);
            }
        }
        if (prev is GalleryScreen or BinScreen)
        {
            prev.Refresh();
        }
        prev.Restore();
        ApplyFullScreen();
        UpdateChrome();
    }

    private static void SetFocusable(Node root, bool on)
    {
        foreach (var n in root.GetChildren())
        {
            if (n is Control c)
            {
                if (!on && c.FocusMode != FocusModeEnum.None)
                {
                    c.SetMeta("ed_focus", (int)c.FocusMode);
                    c.FocusMode = FocusModeEnum.None;
                }
                else if (on && c.HasMeta("ed_focus"))
                {
                    c.FocusMode = (FocusModeEnum)c.GetMeta("ed_focus").AsInt32();
                    c.RemoveMeta("ed_focus");
                }
            }
            SetFocusable(n, on);
        }
    }

    public void PopTo(Screen screen)
    {
        while (_stack.Count > 1 && _stack[^1] != screen && _stack.Contains(screen))
        {
            Pop();
        }
    }

    /// <summary>Closes <paramref name="screen"/> and everything above it.</summary>
    public void Close(Screen screen)
    {
        if (_stack.Contains(screen))
        {
            PopTo(screen);
            Pop();
        }
    }

    public void UpdateChrome()
    {
        _header?.SetTab(_tab, CanSwitchTabs);
        if (_stack.Count == 0 || _hints == null)
        {
            return;
        }
        var hints = new List<(string, string)>();
        hints.AddRange(_stack[^1].Hints);
        if (_stack[^1].ShowsAccept)
        {
            hints.Add((Pad.Accept, _stack[^1].AcceptLabel));
        }
        if (_stack.Count > 1)
        {
            hints.Add((Pad.Back, "Back"));
        }
        _hints.SetHints(hints);
    }

    // ---- feedback ----

    public void Toast(string text) => _toast.Show(text);

    public bool ToastShowing => _toast.Visible;

    public void Error(string text)
    {
        AppLog.Warn("shown error: " + text);
        Feedback.Play(Cue.Error);
        _toast.Show(text, UiTheme.Bad);
    }

    public void Success(string text)
    {
        Feedback.Play(Cue.Success);
        _toast.Show(text, UiTheme.Good);
    }

    public bool Guard(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (IsUserFacing(e))
        {
            Error(e.Message);
            return false;
        }
    }

    public static bool IsUserFacing(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
            or InvalidDataException or HttpRequestException or KeyNotFoundException or TaskCanceledException
            or System.Text.Json.JsonException or System.Net.Sockets.SocketException;

    public void Confirm(string message, string yes, Action onYes) => Push(new ConfirmPage(message, yes, onYes));

    public async void Busy<T>(string title, Func<IProgress<double>, CancellationToken, Task<T>> work, Action<T> done, bool cancellable = true)
    {
        using var cts = new CancellationTokenSource();
        var page = new BusyPage(title, cancellable ? cts : null);
        Push(page);
        var progress = new Progress<double>(page.SetProgress);
        try
        {
            var result = await Task.Run(() => work(progress, cts.Token), cts.Token);
            Close(page);
            done(result);
        }
        catch (Exception e) when (IsUserFacing(e) || e is OperationCanceledException)
        {
            Close(page);
            if (e is not OperationCanceledException)
            {
                Error(e.Message);
            }
        }
    }
}

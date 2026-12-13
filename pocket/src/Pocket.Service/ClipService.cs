using System.Diagnostics;
using System.Runtime.InteropServices;
using Pocket.Core;

namespace Pocket.Service;

/// <summary>
/// The clipping service: keeps the recorder running as a replay buffer, listens for the binds and
/// saves a clip or a screenshot when asked. It does nothing else. No indexing, no thumbnails, no
/// network: while a game runs, the only work on this machine besides the recorder's GPU encode is
/// a thread asleep on each controller.
/// </summary>
public sealed class ClipService : IDisposable
{
    private const int SIGINT = 2, SIGUSR1 = 10;
    private const int MaxQuickRestarts = 4;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private readonly SettingsStore _settings;
    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _log = new();
    private readonly ComboTracker _padCombos = new();
    private readonly ComboTracker _keyCombos = new();
    private EvdevListener? _input;
    private bool _wantBack;
    private Process? _process;
    private RecorderInfo? _info;
    private int _generation;
    private int _restarts;
    private DateTime _startedAt;
    private string _signature = "";
    private TaskCompletionSource<string?>? _replayWait;
    private DateTime _lastSave;
    private bool _gameInFront = true;

    public string State { get; private set; } = "off";
    public string Error { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string LastFile { get; private set; } = "";
    public int ClipsSaved { get; private set; }

    private string ReplayDir => Path.Combine(_paths.Cache, "replay");
    private string PidFile => Path.Combine(_paths.Runtime, "recorder.pid");

    public ClipService(SettingsStore settings)
    {
        _settings = settings;
        _paths = settings.Paths;
    }

    private PocketSettings Cfg => _settings.Current;
    /// <summary>Set when the recorder wouldn't start with the user's clip settings: the standard ones are used until they change.</summary>
    private bool _waitingForScreen;
    private string _screenAt = "";
    private bool _safe;
    private string _safeNote = "";
    /// <summary>What the recorder is started with.</summary>
    private PocketSettings Rec => _safe ? Recorder.Safe(Cfg) : _lighter ? Recorder.Lighter(Cfg) : Cfg;
    /// <summary>On battery, with the battery setting on.</summary>
    private bool _lighter;
    private bool _batterySeen;

    // ---------------------------------------------------------------- lifecycle

    public async Task StartAsync()
    {
        ApplyBinds();
        _input = new EvdevListener(OnButton, _wantBack);
        await ApplyAsync();
    }

    /// <summary>Settings changed (or the game in front did): start, stop or restart the recorder to match.</summary>
    public async Task ApplyAsync()
    {
        ApplyBinds();
        await _gate.WaitAsync();
        try
        {
            var want = Cfg.Clipping && (!Cfg.OnlyInGames || _gameInFront);
            var signature = want ? Recorder.Signature(Cfg) + "|" + _lighter : "";
            if (signature == _signature && (State is "recording" or "starting" || !want))
            {
                return;
            }
            _signature = signature;
            StopCore();
            _restarts = 0;
            _safe = false;
            _safeNote = "";
            if (want)
            {
                await StartCoreAsync();
            }
            else
            {
                Set("off", Cfg.Clipping ? "Waiting for a game to start." : "");
            }
        }
        catch (Exception e)
        {
            AppLog.Error("starting the recorder failed: " + e);
            _signature = "";
            Set("error", "Clipping couldn't start: " + e.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Every few seconds: pick up settings another process saved, and follow the game in front.</summary>
    public async Task TickAsync()
    {
        var changed = _settings.Reload();
        if (Cfg.OnlyInGames)
        {
            var app = GamescopeFocus.FocusedAppNow();
            var inFront = app is null || app is not (0 or 769);  // unknown counts as "a game": never miss a clip over a guess
            if (inFront != _gameInFront)
            {
                _gameInFront = inFront;
                changed = true;
            }
        }
        else
        {
            _gameInFront = true;
        }
        // A recorder that gave up (the screen went away over a suspend, say) gets another go now and then.
        if (State == "error" && Cfg.Clipping && DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(45) && !IsPermanent(Detail.ToLowerInvariant()))
        {
            _signature = "";
            changed = true;
        }
        if (_waitingForScreen && Cfg.Clipping)
        {
            changed = true;
        }
        // Battery or mains, with the choice to record lighter on battery. Two looks in a row must agree,
        // so a cable being wiggled doesn't restart the recorder (which empties its buffer) again and again.
        var battery = Cfg.BatterySaver && Power.OnBattery();
        if (battery != _lighter && battery == _batterySeen)
        {
            _lighter = battery;
            AppLog.Info(battery ? "on battery: recording lighter" : "on mains: recording at the chosen quality");
            changed = true;
        }
        _batterySeen = battery;
        if (Stalled())
        {
            _stallRestarts++;
            AppLog.Warn("the recorder stopped reporting frames; restarting it");
            _signature = "";
            changed = true;
        }
        if (changed)
        {
            await ApplyAsync();
        }
    }

    private int _fpsLines, _stallRestarts;
    private DateTime _firstFpsAt, _lastFpsAt, _lastTickAt;

    /// <summary>
    /// A recorder that is still running but has gone quiet, which is what a suspend and resume can leave
    /// behind: clips would be asked for and never arrive. It reports its frame rate about once a second,
    /// so once it has been seen doing that for a while, twenty seconds of silence means it is stuck.
    /// Time the device spent asleep doesn't count, and after two restarts in a row it is left alone.
    /// </summary>
    private bool Stalled()
    {
        var now = DateTime.UtcNow;
        var slept = _lastTickAt != default && now - _lastTickAt > TimeSpan.FromSeconds(15);
        _lastTickAt = now;
        if (slept)
        {
            _lastFpsAt = now;
        }
        if (State != "recording" || _fpsLines < 5 || _lastFpsAt - _firstFpsAt < TimeSpan.FromSeconds(5))
        {
            return false;
        }
        if (now - _lastFpsAt < TimeSpan.FromSeconds(5) && now - _firstFpsAt > TimeSpan.FromSeconds(60))
        {
            _stallRestarts = 0;  // healthy for a while
        }
        return now - _lastFpsAt > TimeSpan.FromSeconds(20) && _stallRestarts < 2 && _replayWait == null;
    }

    private void ApplyBinds()
    {
        _padCombos.Set("clip", Binds.ParsePad(Cfg.ClipPad), exactModifiers: false);
        _padCombos.Set("shot", Binds.ParsePad(Cfg.ShotPad), exactModifiers: false);
        _keyCombos.Set("clip", Binds.ParseKeys(Cfg.ClipKeys), exactModifiers: true);
        _keyCombos.Set("shot", Binds.ParseKeys(Cfg.ShotKeys), exactModifiers: true);
        _wantBack = Cfg.ClipPad.Concat(Cfg.ShotPad).Any(b => BackButtons.Codes.Any(c => Binds.PadName(c.Code) == b.ToLowerInvariant()));
        if (_input != null)
        {
            _input.WantBackButtons = _wantBack;
        }
    }

    private void OnButton(bool pad, int code, bool pressed)
    {
        IReadOnlyList<string> fired;
        var tracker = pad ? _padCombos : _keyCombos;
        lock (tracker)
        {
            fired = tracker.Feed(code, pressed);
        }
        foreach (var name in fired)
        {
            // The gallery's own bind page listens through the same service: it asks us to hold off.
            var paused = Path.Combine(_paths.Runtime, "binds-paused");
            if (File.Exists(paused) && DateTime.UtcNow - File.GetLastWriteTimeUtc(paused) < TimeSpan.FromMinutes(2))
            {
                continue;
            }
            AppLog.Info($"bind: {name} ({(pad ? "controller" : "keyboard")})");
            _ = name == "clip" ? Task.Run(() => SaveClipAsync()) : Task.Run(() => ScreenshotAsync());
        }
    }

    private async Task StartCoreAsync()
    {
        Set("starting", "");
        _info = await Recorder.FindAsync(_paths);
        if (_info == null)
        {
            Set("missing", "The recorder (gpu-screen-recorder) wasn't found. Run Savefile Pocket's installer again.");
            return;
        }
        if (!_info.Granted)
        {
            Set("setup", "Clipping needs a one-time permission to read the screen. Open Savefile Pocket in Desktop Mode and choose Settings, Clipping, Finish setup.");
            return;
        }
        var screenAt = Recorder.PointAtScreen();
        if (screenAt == null)
        {
            // Started before the screen was up (a service starts early at boot), or between Game Mode and the desktop.
            _waitingForScreen = true;
            _signature = "";
            if (State != "off")
            {
                AppLog.Info("no screen to record yet; waiting");
            }
            Set("off", "Waiting for the screen.");
            return;
        }
        _waitingForScreen = false;
        _screenAt = screenAt;
        KillStale();
        try
        {
            if (Directory.Exists(ReplayDir))
            {
                Directory.Delete(ReplayDir, true);
            }
        }
        catch (IOException)
        {
        }
        Directory.CreateDirectory(ReplayDir);
        Directory.CreateDirectory(_paths.Runtime);
        var screen = Recorder.ScreenSize();
        var args = Recorder.ReplayArguments(Rec, _info, ReplayDir, screen);
        var psi = new ProcessStartInfo(_info.Path) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        AppLog.Info($"recorder starting ({_info.Source}, {_info.Version}, {_screenAt}), screen {screen.Width}x{screen.Height}, about {Recorder.BufferMegabytes(Rec, screen)} MB of buffer{(_safe ? ", standard settings" : "")}: {Recorder.Program} {string.Join(' ', args)}");
        var generation = ++_generation;
        _fpsLines = 0;
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        lock (_log)
        {
            _log.Clear();
        }
        p.ErrorDataReceived += (_, e) => OnStdErr(generation, e.Data);
        p.OutputDataReceived += (_, e) => OnStdOut(e.Data);
        p.Exited += (_, _) => OnExited(generation);
        try
        {
            p.Start();
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            Set("error", "The recorder couldn't be started: " + e.Message);
            return;
        }
        _process = p;
        _startedAt = DateTime.UtcNow;
        try
        {
            File.WriteAllText(PidFile, p.Id.ToString());
        }
        catch (IOException)
        {
        }
        // Older recorders print no fps lines: still running after a few seconds counts as recording.
        _ = Task.Run(async () =>
        {
            await Task.Delay(5000);
            if (generation == _generation && State == "starting" && _process is { HasExited: false })
            {
                Set("recording", "");
            }
        });
    }

    private void OnStdErr(int generation, string? line)
    {
        if (line == null)
        {
            return;
        }
        if (line.Contains("update fps:", StringComparison.Ordinal))
        {
            if (generation == _generation)
            {
                var now = DateTime.UtcNow;
                if (_fpsLines++ == 0)
                {
                    _firstFpsAt = now;
                }
                _lastFpsAt = now;
            }
            if (State == "starting" && generation == _generation)
            {
                Set("recording", "");
            }
            return;
        }
        lock (_log)
        {
            _log.Enqueue(line);
            while (_log.Count > 20)
            {
                _log.Dequeue();
            }
        }
    }

    /// <summary>The recorder prints the path of each file it finished saving on stdout.</summary>
    private void OnStdOut(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }
        line = line.Trim();
        if (line.StartsWith("gsr error", StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Warn("recorder: " + line);
            _replayWait?.TrySetResult(null);
        }
        else if (Path.IsPathRooted(line))
        {
            _replayWait?.TrySetResult(line);
        }
    }

    private void OnExited(int generation)
    {
        if (generation != _generation)
        {
            return;  // stopped on purpose
        }
        string detail;
        lock (_log)
        {
            detail = string.Join(" | ", _log.Select(l => l.Trim()).Where(l => l.Length > 0));
        }
        var ranFor = DateTime.UtcNow - _startedAt;
        AppLog.Warn($"recorder exited after {ranFor.TotalSeconds:0} s: {detail}");
        var dead = _process;
        _process = null;
        dead?.Dispose();
        _replayWait?.TrySetResult(null);
        if (ranFor > TimeSpan.FromMinutes(2))
        {
            _restarts = 0;
        }
        var d = detail.ToLowerInvariant();
        if (Cfg.Clipping && _restarts < MaxQuickRestarts && !IsPermanent(d))
        {
            _restarts++;
            var delay = TimeSpan.FromSeconds(ranFor < TimeSpan.FromSeconds(30) ? 2 * _restarts : 2);
            Set("starting", "");
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay);
                await _gate.WaitAsync();
                try
                {
                    if (generation == _generation && Cfg.Clipping)
                    {
                        await StartCoreAsync();
                    }
                }
                catch (Exception e)
                {
                    Set("error", "Clipping stopped unexpectedly: " + e.Message);
                }
                finally
                {
                    _gate.Release();
                }
            });
            return;
        }
        // The chosen clip settings may be what this device can't do (a format its chip can't encode, say):
        // one more round with the standard ones, so a setting never leaves you without clips.
        if (Cfg.Clipping && !_safe && !IsPermanent(d) && !IsScreenTrouble(d) && Recorder.Signature(Recorder.Safe(Cfg)) != Recorder.Signature(Cfg))
        {
            _safe = true;
            _safeNote = "These clip settings didn't work on this device, so clipping uses the standard ones for now. The recorder said: " + Last(detail);
            _restarts = 0;
            AppLog.Warn("recorder: falling back to the standard clip settings");
            Set("starting", "");
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000);
                await _gate.WaitAsync();
                try
                {
                    if (generation == _generation && Cfg.Clipping)
                    {
                        await StartCoreAsync();
                    }
                }
                catch (Exception e)
                {
                    Set("error", "Clipping stopped unexpectedly: " + e.Message);
                }
                finally
                {
                    _gate.Release();
                }
            });
            return;
        }
        State = "error";
        Error = FriendlyError(d);
        Detail = detail;
    }

    /// <summary>The end of the recorder's output: where it says what went wrong.</summary>
    private static string Last(string detail) => detail.Length > 300 ? "…" + detail[^300..] : detail;

    /// <summary>The compositor went away or isn't reachable: nothing the clip settings can change.</summary>
    private static bool IsScreenTrouble(string d) =>
        d.Contains("wayland server") || d.Contains("failed to create window") || d.Contains("x server") || d.Contains("no usable output");

    /// <summary>Failures another try won't fix.</summary>
    private static bool IsPermanent(string d) =>
        d.Contains("unknown option") || d.Contains("usage:") || d.Contains("invalid") && d.Contains("option") || d.Contains("don't run gpu-screen-recorder as the root");

    public static string FriendlyError(string d)
    {
        if (d.Contains("no space left"))
        {
            return "The drive is full. Free up some space and clipping starts again.";
        }
        if (IsScreenTrouble(d))
        {
            return "The recorder couldn't reach the screen. Savefile Pocket keeps trying; if this stays, please send the service log (Settings, About).";
        }
        if (d.Contains("gsr-kms-server") || d.Contains("kms") || d.Contains("pkexec") || d.Contains("polkit"))
        {
            return "The recorder isn't allowed to read the screen. Open Savefile Pocket in Desktop Mode and choose Settings, Clipping, Finish setup.";
        }
        if (d.Contains("encoder") || d.Contains("vaapi") || d.Contains("nvenc") || d.Contains("codec") || d.Contains("doesn't support"))
        {
            return "The graphics chip's video encoder wouldn't start with these settings. Try H.264 under Settings, Clipping.";
        }
        if (d.Contains("audio") || d.Contains("pulse"))
        {
            return "A sound device couldn't be opened. Try turning the microphone off under Settings, Clipping.";
        }
        return "The recorder keeps stopping. Savefile Pocket tries again every minute; the details are under Settings, About, Service log.";
    }

    private void StopCore()
    {
        _generation++;
        var p = _process;
        _process = null;
        if (p == null)
        {
            return;
        }
        try
        {
            // SIGINT ends the replay buffer without saving anything.
            if (!p.HasExited && (kill(p.Id, SIGINT) != 0 || !p.WaitForExit(4000)))
            {
                p.Kill(entireProcessTree: true);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        p.Dispose();
        TryDelete(PidFile);
    }

    /// <summary>A recorder left behind by a crash would keep recording with nobody to stop it.</summary>
    private void KillStale()
    {
        try
        {
            if (File.Exists(PidFile) && int.TryParse(File.ReadAllText(PidFile).Trim(), out var pid))
            {
                using var old = Process.GetProcessById(pid);
                if (old.ProcessName.StartsWith("gpu-screen-rec", StringComparison.Ordinal))
                {
                    old.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
        }
        TryDelete(PidFile);
    }

    // ---------------------------------------------------------------- saving

    /// <summary>The game in front, as a folder name ("Other" when it isn't known).</summary>
    private uint _gameApp;

    private string GameNow()
    {
        var app = GameNames.CurrentApp(_paths.Home);
        _gameApp = app?.Id ?? 0;
        return ClipLibrary.SafeName(app?.Name ?? ClipLibrary.Other);
    }

    public async Task<string?> SaveClipAsync()
    {
        if (State != "recording" || _process is not { } p)
        {
            AppLog.Info($"clip asked for, but the recorder is {State}");
            Sound(false);
            return null;
        }
        if (DateTime.UtcNow - _lastSave < TimeSpan.FromSeconds(2))
        {
            return null;  // a held combo or a double press
        }
        _lastSave = DateTime.UtcNow;
        await _gate.WaitAsync();
        try
        {
            var replay = await ReplayFileAsync(p);
            if (replay == null || !File.Exists(replay))
            {
                AppLog.Warn("saving the clip failed: the recorder saved no replay");
                Sound(false);
                return null;
            }
            var game = GameNow();
            var dir = Path.Combine(_settings.ClipsDir, game);
            Directory.CreateDirectory(dir);
            GameArt.Remember(dir, _gameApp);
            var output = ClipLibrary.FreePath(dir, $"{(game == ClipLibrary.Other ? "Clip" : game)} {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".mp4");
            Move(replay, output);
            LastFile = output;
            ClipsSaved++;
            AppLog.Info($"clip saved: {output}");
            Sound(true);
            return output;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("saving the clip failed: " + e.Message);
            Error = "The clip couldn't be saved: " + e.Message;
            Sound(false);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Asks the recorder to write out its buffer; the file it wrote, or null. Call with the gate held.</summary>
    private async Task<string?> ReplayFileAsync(Process p)
    {
        var wait = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _replayWait = wait;
        if (kill(p.Id, SIGUSR1) != 0)
        {
            _replayWait = null;
            return null;
        }
        var done = await Task.WhenAny(wait.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        _replayWait = null;
        return done == wait.Task ? wait.Task.Result : null;
    }

    /// <summary>
    /// A screenshot out of the clip buffer: the newest frame the recorder already has. Used when a
    /// second capture of the screen doesn't answer, which is what happens in Game Mode on some devices.
    /// </summary>
    private async Task<bool> ShotFromBufferAsync(string output)
    {
        if (State != "recording" || _process is not { } p || MediaTools.Ffmpeg is not { } ffmpeg)
        {
            return false;
        }
        await _gate.WaitAsync();
        string? replay = null;
        try
        {
            replay = await ReplayFileAsync(p);
            if (replay == null || !File.Exists(replay))
            {
                return false;
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            // The last frame: start a second before the end and keep overwriting one picture.
            var r = await MediaTools.RunAsync(ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-y", "-sseof", "-1", "-i", replay, "-map", "0:v:0", "-update", "1", "-q:v", "1", "-f", "image2", output], cts.Token);
            return r.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            if (replay != null)
            {
                TryDelete(replay);
            }
            _gate.Release();
        }
    }

    private bool _shotsFromBuffer;
    private bool _directShotsFast;
    /// <summary>A screenshot that takes longer than this shows a later moment than the press.</summary>
    private static readonly TimeSpan SlowShot = TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("SAVEFILE_POCKET_SLOW_SHOT") is { } v && double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var sec) ? sec : 0.7);
    private bool _noGamescopeShots;

    /// <summary>
    /// A screenshot from gamescope itself (Game Mode): the picture it composites, at full size and without
    /// video compression. gamescope writes a PNG a moment after being asked; it is then saved as a JPEG.
    /// </summary>
    private async Task<bool> ShotFromGamescopeAsync(string? screen, string output)
    {
        const string prefix = "wayland gamescope-";
        if (_noGamescopeShots || screen == null || !screen.StartsWith(prefix, StringComparison.Ordinal)
            || MediaTools.Find("gamescopectl") is not { } ctl || MediaTools.Ffmpeg is not { } ffmpeg)
        {
            return false;
        }
        Environment.SetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY", screen["wayland ".Length..]);
        Directory.CreateDirectory(_paths.Runtime);
        var png = Path.Combine(_paths.Runtime, $"shot-{Guid.NewGuid():N}.png");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var asked = await MediaTools.RunAsync(ctl, ["screenshot", png], cts.Token);
            if (asked.ExitCode != 0)
            {
                return false;
            }
            // Written on gamescope's next frame: wait until the file is there and has stopped growing.
            long last = -1;
            var ready = false;
            for (var i = 0; i < 30 && !ready; i++)
            {
                await Task.Delay(100, cts.Token);
                var size = File.Exists(png) ? new FileInfo(png).Length : 0;
                ready = size > 0 && size == last;
                last = size;
            }
            if (!ready)
            {
                _noGamescopeShots = true;
                AppLog.Info("gamescope didn't write a screenshot; not asking it again");
                return false;
            }
            var r = await MediaTools.RunAsync(ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-y", "-i", png, "-frames:v", "1", "-update", "1", "-pix_fmt", "yuvj444p", "-q:v", "1", "-f", "image2", output], cts.Token);
            return r.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            TryDelete(png);
        }
    }

    public async Task<string?> ScreenshotAsync()
    {
        var screen = Recorder.PointAtScreen();
        var info = _info ?? await Recorder.FindAsync(_paths);
        if (info is not { Granted: true })
        {
            Sound(false);
            return null;
        }
        try
        {
            var game = GameNow();
            var dir = Path.Combine(_settings.ShotsDir, game);
            Directory.CreateDirectory(dir);
            GameArt.Remember(dir, _gameApp);
            var output = ClipLibrary.FreePath(dir, $"{(game == ClipLibrary.Other ? "Screenshot" : game)} {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".jpg");
            var tmp = Path.Combine(dir, "." + Path.GetFileName(output));
            var why = "";
            var from = "gamescope";
            var ok = await ShotFromGamescopeAsync(screen, tmp);
            if (!ok)
            {
                TryDelete(tmp);
                from = "the recorder";
            }
            if (!ok && !_shotsFromBuffer)
            {
                // The recorder starts a second capture for this, which takes a moment and on some setups
                // seconds. The first time, the newest frame of the clip buffer is fetched alongside it:
                // whichever is the picture of the press, not of a few seconds later, is kept.
                var tmpBuffer = tmp + ".buffer.jpg";
                var buffer = _directShotsFast ? null : ShotFromBufferAsync(tmpBuffer);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var args = Recorder.ScreenshotArguments(tmp);
                if (info.Has("-q"))
                {
                    args.InsertRange(args.Count - 2, ["-q", "very_high"]);
                }
                var direct = Task.Run(async () =>
                {
                    try
                    {
                        var r = await MediaTools.RunAsync(info.Path, args, cts.Token);
                        return File.Exists(tmp) && new FileInfo(tmp).Length > 0 && r.ExitCode == 0 ? "" : MediaTools.LastLine(r.StdErr) is { Length: > 0 } line ? line : "no picture";
                    }
                    catch (OperationCanceledException)
                    {
                        return "the recorder didn't answer";
                    }
                });
                var quick = await Task.WhenAny(direct, Task.Delay(SlowShot)) == direct;
                var buffered = buffer != null && await buffer;
                if (quick || !buffered)
                {
                    why = await direct;
                    ok = why.Length == 0;
                    if (ok && quick)
                    {
                        _directShotsFast = true;
                    }
                    else if (ok && _directShotsFast)
                    {
                        _directShotsFast = false;  // it got slow: compare again next time
                    }
                    if (!ok && buffer == null)
                    {
                        _directShotsFast = false;
                        buffered = await ShotFromBufferAsync(tmpBuffer);
                    }
                    if (!ok && buffered)
                    {
                        TryDelete(tmp);
                        File.Move(tmpBuffer, tmp);
                        ok = true;
                        from = "the clip buffer";
                        _shotsFromBuffer = true;
                        AppLog.Info($"screenshots come from the clip buffer from now on ({why})");
                    }
                }
                else
                {
                    // The buffer had the picture long before the second capture: use it, now and from here on.
                    cts.Cancel();
                    await direct;
                    TryDelete(tmp);
                    File.Move(tmpBuffer, tmp);
                    ok = true;
                    from = "the clip buffer";
                    _shotsFromBuffer = true;
                    AppLog.Info($"screenshots come from the clip buffer from now on (the recorder needed more than {SlowShot.TotalSeconds:0.#} s for one)");
                }
                TryDelete(tmpBuffer);
            }
            else if (!ok)
            {
                from = "the clip buffer";
                ok = await ShotFromBufferAsync(tmp);
            }
            if (!ok)
            {
                TryDelete(tmp);
                AppLog.Warn("screenshot failed: " + (why.Length > 0 ? why : "no picture came out of the clip buffer"));
                Sound(false);
                return null;
            }
            File.Move(tmp, output);
            LastFile = output;
            AppLog.Info($"screenshot saved: {output} (from {from})");
            Sound(true, shot: true);
            return output;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("screenshot failed: " + e.Message);
            Sound(false);
            return null;
        }
    }

    /// <summary>Rename when on the same drive, copy when the clips folder is on another (an SD card).</summary>
    private static void Move(string from, string to)
    {
        try
        {
            File.Move(from, to);
        }
        catch (IOException)
        {
            var part = to + ".part";
            File.Copy(from, part, overwrite: true);
            File.Move(part, to);
            TryDelete(from);
        }
    }

    /// <summary>
    /// The save jingle (or a low double note when it failed): there are no notifications in Game
    /// Mode, so this is how you know. Played by PipeWire's or PulseAudio's own player.
    /// </summary>
    private void Sound(bool ok, bool shot = false)
    {
        if (Cfg.SaveRumble)
        {
            Rumble.Play(ok ? (shot ? 1 : 2) : 3);
        }
        if (!Cfg.SaveSound)
        {
            return;
        }
        var name = ok ? (shot ? "shot" : "save-" + Cfg.SaveSoundStyle) : "fail";
        var dir = MediaTools.ToolsDir is { } t ? Path.Combine(Path.GetDirectoryName(t)!, "sounds") : null;
        var file = dir == null ? null : Path.Combine(dir, name + ".wav");
        if (file == null || !File.Exists(file))
        {
            file = dir == null ? null : Path.Combine(dir, "save-crystal.wav");
        }
        if (file == null || !File.Exists(file))
        {
            return;
        }
        var gain = PocketSettings.SoundGain(Cfg.SaveSoundVolume);
        if (gain <= 0)
        {
            return;
        }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var player in new[] { "pw-play", "paplay", "aplay" })
        {
            if (MediaTools.Find(player) is { } exe)
            {
                try
                {
                    var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
                    if (player == "pw-play")
                    {
                        psi.ArgumentList.Add("--volume=" + gain.ToString("0.###", inv));
                    }
                    else if (player == "paplay")
                    {
                        // PulseAudio's volume is on a cubic scale: 65536 is full.
                        psi.ArgumentList.Add("--volume=" + ((int)(Math.Cbrt(gain) * 65536)).ToString(inv));
                    }
                    psi.ArgumentList.Add(file);
                    using var p = Process.Start(psi);
                    return;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }
        }
    }

    // ---------------------------------------------------------------- state

    private void Set(string state, string error)
    {
        State = state;
        Error = error;
        if (state != "error")
        {
            Detail = "";
        }
    }

    public ServiceStatus Status(string result = "") => new()
    {
        State = State,
        Error = Error,
        Detail = Detail.Length == 0 && _safe ? _safeNote : Detail,
        Version = Pocket.Core.Updates.AppUpdater.DisplayVersion(Pocket.Core.Updates.AppUpdater.CurrentAppVersion(), Pocket.Core.Updates.AppUpdater.CurrentAppTestBuild()),
        Recorder = _info == null ? "" : $"{_info.Version} ({_info.Source})",
        LastFile = LastFile,
        Result = result,
        Pads = _input?.Pads ?? 0,
        Keyboards = _input?.Keyboards ?? 0,
        KeyboardsBlocked = _input?.KeyboardsBlocked ?? false,
        ClipsSaved = ClipsSaved,
        Pid = Environment.ProcessId,
    };

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        _input?.Dispose();
        StopCore();
        try
        {
            if (Directory.Exists(ReplayDir))
            {
                Directory.Delete(ReplayDir, true);
            }
        }
        catch (IOException)
        {
        }
    }
}

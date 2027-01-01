using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Cnema.Services;

/// <summary>
/// Background clipping on Linux Wayland and in gamescope (Steam Game Mode), where ffmpeg's x11grab can't see
/// the screen. gpu-screen-recorder runs as a child process in replay mode and encodes on the GPU (NVENC on
/// NVIDIA, VA-API on AMD and Intel); it keeps the replay buffer itself, in memory.
///
/// How the features map onto it (the ffmpeg backend's segment buffer isn't there):
/// <list type="bullet">
/// <item>Save clip: SIGUSR1 saves the whole replay, then ffmpeg cuts the last N seconds out of it (stream copy).</item>
/// <item>Session: SIGRTMIN starts and stops a regular recording from the same encoder (-ro), saved as one file.</item>
/// <item>Bookmarks: remembered as offsets and written as chapters when the session file is finished.</item>
/// <item>Crash safety: the session is recorded as Matroska, which stays readable when cut short.</item>
/// </list>
/// Nothing runs beside it: no helper, no root. On Plasma the desktop's screen picker shows the first time, and
/// its restore token (kept in the data folder) brings the same screen back without asking after that.
/// </summary>
public sealed class GsrCapture : ICaptureBackend
{
    private readonly SettingsStore _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _log = new();
    private readonly CancellationTokenSource _quitting = new();
    private Process? _process;
    private GsrInfo? _info;
    private int _generation;
    private int _restarts;
    private DateTime _startedAt;
    private Timer? _alive;
    private string? _runningSignature;
    private bool _portal;
    /// <summary>The note asking to pick a screen is showing; it goes once frames arrive.</summary>
    private bool _pickerNote;

    public ClipState State { get; private set; } = ClipState.Off;
    public string? Error { get; private set; }
    public string? ErrorDetail { get; private set; }
    public string? CaptureMode { get; private set; }
    public string? Encoder { get; private set; }
    public CodecOption? Codec { get; private set; }
    public string? CaptureNote { get; private set; }
    public string? CameraNote { get; private set; }
    public string? SystemAudioMode => null;
    public string? ActiveGame { get; set; }

    public event Action? Changed;
    public event Action<string, int>? ClipSaved;
    public event Action<string, IReadOnlyList<long>>? SessionSaved;

    public GsrCapture(SettingsStore settings) => _settings = settings;

    private ClipSettings Cfg => _settings.Current.Clip.For(ActiveGame);

    /// <summary>Next to the ffmpeg segment buffer, in the user's cache folder.</summary>
    internal static string Root => Path.Combine(Path.GetDirectoryName(AppPaths.ClipBufferDir) ?? AppPaths.ClipBufferDir, "gsr");
    private static string ReplayDir => Path.Combine(Root, "replay");
    private static string SessionDir => Path.Combine(Root, "session");
    private static string MarkerFile => Path.Combine(Root, "session.json");
    private static string PidFile => Path.Combine(AppPaths.DataDir, "capture-gsr.pid");
    /// <summary>The desktop portal's restore token: the screen picked once, remembered.</summary>
    internal static string TokenFile => Path.Combine(AppPaths.DataDir, "portal-restore-token");

    // ---------------------------------------------------------------- start / stop

    public async Task ApplyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var signature = Signature(Cfg);
            if (Cfg.Enabled && State is (ClipState.Recording or ClipState.Starting) && signature == _runningSignature) return;
            _runningSignature = Cfg.Enabled ? signature : null;
            await FinishSessionCoreAsync();
            StopCore();
            _restarts = 0;
            CaptureNote = null;
            CameraNote = null;
            if (Cfg.Enabled) await StartCoreAsync();
            else Set(ClipState.Off, null);
        }
        catch (Exception ex)
        {
            Log.Error("Starting gpu-screen-recorder failed", ex);
            _runningSignature = null;
            Set(ClipState.Error, T("Capture could not start: ") + ex.Message);
        }
        finally { _gate.Release(); }
    }

    private static string Signature(ClipSettings c) => string.Join("|",
        c.Fps, c.Height, c.BitrateMbps, c.AudioBitrateKbps, c.Codec, c.HardwareEncoder, c.Screen,
        c.Audio1, c.Audio2, c.Camera, c.CameraCorner, c.CameraSize, c.SeparateTracks, c.BufferSeconds, c.Backend);

    private async Task StartCoreAsync()
    {
        Set(ClipState.Starting, null);
        _info = await GsrInfo.FindAsync();
        if (_info is null)
        {
            // Never fall back to x11grab here: on Wayland it records a black picture.
            Set(ClipState.Error, CaptureBackends.MissingGsrMessage);
            return;
        }
        if (ToolLocator.Ffmpeg is null)
        {
            Set(ClipState.Error, T("Saving clips needs ffmpeg, which wasn't found. Install ffmpeg from your distribution."));
            return;
        }

        KillStale();
        await RecoverCoreAsync(); // a session the last run never finished
        try { if (Directory.Exists(ReplayDir)) Directory.Delete(ReplayDir, true); } catch { /* leftovers are harmless */ }
        Directory.CreateDirectory(ReplayDir);
        Directory.CreateDirectory(SessionDir);
        Directory.CreateDirectory(AppPaths.DataDir);

        var cfg = Cfg;
        var session = CaptureBackends.CurrentSession;
        _portal = CaptureBackends.UsesPortal(session);
        string? monitor = null;
        if (!_portal && cfg.Screen > 0)
        {
            var monitors = await _info.ListMonitorsAsync();
            if (cfg.Screen < monitors.Count) monitor = monitors[cfg.Screen];
        }
        string? camera = null;
        if (!string.IsNullOrWhiteSpace(cfg.Camera))
        {
            if (!_info.Camera)
                CameraNote = T("This version of gpu-screen-recorder can't record a webcam, so clips are recorded without it.");
            else if (!File.Exists(CaptureProbe.CameraInput(cfg.Camera)))
                CameraNote = F("{0} isn't connected, so clips are recorded without the camera.", cfg.Camera);
            else camera = cfg.Camera;
        }
        if (!_info.Has("-ro"))
            CaptureNote = F("This gpu-screen-recorder ({0}) is too old to record sessions next to the replay buffer. Update it to record sessions.", _info.Version);

        var plan = new GsrPlan(cfg, session, _info, ReplayDir, SessionDir, TokenFile, monitor, camera);
        var args = GsrCommand.BuildArguments(plan);
        var codec = GsrCommand.CodecFor(cfg);
        Codec = new CodecOption(codec, "gpu-screen-recorder " + codec, cfg.HardwareEncoder);
        Encoder = Codec.Encoder + (cfg.HardwareEncoder ? " (GPU)" : " (CPU)");
        CaptureMode = "gsr " + (_portal ? "portal" : monitor ?? "screen");

        var psi = new ProcessStartInfo(_info.Path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Log.Info($"Capture starting: {CaptureMode}, {codec}, {cfg.Fps} fps, {(cfg.Height > 0 ? cfg.Height + "p" : "native")}, {cfg.BitrateMbps} Mbps: gpu-screen-recorder {string.Join(' ', args)}");

        var generation = ++_generation;
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        lock (_log) _log.Clear();
        p.ErrorDataReceived += (_, e) => OnStdErr(generation, e.Data);
        p.OutputDataReceived += (_, e) => OnStdOut(e.Data);
        p.Exited += (_, _) => OnExited(generation);
        try
        {
            p.Start();
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
        }
        catch (Exception ex)
        {
            Set(ClipState.Error, T("Could not start capture: ") + ex.Message);
            return;
        }
        _process = p;
        _startedAt = DateTime.UtcNow;
        try { File.WriteAllText(PidFile, p.Id.ToString(CultureInfo.InvariantCulture)); } catch { /* best effort */ }
        if (_portal && !File.Exists(TokenFile))
        {
            CaptureNote = T("Pick the screen to record in the window your desktop opened. Savefile remembers it for next time.");
            _pickerNote = true;
            Changed?.Invoke();
        }
        // Without the fps lines (an older version, or -v off), a capture that's still running after a few seconds counts.
        _alive = new Timer(_ =>
        {
            if (generation == _generation && State == ClipState.Starting && !_portal && DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(6))
                MarkRecording(generation);
        }, null, 1000, 1000);
    }

    private void MarkRecording(int generation)
    {
        if (generation != _generation || State != ClipState.Starting) return;
        if (_pickerNote) { CaptureNote = null; _pickerNote = false; }
        Set(ClipState.Recording, null);
    }

    private void OnStdErr(int generation, string? line)
    {
        if (line is null) return;
        // "update fps: 60, damage fps: 60" every second once frames flow: recording for real.
        if (line.Contains("update fps:", StringComparison.Ordinal))
        {
            if (State == ClipState.Starting) MarkRecording(generation);
            return;
        }
        lock (_log)
        {
            _log.Enqueue(line);
            while (_log.Count > 20) _log.Dequeue();
        }
    }

    private TaskCompletionSource<string?>? _replayWait;
    private TaskCompletionSource<string?>? _sessionWait;

    /// <summary>gpu-screen-recorder prints the path of each file it finished saving on stdout.</summary>
    private void OnStdOut(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        line = line.Trim();
        if (line.StartsWith("gsr error", StringComparison.OrdinalIgnoreCase))
        {
            Log.Warn($"gpu-screen-recorder: {line}");
            if (line.Contains("replay", StringComparison.OrdinalIgnoreCase)) _replayWait?.TrySetResult(null);
            else _sessionWait?.TrySetResult(null);
            return;
        }
        if (!Path.IsPathRooted(line)) return;
        if (IsUnder(line, ReplayDir)) _replayWait?.TrySetResult(line);
        else if (IsUnder(line, SessionDir)) _sessionWait?.TrySetResult(line);
    }

    private static bool IsUnder(string path, string dir) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private void OnExited(int generation)
    {
        if (generation != _generation) return; // stopped on purpose
        string detail;
        lock (_log) detail = string.Join(" | ", _log.Select(l => l.Trim()).Where(l => l.Length > 0));
        var ranFor = DateTime.UtcNow - _startedAt;
        Log.Warn($"gpu-screen-recorder exited after {ranFor.TotalSeconds:0} s: {detail}");
        _alive?.Dispose();
        _alive = null;
        var dead = _process;
        _process = null;
        try { dead?.Dispose(); } catch { /* gone */ }
        // A session that was running is kept: the recorder died, the recording up to here is on disk.
        if (_sessionStart is not null) _ = Task.Run(SaveCutShortSessionAsync);

        var d = detail.ToLowerInvariant();
        var cancelled = d.Contains("canceled by the user") || d.Contains("cancelled by the user");
        if (cancelled)
        {
            // Closing the picker means "no": don't open it again and again.
            SetError(T("The screen picker was closed without picking a screen. Switch clipping off and on to pick one."), detail);
            return;
        }
        if (ranFor > TimeSpan.FromMinutes(2)) _restarts = 0;
        if (Cfg.Enabled && _restarts < MaxRestarts && !IsPermanent(d))
        {
            _restarts++;
            var delay = ranFor < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(2 * _restarts) : TimeSpan.FromSeconds(3);
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay);
                await RestartAsync(generation);
            });
            Set(ClipState.Starting, null);
            return;
        }
        SetError(FriendlyError(detail), detail);
    }

    private const int MaxRestarts = 4;

    /// <summary>Failures that another try won't fix.</summary>
    private static bool IsPermanent(string d) =>
        d.Contains("doesn't support desktop portal") || d.Contains("not found in path") || d.Contains("invalid") ||
        d.Contains("expected") || d.Contains("unknown option") || d.Contains("usage:");

    /// <summary>Plain words for gpu-screen-recorder's last lines; the raw lines go to the diagnostics.</summary>
    public static string FriendlyError(string detail)
    {
        var d = detail.ToLowerInvariant();
        string why;
        if (d.Contains("no space left"))
            why = T("The drive is full. Free up some space.");
        else if (d.Contains("desktop portal") || d.Contains("portal_setup") || d.Contains("pipewire"))
            why = T("The desktop's screen sharing (xdg-desktop-portal with PipeWire) didn't work. Check that xdg-desktop-portal and your desktop's portal package (xdg-desktop-portal-kde on Plasma) are installed.");
        else if (d.Contains("gsr-kms-server") || d.Contains("kms"))
            why = T("gpu-screen-recorder couldn't read the monitor directly. Reinstall the gpu-screen-recorder package so its gsr-kms-server helper gets its permission back.");
        else if (d.Contains("encoder") || d.Contains("nvenc") || d.Contains("vaapi") || d.Contains("codec"))
            why = T("The graphics card's video encoder wouldn't start. Update the graphics driver, or pick another format or software encoding under Settings › Clipping.");
        else if (d.Contains("audio") || d.Contains("pulse"))
            why = T("A sound device couldn't be opened. Check that it's plugged in, or pick another one under Settings › Clipping.");
        else
            why = T("Capture kept stopping, even after Savefile tried again a few times.");
        return why + " " + T("Switch clipping off and on to try again.");
    }

    private async Task RestartAsync(int generation)
    {
        await _gate.WaitAsync();
        try { if (generation == _generation && Cfg.Enabled) await StartCoreAsync(); }
        catch (Exception ex)
        {
            Log.Error("Restarting gpu-screen-recorder failed", ex);
            Set(ClipState.Error, T("Capture stopped unexpectedly."));
        }
        finally { _gate.Release(); }
    }

    private void StopCore()
    {
        _generation++;
        _alive?.Dispose();
        _alive = null;
        var p = _process;
        _process = null;
        if (p is null) return;
        try
        {
            // SIGINT stops the replay buffer without saving anything.
            if (!p.HasExited && (!LinuxSignals.Send(p.Id, LinuxSignals.SIGINT) || !p.WaitForExit(5000)))
                p.Kill(entireProcessTree: true);
        }
        catch { try { p.Kill(entireProcessTree: true); } catch { /* gone */ } }
        p.Dispose();
        try { File.Delete(PidFile); } catch { /* best effort */ }
    }

    /// <summary>A recorder left behind by a crash keeps recording with nobody to stop it.</summary>
    private static void KillStale()
    {
        try
        {
            if (File.Exists(PidFile) && int.TryParse(File.ReadAllText(PidFile).Trim(), out var pid))
            {
                using var old = Process.GetProcessById(pid);
                if (old.ProcessName.StartsWith("gpu-screen-rec", StringComparison.Ordinal)) old.Kill(entireProcessTree: true);
            }
        }
        catch { /* not running */ }
        try { File.Delete(PidFile); } catch { /* best effort */ }
    }

    // ---------------------------------------------------------------- clips

    public async Task<string?> SaveClipAsync(string? label = null, int? seconds = null)
    {
        var length = seconds ?? Cfg.Seconds;
        if (State != ClipState.Recording || _process is not { } p) return null;
        await _gate.WaitAsync();
        try
        {
            var replay = await SignalAndWaitAsync(p, LinuxSignals.SIGUSR1, ReplayDir, w => _replayWait = w, TimeSpan.FromSeconds(30));
            if (replay is null)
            {
                Log.Warn("Saving the clip failed: gpu-screen-recorder saved no replay");
                return null;
            }
            var folder = Cfg.ResolvedFolder;
            Directory.CreateDirectory(folder);
            var stamp = $"{SafeName(label ?? "Clip")} {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
            var output = Path.Combine(folder, stamp + ".mp4");
            for (var n = 2; File.Exists(output); n++) output = Path.Combine(folder, $"{stamp} ({n}).mp4");
            // The replay holds the whole buffer: keep its last N seconds (from the keyframe before, no re-encode).
            var partial = Path.Combine(ReplayDir, "saving.mp4");
            var args = new List<string>
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-sseof", "-" + Math.Max(1, length).ToString(CultureInfo.InvariantCulture), "-i", replay,
                "-map", "0", "-c", "copy", "-movflags", "+faststart",
            };
            if (Codec?.Codec == "hevc") args.AddRange(new[] { "-tag:v", "hvc1" });
            args.AddRange(new[] { "-f", "mp4", partial });
            var r = await ProcessRunner.RunAsync(ToolLocator.Ffmpeg!, args);
            try { File.Delete(replay); } catch { /* cache */ }
            if (r.ExitCode != 0 || !File.Exists(partial) || new FileInfo(partial).Length == 0)
            {
                try { File.Delete(partial); } catch { /* nothing written */ }
                Log.Warn($"Saving the clip failed: {r.StdErr}");
                return null;
            }
            File.Move(partial, output, overwrite: false);
            ClipSaved?.Invoke(output, length);
            return output;
        }
        catch (Exception ex)
        {
            Log.Warn($"Saving the clip failed: {ex.Message}");
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> SaveLastFrameAsync(string output)
    {
        if (State != ClipState.Recording || _process is not { } p || ToolLocator.Ffmpeg is not { } ffmpeg) return false;
        await _gate.WaitAsync();
        string? replay = null;
        try
        {
            replay = await SignalAndWaitAsync(p, LinuxSignals.SIGUSR1, ReplayDir, w => _replayWait = w, TimeSpan.FromSeconds(30));
            if (replay is null || !File.Exists(replay)) return false;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            // Starts a second before the end and keeps overwriting one picture: what's left is the last frame.
            var r = await ProcessRunner.RunAsync(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y", "-sseof", "-1", "-i", replay,
                "-map", "0:v:0", "-update", "1", "-q:v", "1", "-f", "image2", output,
            }, ct: limit.Token);
            return r.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            if (replay is not null) try { File.Delete(replay); } catch { /* cache */ }
            _gate.Release();
        }
    }

    /// <summary>
    /// Sends <paramref name="signal"/> and waits for the file it makes: the path printed on stdout, or (older
    /// versions) the newest file that appears in <paramref name="dir"/> and stops growing.
    /// </summary>
    private async Task<string?> SignalAndWaitAsync(Process p, int signal, string dir, Action<TaskCompletionSource<string?>?> setWait, TimeSpan timeout)
    {
        var wait = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        setWait(wait);
        var before = Directory.Exists(dir) ? Directory.GetFiles(dir).ToHashSet() : new HashSet<string>();
        try
        {
            if (!LinuxSignals.Send(p.Id, signal)) return null;
            var until = DateTime.UtcNow + timeout;
            string? candidate = null;
            long lastSize = -1;
            while (DateTime.UtcNow < until)
            {
                if (wait.Task.IsCompleted) return await wait.Task;
                if (p.HasExited) return null;
                await Task.Delay(250);
                var fresh = Directory.GetFiles(dir).Where(f => !before.Contains(f) && !f.EndsWith(".part") && !f.EndsWith("saving.mp4"))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (fresh is null) continue;
                var size = new FileInfo(fresh).Length;
                if (fresh == candidate && size == lastSize && size > 0 && DateTime.UtcNow - File.GetLastWriteTimeUtc(fresh) > TimeSpan.FromSeconds(2))
                    return fresh;
                candidate = fresh;
                lastSize = size;
            }
            return null;
        }
        finally { setWait(null); }
    }

    private static string SafeName(string text)
    {
        var name = string.Join("_", text.Split(Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' }).ToArray())).Trim();
        return name.Length == 0 ? "Clip" : name;
    }

    // ---------------------------------------------------------------- sessions

    private DateTime? _sessionStart;
    private string? _sessionLabel;
    private readonly List<long> _bookmarks = new();

    public bool IsSession => _sessionStart is not null;
    public TimeSpan SessionElapsed => _sessionStart is { } s ? DateTime.UtcNow - s : TimeSpan.Zero;
    public int BookmarkCount { get { lock (_bookmarks) return _bookmarks.Count; } }

    private sealed record SessionMarker(string? Label, DateTime StartedUtc, List<long>? Bookmarks, string? Codec);

    public bool StartSession(string? label)
    {
        if (State != ClipState.Recording || IsSession || _process is not { } p || _info?.Has("-ro") != true) return false;
        try { foreach (var old in Directory.GetFiles(SessionDir)) File.Delete(old); } catch { /* nothing there */ }
        if (!LinuxSignals.Send(p.Id, LinuxSignals.SigRtMin)) return false;
        _sessionStart = DateTime.UtcNow;
        _sessionLabel = label;
        lock (_bookmarks) _bookmarks.Clear();
        WriteMarker();
        Log.Info("Session recording started (gpu-screen-recorder)");
        Changed?.Invoke();
        return true;
    }

    public TimeSpan? AddBookmark()
    {
        if (_sessionStart is not { } start) return null;
        var at = DateTime.UtcNow - start;
        lock (_bookmarks) _bookmarks.Add((long)at.TotalMilliseconds);
        WriteMarker();
        Changed?.Invoke();
        return at;
    }

    public async Task<string?> StopSessionAsync()
    {
        await _gate.WaitAsync();
        try { return await FinishSessionCoreAsync(); }
        finally { _gate.Release(); }
    }

    /// <summary>Stops the session recording and finishes the file. The caller holds the gate.</summary>
    private async Task<string?> FinishSessionCoreAsync()
    {
        if (_sessionStart is not { } started) return null;
        List<long> marks;
        lock (_bookmarks) { marks = _bookmarks.ToList(); _bookmarks.Clear(); }
        var label = _sessionLabel;
        var duration = DateTime.UtcNow - started;
        _sessionStart = null;
        _sessionLabel = null;
        try
        {
            string? file = null;
            if (_process is { HasExited: false } p)
                file = await SignalAndWaitAsync(p, LinuxSignals.SigRtMin, SessionDir, w => _sessionWait = w, TimeSpan.FromSeconds(60));
            file ??= NewestSessionFile();
            if (file is null) { Log.Warn("Saving the session failed: gpu-screen-recorder saved no recording"); return null; }
            return await FinalizeAsync(file, new SessionMarker(label, started, marks, Codec?.Codec), (long)duration.TotalMilliseconds, recovered: false);
        }
        finally
        {
            DeleteMarker();
            Changed?.Invoke();
        }
    }

    private async Task SaveCutShortSessionAsync()
    {
        await _gate.WaitAsync();
        try { await FinishSessionCoreAsync(); }
        catch (Exception ex) { Log.Warn($"Saving a cut-short session failed: {ex.Message}"); }
        finally { _gate.Release(); }
    }

    private static string? NewestSessionFile() => Directory.Exists(SessionDir)
        ? Directory.GetFiles(SessionDir).Where(f => new FileInfo(f).Length > 0).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
        : null;

    /// <summary>
    /// Remuxes the recorded Matroska file into an .mp4 in the clips folder, with the bookmarks as chapters.
    /// Written next to its destination under a name the library ignores, then moved into place.
    /// </summary>
    private async Task<string?> FinalizeAsync(string file, SessionMarker session, long durationMs, bool recovered)
    {
        string? meta = null;
        try
        {
            var folder = Cfg.ResolvedFolder;
            Directory.CreateDirectory(folder);
            var name = SafeName(session.Label is null ? "Session" : session.Label + " session");
            if (recovered) name += " (" + T("recovered") + ")";
            var stamp = $"{name} {session.StartedUtc.ToLocalTime():yyyy-MM-dd HH-mm-ss}";
            var output = Path.Combine(folder, stamp + ".mp4");
            for (var n = 2; File.Exists(output); n++) output = Path.Combine(folder, $"{stamp} ({n}).mp4");
            var partial = output + ".part";
            var marks = session.Bookmarks ?? new List<long>();
            var chapters = Chapters.Enabled ? Chapters.FromBookmarks(marks, Math.Max(durationMs, 1000)) : Array.Empty<Chapter>();
            meta = chapters.Count > 1 ? Chapters.WriteMetadataFile(chapters) : null;
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
            if (recovered) args.AddRange(new[] { "-err_detect", "ignore_err", "-fflags", "+discardcorrupt+genpts" });
            args.AddRange(new[] { "-i", file });
            if (meta is not null) args.AddRange(new[] { "-i", meta });
            args.AddRange(new[] { "-map", "0", "-c", "copy", "-movflags", "+faststart" });
            if (meta is not null) args.AddRange(new[] { "-map_chapters", "1" });
            if (session.Codec == "hevc") args.AddRange(new[] { "-tag:v", "hvc1" });
            args.AddRange(new[] { "-f", "mp4", partial });
            ProcessResult r;
            try { r = await ProcessRunner.RunAsync(ToolLocator.Ffmpeg!, args, ct: _quitting.Token); }
            catch (OperationCanceledException)
            {
                try { File.Delete(partial); } catch { /* half written */ }
                WriteMarker(session); // saved at the next start instead
                Log.Info("Saving the session was stopped at quit; it will be recovered at the next start.");
                return null;
            }
            if (!File.Exists(partial) || new FileInfo(partial).Length == 0 || (r.ExitCode != 0 && !recovered))
            {
                try { File.Delete(partial); } catch { /* nothing written */ }
                Log.Warn($"Saving the session failed: {r.StdErr}");
                return null;
            }
            File.Move(partial, output, overwrite: false);
            try { File.Delete(file); } catch { /* cache */ }
            Log.Info($"Session {(recovered ? "recovered" : "saved")}: {durationMs / 1000} s, {marks.Count} bookmark(s)");
            SessionSaved?.Invoke(output, marks);
            return output;
        }
        catch (Exception ex)
        {
            Log.Warn($"Saving the session failed: {ex.Message}");
            return null;
        }
        finally { if (meta is not null) try { File.Delete(meta); } catch { /* temp */ } }
    }

    private void WriteMarker(SessionMarker? marker = null)
    {
        try
        {
            if (marker is null)
            {
                if (_sessionStart is not { } started) return;
                List<long> marks;
                lock (_bookmarks) marks = _bookmarks.ToList();
                marker = new SessionMarker(_sessionLabel, started, marks, Codec?.Codec);
            }
            Directory.CreateDirectory(Root);
            var tmp = MarkerFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(marker));
            File.Move(tmp, MarkerFile, overwrite: true);
        }
        catch (Exception ex) { Log.Warn($"Couldn't write the session marker: {ex.Message}"); }
    }

    private static void DeleteMarker()
    {
        try { File.Delete(MarkerFile); } catch { /* not there */ }
    }

    /// <summary>Saves a session an earlier run never finished (crash, power cut). The caller holds the gate.</summary>
    private async Task<string?> RecoverCoreAsync()
    {
        if (IsSession || !File.Exists(MarkerFile)) return null;
        SessionMarker? marker = null;
        try { marker = JsonSerializer.Deserialize<SessionMarker>(File.ReadAllText(MarkerFile)); }
        catch (Exception ex) { Log.Warn($"The session marker couldn't be read: {ex.Message}"); }
        DeleteMarker(); // one attempt only
        var file = NewestSessionFile();
        if (marker is null || file is null || !_settings.Current.Features.RecoverSessions) return null;
        Log.Info("Recovering a session that wasn't saved (gpu-screen-recorder)");
        var duration = (long)(File.GetLastWriteTimeUtc(file) - marker.StartedUtc).TotalMilliseconds;
        try { return await FinalizeAsync(file, marker, duration, recovered: true); }
        finally { Changed?.Invoke(); }
    }

    public async Task RecoverAtLaunchAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (State is ClipState.Starting or ClipState.Recording) return; // the start handles it
            KillStale();
            await RecoverCoreAsync();
        }
        finally { _gate.Release(); }
    }

    // ---------------------------------------------------------------- state

    private void Set(ClipState state, string? error)
    {
        State = state;
        Error = error;
        ErrorDetail = null;
        Changed?.Invoke();
    }

    private void SetError(string friendly, string detail)
    {
        State = ClipState.Error;
        Error = friendly;
        ErrorDetail = detail.Length > 0 ? detail : null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (IsSession)
        {
            try { if (!Task.Run(StopSessionAsync).Wait(TimeSpan.FromSeconds(60))) _quitting.Cancel(); }
            catch { /* shutting down */ }
        }
        StopCore();
        try { if (Directory.Exists(ReplayDir)) Directory.Delete(ReplayDir, true); } catch { /* cache */ }
    }
}

using Avalonia;
using Cnema.Services;

namespace Cnema;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest();
        if (args.Contains(VlcBootstrap.CacheFlag)) return VlcBootstrap.WriteCache();
        if (Array.IndexOf(args, "--selftest-models") is var mi and >= 0) return ModelSelfTest(args.Skip(mi + 1).FirstOrDefault());
        if (args.Contains("--selftest-shortcuts")) return ShortcutsSelfTest();
        if (args.Contains("--selftest-sound")) return SoundSelfTest();
        if (args.Contains("--selftest-capture")) return CaptureSelfTest(args.Contains("--break-ddagrab"), args.Contains("--system-audio"));
        if (Array.IndexOf(args, "--selftest-update") is var ui and >= 0 && ui + 1 < args.Length) return UpdateService.SelfTestInstallerUpdate(args[ui + 1]);
        // Linux: savefile status [--json], savefile <video>, savefile --edit <video> (see LaunchArgs).
        if (OperatingSystem.IsLinux() && LinuxLaunch(args) is { } exit) return exit;
        // savefile --save-clip / --bookmark / --toggle-session / --toggle-clipping: tell the running copy, then exit.
        if (SingleInstance.ParseAction(args) is { } action)
        {
            if (SingleInstance.Send(action)) return 0;
            Console.Error.WriteLine("Savefile isn't running. Start it first (for example: savefile --background).");
            return 1;
        }
        Log.HookUnhandled();
        Log.Info($"Cnema {UpdateService.CurrentText} starting on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        // Cnema can live in the tray: a second launch just brings the running copy forward.
        if (SingleInstance.SignalExisting()) return 0;
        // Updates come first: a start that never reached its window last time checks before any window code runs.
        EarlyUpdate.BeginStart();
        if (EarlyUpdate.LastStartFailed && EarlyUpdate.Recover(args.Contains(AutostartService.BackgroundFlag))) return 0;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// Linux command-line requests that don't start a window of their own. Returns the exit code, or null to start
    /// as usual (a video to open with no copy running: the new copy opens it once it's up).
    /// </summary>
    private static int? LinuxLaunch(string[] args)
    {
        var launch = LaunchArgs.Parse(args, Environment.CurrentDirectory);
        if (launch.Status)
        {
            // Never starts the window, and answers within about a second.
            var json = SingleInstance.QueryStatus(TimeSpan.FromMilliseconds(700)) ?? DesktopStatus.NotRunningJson;
            Console.WriteLine(launch.Json ? json : DesktopStatus.ToText(json));
            return 0;
        }
        if (launch.Error is { } error)
        {
            Console.Error.WriteLine(error);
            return 2;
        }
        if (launch.Path is not { } path) return null;
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"No such file: {path}");
            return 1;
        }
        // The running copy may be busy with another request for a moment: try twice before starting a new one.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (SingleInstance.SendOpen(path, launch.Edit)) return 0;
            Thread.Sleep(150);
        }
        return null;
    }

    /// <summary>
    /// Headless check of clipping on the CI runner: starts the rolling capture with settings any machine can
    /// run (software encoder, 720p30, no audio) and waits until segments arrive. With --break-ddagrab, Desktop
    /// Duplication is made to fail so the automatic switch to GDI capture is exercised too.
    /// </summary>
    private static int CaptureSelfTest(bool breakDdagrab, bool systemAudio = false)
    {
        if (OperatingSystem.IsLinux()) return LinuxCaptureSelfTest(Environment.GetCommandLineArgs());
        var settings = new SettingsStore();
        var clip = settings.Current.Clip;
        clip.Enabled = true;
        clip.HardwareEncoder = false;
        clip.Fps = 30;
        clip.Height = 720;
        clip.Audio1 = clip.Audio2 = clip.Camera = null;
        if (systemAudio) clip.Audio1 = CaptureProbe.SystemAudio;
        clip.Folder = Path.Combine(Path.GetTempPath(), "savefile-selftest-clips");
        clip.Profiles.Clear();
        FfmpegCapture.BreakDdagrabForTest = breakDdagrab;
        using var clips = new ClipService(settings);
        clips.ApplyAsync().GetAwaiter().GetResult();
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until && clips.State is not (ClipState.Recording or ClipState.Error or ClipState.Off))
            Thread.Sleep(500);
        Console.WriteLine($"capture: state={clips.State} mode={clips.CaptureMode} encoder={clips.Encoder}");
        if (clips.CaptureNote is { } note) Console.WriteLine($"note: {note}");
        if (clips.Error is { } error) Console.WriteLine($"error: {error}");
        if (clips.ErrorDetail is { } detail) Console.WriteLine($"ffmpeg: {detail}");
        var ok = clips.State == ClipState.Recording && (!breakDdagrab || !OperatingSystem.IsWindows() || clips.CaptureMode == "gdigrab");
        if (ok && systemAudio)
        {
            // Record a little, save a clip and check it carries a sound track.
            PlatformShell.PlayConfirmSound();
            Thread.Sleep(12_000);
            Console.WriteLine($"system audio: {clips.SystemAudioMode ?? "not started"}");
            var saved = clips.SaveClipAsync("Selftest", 5).GetAwaiter().GetResult();
            Console.WriteLine($"saved: {saved ?? "nothing"} state={clips.State}");
            var probe = saved is null || ToolLocator.Ffmpeg is not { } ff ? null
                : ProcessRunner.RunAsync(ff, new[] { "-hide_banner", "-i", saved }).GetAwaiter().GetResult().StdErr;
            var streams = probe?.Split('\n').Where(l => l.Contains("Stream #")).Select(l => l.Trim()).ToList() ?? new();
            foreach (var line in streams) Console.WriteLine($"  {line}");
            ok = streams.Any(l => l.Contains("Audio:")) && streams.Any(l => l.Contains("Video:"));
        }
        Console.WriteLine(ok ? "capture selftest OK" : "capture selftest FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Linux: plays a 4-second tone through Savefile's player and records the default output's monitor meanwhile,
    /// to prove videos have sound (with SAVEFILE_OWN_SOUND=1, through Savefile's own PulseAudio output).
    /// </summary>
    private static int SoundSelfTest()
    {
        VlcBootstrap.Initialize();
        Console.WriteLine($"libVLC sound outputs: {VlcBootstrap.AudioOutputs}; own output: {VlcBootstrap.OwnSound}; problem: {VlcBootstrap.SoundProblem ?? "-"}");
        if (VlcBootstrap.LibVLC is not { } vlc || ToolLocator.Ffmpeg is not { } ffmpeg) { Console.WriteLine("sound selftest FAILED: no libVLC or ffmpeg"); return 1; }
        var dir = Path.Combine(Path.GetTempPath(), "savefile-sound-test");
        Directory.CreateDirectory(dir);
        var tone = Path.Combine(dir, "tone.mp4");
        var heard = Path.Combine(dir, "heard.wav");
        ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
            "-f", "lavfi", "-i", "color=black:s=320x240:r=30:d=4", "-c:a", "aac", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-shortest", tone }).GetAwaiter().GetResult();
        var record = ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "pulse", "-i", "@DEFAULT_MONITOR@", "-t", "5", heard });
        Thread.Sleep(500);
        using (var media = new LibVLCSharp.Shared.Media(vlc, tone, LibVLCSharp.Shared.FromType.FromPath))
        using (var player = new LibVLCSharp.Shared.MediaPlayer(media))
        {
            media.AddOption(":no-video");
            PulseOut.Attach(player);
            player.Play();
            Thread.Sleep(4500);
            player.Stop();
        }
        record.GetAwaiter().GetResult();
        var r = ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-nostats", "-i", heard, "-af", "volumedetect", "-f", "null", "-" }).GetAwaiter().GetResult();
        var max = LinuxAudio.ParseMaxVolume(r.StdErr);
        Console.WriteLine($"heard: loudest {max?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "?"} dB");
        var ok = max is > -40;
        Console.WriteLine(ok ? "sound selftest OK" : "sound selftest FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Linux: starts the backend this session would use (or the one given with --backend ffmpeg|gsr), saves a
    /// 5-second clip and checks it with ffprobe: a video stream 720 pixels high (the screen must be at least that
    /// tall), pictures that aren't all black, and the audio tracks asked for (--audio: System audio and the default
    /// microphone as two separate tracks). With --session it also records a short session with a bookmark.
    /// </summary>
    private static int LinuxCaptureSelfTest(string[] args)
    {
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var settings = new SettingsStore();
        var clip = settings.Current.Clip;
        clip.Enabled = true;
        clip.Backend = Arg("--backend") ?? CaptureBackends.Auto;
        clip.HardwareEncoder = !args.Contains("--software");
        clip.Fps = 30;
        clip.Height = 720;
        clip.Seconds = 5;
        clip.Camera = null;
        var audio = args.Contains("--audio");
        clip.Audio1 = audio ? CaptureProbe.SystemAudio : null;
        clip.Audio2 = audio ? CaptureProbe.DefaultMicrophone : null;
        clip.SeparateTracks = true;
        clip.Folder = Path.Combine(Path.GetTempPath(), "savefile-selftest-clips");
        clip.Profiles.Clear();
        clip.ExtraHotkeys.Clear();
        settings.Current.Features.RecoverSessions = true;
        using var clips = new ClipService(settings);
        Console.WriteLine($"backend: {clips.Kind} ({clips.Choice.Reason}), session {clips.Choice.Session}");
        clips.ApplyAsync().GetAwaiter().GetResult();
        var until = DateTime.UtcNow.AddSeconds(120); // the portal picker may be showing
        while (DateTime.UtcNow < until && clips.State is not (ClipState.Recording or ClipState.Error or ClipState.Off))
            Thread.Sleep(500);
        Console.WriteLine($"capture: state={clips.State} mode={clips.CaptureMode} encoder={clips.Encoder}");
        if (clips.CaptureNote is { } note) Console.WriteLine($"note: {note}");
        if (clips.Error is { } error) Console.WriteLine($"error: {error}");
        if (clips.ErrorDetail is { } detail) Console.WriteLine($"detail: {detail}");
        if (clips.State != ClipState.Recording) { Console.WriteLine("capture selftest FAILED"); return 1; }

        Thread.Sleep(9_000);
        var saved = clips.SaveClipAsync("Selftest", 5).GetAwaiter().GetResult();
        Console.WriteLine($"saved: {saved ?? "nothing"}");
        var ok = saved is not null && CheckClip(saved, 720, audio ? 2 : 0, 4, 8);
        if (ok && args.Contains("--session"))
        {
            ok = clips.StartSession("Selftest");
            Thread.Sleep(3_000);
            clips.AddBookmark();
            Thread.Sleep(3_000);
            var session = clips.StopSessionAsync().GetAwaiter().GetResult();
            Console.WriteLine($"session: {session ?? "nothing"}");
            ok = ok && session is not null && CheckClip(session, 720, audio ? 2 : 0, 4, 30);
            if (session is not null)
            {
                var chapters = ProcessRunner.RunAsync(ToolLocator.Ffprobe ?? "ffprobe", new[] { "-v", "error", "-show_chapters", "-of", "csv=p=0", session }).GetAwaiter().GetResult();
                var count = chapters.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                Console.WriteLine($"  chapters: {count}");
                ok = ok && count == 2;
            }
        }
        Console.WriteLine(ok ? "capture selftest OK" : "capture selftest FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Linux Wayland: asks the desktop for the global shortcuts (the portal may show its confirmation dialog), then
    /// reports every press for 30 seconds. Shows whether the GlobalShortcuts portal works on this desktop.
    /// </summary>
    private static int ShortcutsSelfTest()
    {
        var presses = 0;
        GlobalShortcutsPortal.Activated += id => { presses++; Console.WriteLine($"pressed: {id}"); };
        GlobalShortcutsPortal.BindOnceAsync(GlobalShortcutsPortal.Trigger(true, true, false, false, "S")).GetAwaiter().GetResult();
        Console.WriteLine($"portal: {GlobalShortcutsPortal.Status}");
        if (!GlobalShortcutsPortal.Bound) return 1;
        var wait = Environment.GetEnvironmentVariable("SAVEFILE_SHORTCUT_WAIT") is { } w && int.TryParse(w, out var s) ? s : 30;
        Console.WriteLine($"Press the shortcuts now (waiting {wait} s)…");
        Thread.Sleep(TimeSpan.FromSeconds(wait));
        Console.WriteLine($"{presses} press(es) seen");
        GlobalShortcutsPortal.Close();
        return 0;
    }

    /// <summary>ffprobe checks of a saved clip: size, length, audio track count, and pictures that aren't black.</summary>
    private static bool CheckClip(string file, int height, int audioTracks, double minSeconds, double maxSeconds)
    {
        var ffprobe = ToolLocator.Ffprobe ?? "ffprobe";
        var r = ProcessRunner.RunAsync(ffprobe, new[] { "-v", "error", "-show_entries", "stream=codec_type,codec_name,width,height:format=duration", "-of", "default=nw=1", file })
            .GetAwaiter().GetResult();
        var lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var l in lines) Console.WriteLine($"  {l}");
        var videos = lines.Count(l => l == "codec_type=video");
        var audios = lines.Count(l => l == "codec_type=audio");
        var h = lines.Where(l => l.StartsWith("height=")).Select(l => int.TryParse(l[7..], out var v) ? v : 0).FirstOrDefault();
        var duration = lines.Where(l => l.StartsWith("duration=")).Select(l => double.TryParse(l[9..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0).FirstOrDefault();
        // Average brightness of every frame: a black capture (the classic Wayland x11grab failure) stays near 16.
        var stats = ProcessRunner.RunAsync(ToolLocator.Ffmpeg ?? "ffmpeg", new[] { "-hide_banner", "-i", file, "-an", "-vf", "signalstats,metadata=print:key=lavfi.signalstats.YMAX", "-f", "null", "-" })
            .GetAwaiter().GetResult();
        var ymax = System.Text.RegularExpressions.Regex.Matches(stats.StdErr, @"YMAX=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        var lit = ymax.Count(y => y > 40);
        Console.WriteLine($"  check: {videos} video ({h} px high), {audios} audio, {duration:0.0} s, {lit}/{ymax.Count} frames not black");
        return videos == 1 && h == height && audios == audioTracks && duration >= minSeconds && duration <= maxSeconds
               && ymax.Count > 0 && lit >= ymax.Count / 2;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new MacOSPlatformOptions { ShowInDock = true })
            .LogToTrace();

    /// <summary>
    /// Headless check used by CI on packaged builds: does libVLC load and decode, and is ffmpeg found?
    /// Exit code 0 = everything the app needs is present.
    /// </summary>
    private static int SelfTest()
    {
        VlcBootstrap.Initialize();
        var vlc = VlcBootstrap.LibVLC;
        Console.WriteLine($"libVLC:  {(vlc is null ? "MISSING - " + VlcBootstrap.Error : vlc.Version)} (started in {VlcBootstrap.StartMs} ms{(VlcBootstrap.PluginDir is { } pd ? File.Exists(Path.Combine(pd, "plugins.dat")) ? ", plugin cache" : ", NO plugin cache" : "")})");
        Console.WriteLine($"ffmpeg:  {ToolLocator.Ffmpeg ?? "MISSING"}");
        var playback = vlc is null || ToolLocator.Ffmpeg is null ? "skipped" : PlaybackTest(vlc, ToolLocator.Ffmpeg);
        Console.WriteLine($"playback: {playback}");
        // Informational: what the clipping service would use on this machine.
        var capture = CaptureProbe.FindCaptureFfmpegAsync().GetAwaiter().GetResult();
        Console.WriteLine($"capture: {(capture is null ? $"no ffmpeg with {CaptureProbe.RequiredInput}" : capture)}");
        if (capture is not null)
        {
            var codecs = CaptureProbe.ListCodecsAsync(capture).GetAwaiter().GetResult();
            Console.WriteLine($"encoder: {string.Join(", ", codecs.Select(c => $"{c.Codec}={c.Encoder}"))}");
            if (OperatingSystem.IsMacOS())
                Console.WriteLine($"sysaudio: {CaptureProbe.SystemAudioHelper ?? "unavailable"}");
            if (OperatingSystem.IsWindows())
                Console.WriteLine($"ddagrab: {CaptureProbe.HasDdagrabAsync(capture).GetAwaiter().GetResult()}");
        }
        var speech = SpeechService.RuntimeCheck();
        Console.WriteLine($"speech: {speech ?? "MISSING"}");
        var sound = PlatformShell.SaveSoundCheck();
        Console.WriteLine($"save sound: {sound}");
        var ok = vlc is not null && ToolLocator.Ffmpeg is not null && playback.StartsWith("OK") && speech is not null
                 && sound.StartsWith("OK");
        Console.WriteLine(ok ? "selftest OK" : "selftest FAILED");
        return ok ? 0 : 1;
    }
    /// <summary>
    /// CI on packaged builds, with network: downloads the optional models like the app does (mirror, then fallback,
    /// SHA-256 checked) and runs every smart feature on a test video, so a model that can't load or run on this
    /// platform fails the build instead of silently doing nothing on someone's computer. With a speech recording
    /// (the macOS runner makes one with `say`), it also checks that the words come back.
    /// </summary>
    private static int ModelSelfTest(string? speechAudio)
    {
        var ok = true;
        void Check(string name, Func<string> run)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // A model that hangs while starting fails here, instead of leaving the app waiting forever.
                var task = Task.Run(run);
                if (!task.Wait(TimeSpan.FromMinutes(5))) throw new TimeoutException("no answer within 5 minutes");
                Console.WriteLine($"{name}: {task.Result} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (AggregateException ex) when (ex.InnerException is { } inner) { ok = false; Console.WriteLine($"{name}: FAILED - {inner.GetType().Name}: {inner.Message}"); }
            catch (Exception ex) { ok = false; Console.WriteLine($"{name}: FAILED - {ex.GetType().Name}: {ex.Message}"); }
        }
        var ffmpeg = ToolLocator.Ffmpeg;
        if (ffmpeg is null) { Console.WriteLine("ffmpeg: MISSING"); return 1; }
        Console.WriteLine($"models: {ModelStore.Dir}");
        Check("download", () =>
        {
            foreach (var pack in new IReadOnlyList<ModelInfo>[] { new[] { ModelStore.Speech }, ModelStore.Visual, ModelStore.Sound, ModelStore.Screen })
                ModelStore.DownloadAsync(pack, null, CancellationToken.None).GetAwaiter().GetResult();
            return "OK";
        });

        var video = Path.Combine(Path.GetTempPath(), $"cnema-models-{Environment.ProcessId}.mp4");
        var audio = speechAudio is { Length: > 0 } && File.Exists(speechAudio)
            ? new[] { "-i", speechAudio }
            : new[] { "-f", "lavfi", "-i", "sine=frequency=440:duration=8" };
        var made = ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=8" }
            .Concat(audio).Concat(new[] { "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", video })).GetAwaiter().GetResult();
        if (made.ExitCode != 0) { Console.WriteLine("test video: FAILED - " + made.StdErr.Trim()); return 1; }
        var entry = new Models.VideoEntry { Path = video };
        MediaProbe.ProbeAsync(entry, CancellationToken.None).GetAwaiter().GetResult();

        Check("best moments", () =>
        {
            var info = SmartAnalyzer.AnalyzeAsync(video, entry.DurationMs, CancellationToken.None).GetAwaiter().GetResult();
            return info is null ? throw new InvalidOperationException("no result") : $"OK (excitement {info.Excitement:0.00}, thumb {info.ThumbMs} ms)";
        });
        Check("speech", () =>
        {
            using var speech = SpeechService.Load(ModelStore.PathOf(ModelStore.Speech));
            var info = speech.TranscribeAsync(video, entry.DurationMs, CancellationToken.None).GetAwaiter().GetResult();
            var text = string.Join(" ", info.Lines.Select(l => l.Text));
            if (speechAudio is { Length: > 0 } && !text.Contains("savefile", StringComparison.OrdinalIgnoreCase) && !text.Contains("test", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"heard \"{text}\"");
            return $"OK ({info.Lines.Count} lines, {info.Language ?? "no language"}: \"{text}\")";
        });
        Check("visual", () =>
        {
            using var visual = VisualService.Load();
            var info = visual.LookAsync(video, entry.DurationMs, CancellationToken.None).GetAwaiter().GetResult();
            if (info is null || info.Frames.Length == 0) throw new InvalidOperationException("no frames looked at");
            var words = visual.EmbedText("a colourful test pattern");
            return $"OK ({info.Frames.Length} frames, match {Models.VisualInfo.Dot(info.Mean, words):0.000})";
        });
        Check("sound", () =>
        {
            using var sound = SoundService.Load();
            var info = sound.ListenAsync(video, entry.DurationMs, CancellationToken.None).GetAwaiter().GetResult();
            return $"OK ({info.Laugh.Count} laugh, {info.Hype.Count} hype moments)";
        });
        Check("screen", () =>
        {
            using var screen = ScreenService.Load();
            var info = screen.ReadAsync(video, entry.DurationMs, -1, CancellationToken.None).GetAwaiter().GetResult();
            return $"OK ({info.Lines.Count} lines: \"{string.Join(" | ", info.Lines.Select(l => l.Text))}\")";
        });
        try { File.Delete(video); } catch { /* temp */ }
        Console.WriteLine(ok ? "model selftest OK" : "model selftest FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Makes a two-second H.264/AAC file with ffmpeg, reads its metadata and decodes it with libVLC.
    /// Proves that the libVLC plugins left in the package are enough to play ordinary video.
    /// </summary>
    private static string PlaybackTest(LibVLCSharp.Shared.LibVLC vlc, string ffmpeg)
    {
        var file = Path.Combine(Path.GetTempPath(), $"cnema-selftest-{Environment.ProcessId}.mp4");
        try
        {
            var made = ProcessRunner.RunAsync(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=320x240:rate=30:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", file,
            }).GetAwaiter().GetResult();
            if (made.ExitCode != 0 || !File.Exists(file)) return "FAILED - ffmpeg could not write a test file: " + made.StdErr.Trim();

            var entry = new Models.VideoEntry { Path = file };
            MediaProbe.ProbeAsync(entry, CancellationToken.None).GetAwaiter().GetResult();
            if (entry.Width != 320 || entry.Height != 240 || entry.DurationMs < 1500)
                return $"FAILED - metadata read as {entry.Width}x{entry.Height}, {entry.DurationMs} ms";

            const int w = 320, h = 240;
            var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(w * h * 4);
            var frames = 0;
            try
            {
                using var media = new LibVLCSharp.Shared.Media(vlc, file, LibVLCSharp.Shared.FromType.FromPath);
                media.AddOption(":no-audio");
                using var player = new LibVLCSharp.Shared.MediaPlayer(media);
                LibVLCSharp.Shared.MediaPlayer.LibVLCVideoLockCb onLock = (IntPtr _, IntPtr planes) =>
                {
                    System.Runtime.InteropServices.Marshal.WriteIntPtr(planes, buffer);
                    return IntPtr.Zero;
                };
                LibVLCSharp.Shared.MediaPlayer.LibVLCVideoDisplayCb onDisplay = (_, _) => Interlocked.Increment(ref frames);
                player.SetVideoFormat("RV32", w, h, w * 4);
                player.SetVideoCallbacks(onLock, null, onDisplay);
                player.Play();
                var until = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < until && Volatile.Read(ref frames) < 10) Thread.Sleep(50);
                player.Stop();
                GC.KeepAlive(onLock);
                GC.KeepAlive(onDisplay);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
            }
            return frames >= 10
                ? $"OK ({entry.VideoCodec} {entry.Width}x{entry.Height}, {frames} frames decoded)"
                : $"FAILED - libVLC decoded {frames} frames";
        }
        catch (Exception ex)
        {
            return "FAILED - " + ex.Message;
        }
        finally
        {
            try { File.Delete(file); } catch { /* temp file */ }
        }
    }
}

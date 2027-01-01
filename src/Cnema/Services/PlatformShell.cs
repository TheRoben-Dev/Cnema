using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cnema.Services;

/// <summary>OS integration: reveal files, desktop notifications, the macOS screen recording permission.</summary>
public static class PlatformShell
{
    public static void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                Start("open", "-R", path);
            else if (OperatingSystem.IsWindows())
                Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
            else if (File.Exists(path))
                _ = LinuxDesktop.ShowInFolderAsync(path); // the file manager opens with it selected
            else
                Start("xdg-open", Path.GetDirectoryName(path) ?? path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Reveal failed: {ex.Message}");
        }
    }

    /// <summary>Best-effort desktop notification (shown over a game where the OS allows it).</summary>
    public static void Notify(string title, string body)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                Start("osascript", "-e", $"display notification {Quote(body)} with title {Quote(title)}");
            else if (OperatingSystem.IsLinux())
                Start("notify-send", "-a", "Savefile", "-t", "3000", title, body);
            // Windows: the tray icon tooltip and the in-app banner report the save.
        }
        catch { /* notifications are a nicety */ }

        static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGPreflightScreenCaptureAccess();
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGRequestScreenCaptureAccess();

    /// <summary>
    /// macOS only records other apps' windows once the user allows it under Privacy &amp; Security.
    /// Returns true if access is already granted; otherwise triggers the system prompt (first time
    /// only) and returns false. Other platforms need no permission.
    /// </summary>
    public static bool EnsureScreenCaptureAccess()
    {
        if (!OperatingSystem.IsMacOS()) return true;
        try
        {
            return CGPreflightScreenCaptureAccess() || CGRequestScreenCaptureAccess();
        }
        catch
        {
            return true; // very old macOS without the API: let ffmpeg try
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Start("open", url);
            else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            else Start("xdg-open", url);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open {url}: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- trash
    /// <summary>
    /// Moves a file to the Trash / Recycle Bin so a delete can be undone. Throws if the OS has no
    /// working trash here; the caller then tells the user rather than deleting for good.
    /// </summary>
    public static void MoveToTrash(string path)
    {
        if (!File.Exists(path)) return;
        if (OperatingSystem.IsMacOS())
        {
            // Finder's own trash, so "Put Back" works.
            var script = $"tell application \"Finder\" to delete (POSIX file {AppleQuote(path)} as alias)";
            if (Run("osascript", "-e", script) != 0) MoveToHomeTrash(path, Path.Combine(Home, ".Trash"), info: false);
        }
        else if (OperatingSystem.IsWindows())
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else
        {
            if (Run("gio", "trash", path) == 0 && !File.Exists(path)) return;
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x
                ? x : Path.Combine(Home, ".local", "share");
            MoveToHomeTrash(path, Path.Combine(data, "Trash"), info: true);
        }
        if (File.Exists(path)) throw new IOException(T("The file could not be moved to the trash."));
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Plain move into the trash folder; on Linux with the .trashinfo the XDG spec asks for.</summary>
    private static void MoveToHomeTrash(string path, string trash, bool info)
    {
        var files = info ? Path.Combine(trash, "files") : trash;
        Directory.CreateDirectory(files);
        var name = Path.GetFileName(path);
        var target = Path.Combine(files, name);
        for (var i = 2; File.Exists(target); i++)
            target = Path.Combine(files, $"{Path.GetFileNameWithoutExtension(name)} {i}{Path.GetExtension(name)}");
        if (info)
        {
            var infoDir = Path.Combine(trash, "info");
            Directory.CreateDirectory(infoDir);
            File.WriteAllText(Path.Combine(infoDir, Path.GetFileName(target) + ".trashinfo"),
                $"[Trash Info]\nPath={Uri.EscapeDataString(path).Replace("%2F", "/")}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n");
        }
        File.Move(path, target);
    }

    // ---------------------------------------------------------------- sound
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(string? sound, IntPtr module, uint flags);

    private const uint SndAsync = 0x0001, SndNoDefault = 0x0002, SndAlias = 0x00010000, SndFilename = 0x00020000;

    /// <summary>
    /// Savefile's own save sounds (scripts/make-save-sound.py), shipped next to the app as sounds/save-&lt;id&gt;.wav.
    /// In the order Settings lists them; the English names are translated through Loc.
    /// </summary>
    public static readonly (string Id, string Name)[] SaveSounds =
    {
        ("crystal", "Save crystal"), ("powerup", "Power-up"), ("checkpoint", "Checkpoint"), ("fanfare", "Victory fanfare"),
        ("quest", "Quest complete"), ("loot", "Loot drop"), ("coins", "Coin chain"),
    };

    public const string DefaultSaveSound = "crystal";

    public static string SaveSoundPath(string? id)
    {
        var known = SaveSounds.Any(s => s.Id == id) ? id! : DefaultSaveSound;
        return Path.Combine(AppContext.BaseDirectory, "sounds", $"save-{known}.wav");
    }

    /// <summary>
    /// Set by the clipping service while it records the Mac's system audio: plays a file through the capture
    /// helper, whose own sound ScreenCaptureKit leaves out, so the save sound never ends up in the next clip.
    /// Returns false when the helper can't take it (then the sound plays the normal way).
    /// </summary>
    public static Func<string, bool>? PlayUnrecorded { get; set; }

    /// <summary>
    /// Savefile's own short jingle, audible over a game, to confirm a clip was saved. It plays the bundled file
    /// directly, so the OS sound scheme ("No Sounds" on Windows, alert sounds off on macOS) can't silence it;
    /// only the volume does. Never blocks and never throws.
    /// </summary>
    public static void PlayConfirmSound(string? id = null) => PlaySaveSound(SaveSoundPath(id));

    /// <summary>The camera click of a screenshot (sounds/shot.wav).</summary>
    public static void PlayShotSound() => PlaySaveSound(Path.Combine(Path.GetDirectoryName(SaveSoundPath(null))!, "shot.wav"));

    private static void PlaySaveSound(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                Log.Warn($"Save sound missing at {file}; using the system sound");
                PlaySystemSound();
                return;
            }
            if (OperatingSystem.IsWindows())
            {
                if (!PlaySound(file, IntPtr.Zero, SndFilename | SndAsync | SndNoDefault))
                    Log.Warn("Couldn't play the save sound (no audio device?)");
            }
            else if (OperatingSystem.IsMacOS())
            {
                if (PlayUnrecorded?.Invoke(file) != true) Start("afplay", file);
            }
            else PlayOnLinux(file);
        }
        catch (Exception ex) { Log.Warn($"Couldn't play the save sound: {ex.Message}"); }
    }

    /// <summary>
    /// Selftest: every bundled sound is there and is a WAV the players accept. On Windows the default one is
    /// also played once through PlaySound by file name (synchronously); a CI runner without an audio device
    /// reports that, which is fine, but a missing or broken file fails the check.
    /// </summary>
    public static string SaveSoundCheck()
    {
        long total = 0;
        foreach (var (id, _) in SaveSounds)
        {
            var file = SaveSoundPath(id);
            if (!File.Exists(file)) return $"MISSING ({file})";
            var head = new byte[12];
            using (var f = File.OpenRead(file)) f.ReadExactly(head);
            if (System.Text.Encoding.ASCII.GetString(head, 0, 4) != "RIFF" || System.Text.Encoding.ASCII.GetString(head, 8, 4) != "WAVE")
                return $"BROKEN ({id} is not a WAV file)";
            total += new FileInfo(file).Length;
        }
        var summary = $"{SaveSounds.Length} sounds, {total / 1024} KB";
        if (!OperatingSystem.IsWindows()) return $"OK ({summary})";
        var played = PlaySound(SaveSoundPath(DefaultSaveSound), IntPtr.Zero, SndFilename | SndNoDefault);
        return $"OK ({summary}, PlaySound: {(played ? "played" : "no audio device")})";
    }

    /// <summary>PulseAudio, then PipeWire, then plain ALSA: the first player that exists wins.</summary>
    private static void PlayOnLinux(string file)
    {
        foreach (var player in new[] { "paplay", "pw-play", "aplay" })
        {
            try
            {
                if (player == "aplay") Start(player, "-q", file);
                else Start(player, file);
                return;
            }
            catch (System.ComponentModel.Win32Exception) { /* not installed: try the next one */ }
        }
        Log.Warn("No sound player found (paplay, pw-play or aplay) for the save sound");
    }

    /// <summary>The old OS sound, only for a build that lost the bundled file.</summary>
    private static void PlaySystemSound()
    {
        if (OperatingSystem.IsMacOS()) Start("afplay", "/System/Library/Sounds/Glass.aiff");
        else if (OperatingSystem.IsWindows()) PlaySound("SystemAsterisk", IntPtr.Zero, SndAlias | SndAsync | SndNoDefault);
        else
        {
            const string sound = "/usr/share/sounds/freedesktop/stereo/complete.oga";
            if (File.Exists(sound)) PlayOnLinux(sound);
        }
    }

    // ---------------------------------------------------------------- App Nap
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendPtr(IntPtr receiver, IntPtr selector, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendActivity(IntPtr receiver, IntPtr selector, ulong options, IntPtr reason);

    private static readonly object AwakeLock = new();
    private static int _awake;
    private static IntPtr _activity;

    /// <summary>
    /// Keeps macOS from napping Savefile while background work runs (dispose to let it nap again). With the
    /// window behind a game, App Nap slows a napping app's timers and threads to a crawl, so the smart passes
    /// managed about one video every few minutes. The computer may still sleep; this only keeps the work going.
    /// </summary>
    public static IDisposable StayAwake(string reason)
    {
        lock (AwakeLock)
        {
            if (_awake++ == 0 && OperatingSystem.IsMacOS())
            {
                try
                {
                    var info = Send(objc_getClass("NSProcessInfo"), sel_registerName("processInfo"));
                    var text = Marshal.StringToCoTaskMemUTF8("Savefile is looking through your videos");
                    var str = SendPtr(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), text);
                    Marshal.FreeCoTaskMem(text);
                    // NSActivityUserInitiatedAllowingIdleSystemSleep: no App Nap, but the Mac can still go to sleep.
                    const ulong options = 0x00FFFFFFUL & ~(1UL << 20);
                    var token = SendActivity(info, sel_registerName("beginActivityWithOptions:reason:"), options, str);
                    _activity = token == IntPtr.Zero ? IntPtr.Zero : Send(token, sel_registerName("retain"));
                    Log.Info($"Background work started ({reason}): App Nap off");
                }
                catch (Exception ex) { Log.Warn($"Couldn't turn App Nap off: {ex.Message}"); }
            }
        }
        return new Awake();
    }

    private sealed class Awake : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (AwakeLock)
            {
                if (--_awake > 0 || _activity == IntPtr.Zero) return;
                try
                {
                    var info = Send(objc_getClass("NSProcessInfo"), sel_registerName("processInfo"));
                    SendPtr(info, sel_registerName("endActivity:"), _activity);
                    Send(_activity, sel_registerName("release"));
                }
                catch { /* nothing to undo */ }
                _activity = IntPtr.Zero;
                Log.Info("Background work done: App Nap allowed again");
            }
        }
    }

    // ---------------------------------------------------------------- frontmost app
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private static readonly string[] NotGames =
    {
        "cnema", "savefile pocket", "finder", "explorer", "dock", "loginwindow", "systemuiserver", "windowserver", "desktop",
        "searchhost", "shellexperiencehost", "startmenuexperiencehost", "gnome-shell", "plasmashell", "xfdesktop",
    };

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendIndex(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>macOS: the display with the window in front, counted from 1 the way screencapture does. 1 (the main one) when unsure.</summary>
    public static int MacFrontDisplay()
    {
        try
        {
            var screen = objc_getClass("NSScreen");
            var main = Send(screen, sel_registerName("mainScreen"));
            var i = SendIndex(Send(screen, sel_registerName("screens")), sel_registerName("indexOfObject:"), main);
            return main != IntPtr.Zero && i is >= 0 and < 16 ? (int)i + 1 : 1;
        }
        catch { return 1; }
    }

    /// <summary>
    /// Name of the app in front right now ("Warframe"), used to label clips with the game they came
    /// from. Null for the desktop, the shell or Cnema itself. Needs no permission on any OS.
    /// </summary>
    public static string? FrontmostAppName()
    {
        try
        {
            string? name = null;
            if (OperatingSystem.IsMacOS())
            {
                var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
                var app = Send(workspace, sel_registerName("frontmostApplication"));
                if (app != IntPtr.Zero)
                {
                    var ns = Send(app, sel_registerName("localizedName"));
                    if (ns != IntPtr.Zero) name = Marshal.PtrToStringUTF8(Send(ns, sel_registerName("UTF8String")));
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                if (pid != 0)
                {
                    using var p = Process.GetProcessById((int)pid);
                    try { name = p.MainModule?.FileVersionInfo.ProductName; } catch { /* protected process */ }
                    if (string.IsNullOrWhiteSpace(name)) name = p.ProcessName;
                }
            }
            else
            {
                var active = Capture("xprop", "-root", "_NET_ACTIVE_WINDOW");
                var id = active?.Split(' ', '\n').LastOrDefault(t => t.Length > 0)?.Trim().TrimEnd(',');
                if (id is not null && !id.StartsWith("0x")) id = long.TryParse(id, out var n) ? "0x" + n.ToString("x") : null;
                if (id is not null && id != "0x0")
                {
                    // WM_CLASS(STRING) = "instance", "Class"
                    var cls = Capture("xprop", "-id", id, "WM_CLASS");
                    name = cls?.Split('"').Where((_, i) => i % 2 == 1).LastOrDefault();
                }
            }
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || NotGames.Contains(name.ToLowerInvariant())) return null;
            return name.Length > 40 ? name[..40].Trim() : name;
        }
        catch
        {
            return null;
        }
    }

    private static string AppleQuote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static int Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(10000) ? p.ExitCode : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static string? Capture(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            return p.WaitForExit(3000) && p.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static void Start(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }
}

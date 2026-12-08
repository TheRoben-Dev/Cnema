using System.Runtime.InteropServices;

namespace Pocket.Core;

/// <summary>
/// Whether gamescope (SteamOS / Bazzite Game Mode) has given this app the controls. Under gamescope
/// every app gets its own X server, and gamescope only moves X keyboard focus between windows of
/// the same server, so an app that's been switched away from, or sits under Steam's Quick Access
/// menu, usually never hears that it lost focus. Joypads are read straight from the device, so
/// without this both apps react to every press. gamescope does publish what it focused on the
/// root window of its first X server (GAMESCOPE_FOCUSED_WINDOW, GAMESCOPE_FOCUS_DISPLAY,
/// GAMESCOPE_KEYBOARD_FOCUS_DISPLAY, and GAMESCOPE_FOCUSABLE_WINDOWS as window/appid/pid triples),
/// which is what Steam itself reads. This watches those from a background thread over its own
/// xcb connection (xcb reports errors per request, unlike Xlib's process-wide error handler).
/// </summary>
public sealed class GamescopeFocus : IDisposable
{
    /// <summary>What gamescope's root properties said at one moment.</summary>
    public sealed record Snapshot(
        uint FocusedWindow,
        uint FocusedApp,
        string FocusDisplay,
        string KeyboardDisplay,
        IReadOnlyList<(uint Window, uint App, uint Pid)> Focusable,
        string RootDisplay,
        uint ActiveWindowOnOurDisplay);

    /// <summary>
    /// True when this app has gamescope's focus and keyboard (no other app in front, no Steam
    /// overlay or Quick Access menu taking input), false when it doesn't, null when that can't be
    /// told (not under gamescope, or our window isn't in gamescope's list).
    /// </summary>
    public static bool? Evaluate(Snapshot s, uint pid, string ourDisplay, uint ourWindow)
    {
        var ours = new HashSet<uint>(s.Focusable.Where(f => f.Pid == pid && f.Window != 0).Select(f => f.Window));
        if (ourWindow != 0)
        {
            ours.Add(ourWindow);
        }
        var app = s.Focusable.Where(f => f.Pid == pid && f.App != 0).Select(f => f.App).FirstOrDefault();
        if (s.Focusable.Count == 0 || (ours.Count == 0 && app == 0))
        {
            return null;
        }
        // Window ids are per X server, so a match only counts on the server gamescope focused.
        if (DisplayMatch(s.FocusDisplay, ourDisplay) == false)
        {
            return false;
        }
        if (!ours.Contains(s.FocusedWindow) && (app == 0 || s.FocusedApp != app))
        {
            return false;
        }
        // The Steam overlay (Quick Access, the Steam menu, Steam's keyboard) takes the keyboard while
        // we stay the focused app. On another server that shows up as the keyboard display; on
        // ours, as the active window moving off our window.
        if (DisplayMatch(s.KeyboardDisplay, ourDisplay) == false)
        {
            return false;
        }
        if (s.ActiveWindowOnOurDisplay != 0 && !ours.Contains(s.ActiveWindowOnOurDisplay))
        {
            return false;
        }
        return true;
    }

    /// <summary>":1", "localhost:1.0" and "unix:1" are all display 1. Null when either is unknown.</summary>
    internal static bool? DisplayMatch(string a, string b)
    {
        static string? Num(string d)
        {
            var colon = d.LastIndexOf(':');
            if (colon < 0)
            {
                return null;
            }
            var n = d[(colon + 1)..];
            var dot = n.IndexOf('.');
            return (dot >= 0 ? n[..dot] : n) is { Length: > 0 } s && s.All(char.IsDigit) ? s : null;
        }
        return Num(a) is { } x && Num(b) is { } y ? x == y : null;
    }

    // ---- watcher ----

    private readonly string _ourDisplay;
    private readonly uint _ourWindow;
    private readonly Thread _thread;
    private volatile bool _stop;
    private volatile int _state = -1;  // -1 unknown, 0 not focused, 1 focused

    /// <summary>The last verdict (see <see cref="Evaluate"/>).</summary>
    public bool? Focused => _state < 0 ? null : _state == 1;

    /// <summary>Why the last verdict was what it was, for the log.</summary>
    public string Detail { get; private set; } = "";

    private GamescopeFocus(string ourDisplay, uint ourWindow)
    {
        _ourDisplay = ourDisplay;
        _ourWindow = ourWindow;
        _thread = new Thread(Run) { IsBackground = true, Name = "gamescope focus" };
        _thread.Start();
    }

    /// <summary>
    /// Starts watching when running under gamescope on X11, else returns null. `window` is our X
    /// window id (0 if unknown).
    /// </summary>
    public static GamescopeFocus? Start(uint window)
    {
        if (!Platform.IsLinux || Environment.GetEnvironmentVariable("SAVEFILE_POCKET_IGNORE_GAMESCOPE_FOCUS") == "1")
        {
            return null;
        }
        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        var underGamescope = desktop.Contains("gamescope", StringComparison.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("SteamGamepadUI") == "1";
        var display = Environment.GetEnvironmentVariable("DISPLAY") ?? "";
        return underGamescope && display.Length > 0 ? new GamescopeFocus(display, window) : null;
    }

    /// <summary>Watches a given X display, whatever the environment says (tests).</summary>
    internal static GamescopeFocus Watch(string display, uint window) => new(display, window);

    public void Dispose() => _stop = true;

    private void Run()
    {
        var candidates = new List<string> { _ourDisplay, ":0", ":1", ":2" }.Distinct().ToList();
        Xcb? root = null;
        Xcb? ours = null;
        var failures = 0;
        while (!_stop)
        {
            try
            {
                // gamescope writes its focus properties on its first server's root; that's where
                // Steam runs, and often (not always) where we run too.
                if (root == null)
                {
                    foreach (var d in candidates)
                    {
                        var c = Xcb.Connect(d);
                        if (c == null)
                        {
                            continue;
                        }
                        if (c.Cardinals("GAMESCOPE_FOCUSABLE_WINDOWS") != null)
                        {
                            root = c;
                            break;
                        }
                        c.Dispose();
                    }
                }
                if (root != null && ours == null)
                {
                    ours = DisplayMatch(root.Name, _ourDisplay) == true ? root : Xcb.Connect(_ourDisplay);
                }
                if (root == null)
                {
                    Publish(null, "gamescope's focus properties not found");
                    Sleep(2000);
                    continue;
                }
                var focusable = root.Cardinals("GAMESCOPE_FOCUSABLE_WINDOWS") ?? [];
                var triples = new List<(uint, uint, uint)>();
                for (var i = 0; i + 2 < focusable.Length; i += 3)
                {
                    triples.Add((focusable[i], focusable[i + 1], focusable[i + 2]));
                }
                var snap = new Snapshot(
                    FirstOrZero(root.Cardinals("GAMESCOPE_FOCUSED_WINDOW")),
                    FirstOrZero(root.Cardinals("GAMESCOPE_FOCUSED_APP")),
                    DisplayName(root.Cardinals("GAMESCOPE_FOCUS_DISPLAY")),
                    DisplayName(root.Cardinals("GAMESCOPE_KEYBOARD_FOCUS_DISPLAY")),
                    triples,
                    root.Name,
                    ours == null ? 0 : FirstOrZero(ours.Windows("_NET_ACTIVE_WINDOW")));
                var verdict = Evaluate(snap, (uint)Environment.ProcessId, _ourDisplay, _ourWindow);
                Publish(verdict, $"focused app {snap.FocusedApp} window 0x{snap.FocusedWindow:x} on {Show(snap.FocusDisplay)}, keyboard on {Show(snap.KeyboardDisplay)}, we are on {_ourDisplay}");
                failures = 0;
                Sleep(100);
            }
            catch (Exception e)
            {
                // The X server went away (Steam restarting gamescope) or something unexpected:
                // reconnect, and stop guessing in the meantime.
                Publish(null, "gamescope watch: " + e.Message);
                if (ours != root)
                {
                    ours?.Dispose();
                }
                root?.Dispose();
                root = ours = null;
                Sleep(Math.Min(10000, 1000 * ++failures));
            }
        }
        if (ours != root)
        {
            ours?.Dispose();
        }
        root?.Dispose();
    }

    /// <summary>
    /// The Steam app id gamescope has in front right now (0 = nothing), or null when this isn't a
    /// gamescope session or it can't be read. One short-lived connection: used when a clip is
    /// saved, to name the game.
    /// </summary>
    public static uint? FocusedAppNow()
    {
        if (!Platform.IsLinux)
        {
            return null;
        }
        foreach (var d in new[] { Environment.GetEnvironmentVariable("DISPLAY") ?? "", ":0", ":1" }.Where(x => x.Length > 0).Distinct())
        {
            try
            {
                using var c = Xcb.Connect(d);
                if (c?.Cardinals("GAMESCOPE_FOCUSABLE_WINDOWS") != null)
                {
                    return FirstOrZero(c.Cardinals("GAMESCOPE_FOCUSED_APP"));
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                return null;
            }
        }
        return null;
    }

    private static string Show(string d) => d.Length > 0 ? d : "?";

    private void Publish(bool? verdict, string detail)
    {
        Detail = detail;
        _state = verdict == null ? -1 : verdict.Value ? 1 : 0;
    }

    private void Sleep(int ms)
    {
        for (var t = 0; t < ms && !_stop; t += 50)
        {
            Thread.Sleep(50);
        }
    }

    private static uint FirstOrZero(uint[]? v) => v is { Length: > 0 } ? v[0] : 0;

    /// <summary>
    /// gamescope stores the display name as a CARDINAL/32 property built from a char buffer, so the
    /// characters come packed four to an item, little-endian. Names are short (":0", ":1"), so the
    /// first item holds them.
    /// </summary>
    internal static string DisplayName(uint[]? v)
    {
        if (v is not { Length: > 0 })
        {
            return "";
        }
        var chars = new List<char>();
        for (var i = 0; i < 4; i++)
        {
            var c = (char)((v[0] >> (8 * i)) & 0xff);
            if (c == '\0')
            {
                return new string(chars.ToArray());
            }
            chars.Add(c);
        }
        return "";  // no terminator in the first item: a long name we can't read reliably
    }

    /// <summary>A minimal libxcb client: read root window properties, nothing else.</summary>
    private sealed class Xcb : IDisposable
    {
        private const string Lib = "libxcb.so.1";
        private nint _c;
        private readonly uint _root;
        private readonly Dictionary<string, uint> _atoms = new();
        public string Name { get; }

        private Xcb(nint c, uint root, string name)
        {
            _c = c;
            _root = root;
            Name = name;
        }

        public static Xcb? Connect(string display)
        {
            nint c;
            try
            {
                c = xcb_connect(display, out var screen);
                if (c == 0)
                {
                    return null;
                }
                if (xcb_connection_has_error(c) != 0)
                {
                    xcb_disconnect(c);
                    return null;
                }
                var it = xcb_setup_roots_iterator(xcb_get_setup(c));
                for (var i = 0; i < screen && it.Rem > 0; i++)
                {
                    xcb_screen_next(ref it);
                }
                if (it.Data == 0)
                {
                    xcb_disconnect(c);
                    return null;
                }
                return new Xcb(c, (uint)Marshal.ReadInt32(it.Data), display);  // xcb_screen_t.root is first
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }

        private uint Atom(string name)
        {
            if (_atoms.TryGetValue(name, out var a))
            {
                return a;
            }
            var reply = xcb_intern_atom_reply(_c, xcb_intern_atom(_c, 1, (ushort)name.Length, name), out var err);
            Check(err);
            if (reply == 0)
            {
                throw new IOException("X connection lost");
            }
            a = (uint)Marshal.ReadInt32(reply, 8);
            free(reply);
            // An atom nobody has created yet means the property can't exist; ask again later.
            if (a != 0)
            {
                _atoms[name] = a;
            }
            return a;
        }

        public uint[]? Cardinals(string property) => Read(property, 6);  // XA_CARDINAL

        public uint[]? Windows(string property) => Read(property, 33);  // XA_WINDOW

        private uint[]? Read(string property, uint type)
        {
            if (xcb_connection_has_error(_c) != 0)
            {
                throw new IOException("X connection lost");
            }
            var atom = Atom(property);
            if (atom == 0)
            {
                return null;
            }
            var reply = xcb_get_property_reply(_c, xcb_get_property(_c, 0, _root, atom, type, 0, 64), out var err);
            Check(err);
            if (reply == 0)
            {
                throw new IOException("X connection lost");
            }
            try
            {
                var format = Marshal.ReadByte(reply, 1);
                var actualType = (uint)Marshal.ReadInt32(reply, 8);
                if (actualType == 0 || format != 32)
                {
                    return null;  // not set
                }
                var bytes = xcb_get_property_value_length(reply);
                var data = xcb_get_property_value(reply);
                var v = new uint[bytes / 4];
                for (var i = 0; i < v.Length; i++)
                {
                    v[i] = (uint)Marshal.ReadInt32(data, i * 4);
                }
                return v;
            }
            finally
            {
                free(reply);
            }
        }

        private static void Check(nint err)
        {
            if (err != 0)
            {
                var code = Marshal.ReadByte(err, 1);
                free(err);
                throw new IOException($"X error {code}");
            }
        }

        public void Dispose()
        {
            if (_c != 0)
            {
                xcb_disconnect(_c);
                _c = 0;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScreenIterator
        {
            public nint Data;
            public int Rem;
            public int Index;
        }

        [DllImport(Lib)] private static extern nint xcb_connect(string? displayname, out int screenp);
        [DllImport(Lib)] private static extern int xcb_connection_has_error(nint c);
        [DllImport(Lib)] private static extern void xcb_disconnect(nint c);
        [DllImport(Lib)] private static extern nint xcb_get_setup(nint c);
        [DllImport(Lib)] private static extern ScreenIterator xcb_setup_roots_iterator(nint setup);
        [DllImport(Lib)] private static extern void xcb_screen_next(ref ScreenIterator it);
        [DllImport(Lib)] private static extern uint xcb_intern_atom(nint c, byte onlyIfExists, ushort nameLen, string name);
        [DllImport(Lib)] private static extern nint xcb_intern_atom_reply(nint c, uint cookie, out nint e);
        [DllImport(Lib)] private static extern uint xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint longOffset, uint longLength);
        [DllImport(Lib)] private static extern nint xcb_get_property_reply(nint c, uint cookie, out nint e);
        [DllImport(Lib)] private static extern nint xcb_get_property_value(nint reply);
        [DllImport(Lib)] private static extern int xcb_get_property_value_length(nint reply);
        [DllImport("libc")] private static extern void free(nint p);
    }
}

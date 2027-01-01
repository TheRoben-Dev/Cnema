using System.Runtime.InteropServices;

namespace Cnema.Services;

/// <summary>
/// macOS and Windows: controllers through SDL 3 (bundled), the library most games read them with. It knows Xbox,
/// PlayStation, Nintendo, 8BitDo and most other controllers, back paddles included where the system reports them.
/// Set up to listen only: SDL's own USB drivers, which switch some controllers into another mode, stay off, so the
/// game notices nothing. Everything SDL happens on one thread, which looks 60 times a second while a controller
/// is connected and twice a second otherwise.
/// </summary>
public sealed class SdlPads : IPadBackend
{
    /// <summary>SDL's gamepad buttons in order (SDL_GamepadButton), as our codes.</summary>
    internal static readonly int[] ButtonCodes =
        new[] { "a", "b", "x", "y", "select", "guide", "start", "l3", "r3", "l1", "r1", "up", "down", "left", "right" }.Select(n => PadBinds.PadCodes[n])
            .Append(Misc) // Share, the microphone button, Capture
            .Concat(new[] { "r4", "l4", "r5", "l5" }.Select(n => PadBinds.PadCodes[n])) // right paddle 1, left 1, right 2, left 2
            .Concat(Enumerable.Range(1, 6).Select(i => Misc + i)) // touchpad, misc 2 to 6
            .ToArray();

    /// <summary>Codes of our own for buttons without a name: SDL's "misc" ones, and a controller's numbered buttons that SDL doesn't know.</summary>
    internal const int Misc = 0x2e0, Numbered = 0x240;
    private const int MaxNumbered = 64;
    private const short TriggerDown = 16000, TriggerUp = 8000;

    private sealed class Pad
    {
        public IntPtr Joystick, Gamepad;
        public bool Known;
        /// <summary>Numbered buttons the gamepad layout doesn't use: a paddle in an unknown mode is one of these.</summary>
        public int[] Loose = Array.Empty<int>();
        public readonly HashSet<int> Down = new();
    }

    private readonly Action<int, bool> _onButton;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly Dictionary<uint, Pad> _pads = new();
    private volatile bool _stop;
    private volatile int _count;
    private int _rumble;

    public int Pads => _count;
    public int BackButtonDevices => 0;
    public bool WantBackButtons { get; set; }
    public string? Problem { get; private set; }
    /// <summary>SDL started and is listening.</summary>
    public bool Ready => _ready;
    private volatile bool _ready;

    public SdlPads(Action<int, bool> onButton)
    {
        _onButton = onButton;
        _thread = new Thread(Run) { IsBackground = true, Name = "controllers" };
        _thread.Start();
    }

    public void Rumble(int pulses)
    {
        Volatile.Write(ref _rumble, pulses);
        _wake.Set();
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId) _thread.Join(1500);
    }

    /// <summary>SDL is one per process, so a listener that starts while the last one is still closing waits for it.</summary>
    private static readonly object OneAtATime = new();

    private void Run()
    {
        lock (OneAtATime)
        {
            if (_stop) return;
            try
            {
                foreach (var (name, value) in new[]
                         {
                             ("SDL_NO_SIGNAL_HANDLERS", "1"), // Ctrl+C and friends are Savefile's own
                             ("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1"), // a game is in front, not Savefile
                             ("SDL_JOYSTICK_HIDAPI", "0"),
                             ("SDL_JOYSTICK_THREAD", "1"),
                             ("SDL_JOYSTICK_WGI", "0"), // only hears the app in front
                             ("SDL_AUTO_UPDATE_JOYSTICKS", "0"),
                         }) SDL_SetHint(name, value);
                if (!SDL_Init(InitGamepad)) { Fail(Marshal.PtrToStringUTF8(SDL_GetError()) ?? "SDL_Init"); return; }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Fail(ex.Message);
                return;
            }
            try
            {
                SDL_SetJoystickEventsEnabled(false);
                SDL_SetGamepadEventsEnabled(false);
                _ready = true;
                Log.Info("Controllers: listening");
                Loop();
            }
            catch (Exception ex)
            {
                Fail(ex.Message);
            }
            finally
            {
                foreach (var id in _pads.Keys.ToList()) Close(id);
                SDL_QuitSubSystem(InitGamepad);
                SDL_Quit();
                _count = 0;
            }
        }
    }

    private void Fail(string why)
    {
        Problem = why;
        Log.Warn($"Controllers can't be listened to: {why}");
    }

    private void Loop()
    {
        var nextLook = 0L;
        var (pulses, nextPulse) = (0, 0L);
        while (!_stop)
        {
            SDL_UpdateGamepads();
            var now = Environment.TickCount64;
            if (now >= nextLook)
            {
                nextLook = now + 1000;
                Look();
            }
            foreach (var p in _pads.Values) Read(p);
            if (Interlocked.Exchange(ref _rumble, 0) is > 0 and var asked) (pulses, nextPulse) = (asked, now);
            if (pulses > 0 && now >= nextPulse)
            {
                foreach (var p in _pads.Values) SDL_RumbleJoystick(p.Joystick, 0x5000, 0x9000, 110);
                pulses--;
                nextPulse = now + 200;
            }
            _wake.Wait(_pads.Count > 0 ? 16 : 500);
            _wake.Reset();
        }
    }

    /// <summary>Opens controllers that arrived and lets go of ones that left.</summary>
    private unsafe void Look()
    {
        SDL_FlushEvents(0, 0xFFFF); // "controller added" notes nobody reads
        var ids = new HashSet<uint>();
        var list = SDL_GetJoysticks(out var count);
        if (list != IntPtr.Zero)
        {
            for (var i = 0; i < count; i++) ids.Add(((uint*)list)[i]);
            SDL_free(list);
        }
        foreach (var gone in _pads.Keys.Where(id => !ids.Contains(id)).ToList()) Close(gone);
        foreach (var id in ids.Where(id => !_pads.ContainsKey(id))) Open(id);
        _count = _pads.Count;
    }

    private unsafe void Open(uint id)
    {
        var p = new Pad { Joystick = SDL_OpenJoystick(id) };
        if (p.Joystick == IntPtr.Zero) return;
        var bound = new HashSet<int>();
        if (SDL_IsGamepad(id))
        {
            p.Gamepad = SDL_OpenGamepad(id);
            p.Known = p.Gamepad != IntPtr.Zero;
        }
        if (p.Known)
        {
            var bindings = (Binding**)SDL_GetGamepadBindings(p.Gamepad, out var n);
            for (var i = 0; bindings != null && i < n; i++)
                if (bindings[i]->InputType == 1) bound.Add(bindings[i]->Input); // 1 = a button
            SDL_free((IntPtr)bindings);
        }
        p.Loose = Enumerable.Range(0, Math.Clamp(SDL_GetNumJoystickButtons(p.Joystick), 0, MaxNumbered)).Where(b => !bound.Contains(b)).ToArray();
        _pads[id] = p;
        Log.Info($"Controllers: '{Marshal.PtrToStringUTF8(SDL_GetJoystickName(p.Joystick))}' {SDL_GetJoystickVendor(p.Joystick):x4}:{SDL_GetJoystickProduct(p.Joystick):x4}" +
                 $"{(p.Known ? "" : ", a layout SDL doesn't know")}, {p.Loose.Length} extra buttons");
    }

    private void Close(uint id)
    {
        if (!_pads.Remove(id, out var p)) return;
        foreach (var code in p.Down) _onButton(code, false);
        if (p.Gamepad != IntPtr.Zero) SDL_CloseGamepad(p.Gamepad);
        SDL_CloseJoystick(p.Joystick);
        Log.Info("Controllers: one left");
    }

    private void Read(Pad p)
    {
        if (p.Known)
        {
            for (var b = 0; b < ButtonCodes.Length; b++) Set(p, ButtonCodes[b], SDL_GetGamepadButton(p.Gamepad, b));
            foreach (var (axis, name) in new[] { (4, "l2"), (5, "r2") })
            {
                var code = PadBinds.PadCodes[name];
                Set(p, code, SDL_GetGamepadAxis(p.Gamepad, axis) > (p.Down.Contains(code) ? TriggerUp : TriggerDown));
            }
        }
        foreach (var b in p.Loose) Set(p, Numbered + b, SDL_GetJoystickButton(p.Joystick, b));
    }

    private void Set(Pad p, int code, bool down)
    {
        if (down ? p.Down.Add(code) : p.Down.Remove(code)) _onButton(code, down);
    }

    // ---------------------------------------------------------------- SDL 3
    private const string Sdl = "SDL3";
    private const uint InitGamepad = 0x2000;

    /// <summary>SDL_GamepadBinding: what an input of the controller (a button, here) is used for.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct Binding
    {
        [FieldOffset(0)] public int InputType;
        [FieldOffset(4)] public int Input;
    }

    [DllImport(Sdl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Sdl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_Init(uint flags);
    [DllImport(Sdl)] private static extern void SDL_QuitSubSystem(uint flags);
    [DllImport(Sdl)] private static extern void SDL_Quit();
    [DllImport(Sdl)] private static extern IntPtr SDL_GetError();
    [DllImport(Sdl)] private static extern void SDL_free(IntPtr mem);
    [DllImport(Sdl)] private static extern void SDL_FlushEvents(uint min, uint max);
    [DllImport(Sdl)] private static extern void SDL_SetJoystickEventsEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Sdl)] private static extern void SDL_SetGamepadEventsEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Sdl)] private static extern void SDL_UpdateGamepads();
    [DllImport(Sdl)] private static extern IntPtr SDL_GetJoysticks(out int count);
    [DllImport(Sdl)] private static extern IntPtr SDL_OpenJoystick(uint id);
    [DllImport(Sdl)] private static extern void SDL_CloseJoystick(IntPtr joystick);
    [DllImport(Sdl)] private static extern IntPtr SDL_GetJoystickName(IntPtr joystick);
    [DllImport(Sdl)] private static extern ushort SDL_GetJoystickVendor(IntPtr joystick);
    [DllImport(Sdl)] private static extern ushort SDL_GetJoystickProduct(IntPtr joystick);
    [DllImport(Sdl)] private static extern int SDL_GetNumJoystickButtons(IntPtr joystick);
    [DllImport(Sdl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GetJoystickButton(IntPtr joystick, int button);
    [DllImport(Sdl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_RumbleJoystick(IntPtr joystick, ushort low, ushort high, uint milliseconds);
    [DllImport(Sdl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_IsGamepad(uint id);
    [DllImport(Sdl)] private static extern IntPtr SDL_OpenGamepad(uint id);
    [DllImport(Sdl)] private static extern void SDL_CloseGamepad(IntPtr gamepad);
    [DllImport(Sdl)] private static extern IntPtr SDL_GetGamepadBindings(IntPtr gamepad, out int count);
    [DllImport(Sdl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GetGamepadButton(IntPtr gamepad, int button);
    [DllImport(Sdl)] private static extern short SDL_GetGamepadAxis(IntPtr gamepad, int axis);
}

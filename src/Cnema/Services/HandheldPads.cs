using System.Runtime.InteropServices;

namespace Cnema.Services;

/// <summary>
/// Controller combos for Savefile Pocket on Windows, read through XInput (Xbox controllers, and the built-in
/// controls of Windows handhelds). The thread only exists while a combo is set. It reads what the controller
/// reports 60 times a second at most and changes nothing for the game, which gets every press as usual.
/// </summary>
public sealed class HandheldPads : IDisposable
{
    private const uint L2 = 1u << 16, R2 = 1u << 17;

    /// <summary>XInput's button bits by Pocket's names; the triggers get bits of their own.</summary>
    public static readonly IReadOnlyDictionary<string, uint> Buttons = new Dictionary<string, uint>
    {
        ["up"] = 0x1, ["down"] = 0x2, ["left"] = 0x4, ["right"] = 0x8, ["start"] = 0x10, ["select"] = 0x20,
        ["l3"] = 0x40, ["r3"] = 0x80, ["l1"] = 0x100, ["r1"] = 0x200, ["guide"] = 0x400,
        ["a"] = 0x1000, ["b"] = 0x2000, ["x"] = 0x4000, ["y"] = 0x8000, ["l2"] = L2, ["r2"] = R2,
    };

    /// <summary>The combo as bits, or 0 when it is empty or has a button XInput doesn't report.</summary>
    public static uint Mask(IEnumerable<string> combo)
    {
        uint mask = 0;
        foreach (var name in combo)
        {
            if (!Buttons.TryGetValue(name.Trim().ToLowerInvariant(), out var bit)) return 0;
            mask |= bit;
        }
        return mask;
    }

    /// <summary>Fires once when every button is down, and again only after one was let go.</summary>
    public struct Combo
    {
        private bool _held;

        public bool Feed(uint mask, uint down)
        {
            var now = mask != 0 && (down & mask) == mask;
            var fired = now && !_held;
            _held = now;
            return fired;
        }
    }

    private readonly Action _clip, _shot;
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _stop;
    private uint _clipMask, _shotMask;
    private volatile int _connected;
    private volatile bool _paused;

    public HandheldPads(Action clip, Action shot) => (_clip, _shot) = (clip, shot);

    /// <summary>Controllers seen at the last look. Without a combo nothing runs, so this looks itself.</summary>
    public int Connected
    {
        get
        {
            if (_thread is not null || !OperatingSystem.IsWindows()) return _connected;
            var n = 0;
            for (uint i = 0; i < 4; i++) if (Read(i, out _)) n++;
            return n;
        }
    }

    /// <summary>While Pocket records a new combo, the old ones don't fire.</summary>
    public bool Paused { get => _paused; set => _paused = value; }

    public void Set(IEnumerable<string> clip, IEnumerable<string> shot)
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (_gate)
        {
            Volatile.Write(ref _clipMask, Mask(clip));
            Volatile.Write(ref _shotMask, Mask(shot));
            var wanted = _clipMask != 0 || _shotMask != 0;
            if (wanted && _thread is null)
            {
                _stop = false;
                _thread = new Thread(Loop) { IsBackground = true, Name = "Savefile Pocket controls" };
                _thread.Start();
            }
            else if (!wanted) Stop();
        }
    }

    private void Stop()
    {
        _stop = true;
        _thread?.Join(500);
        _thread = null;
        _connected = 0;
    }

    private void Loop()
    {
        var clip = new Combo[4];
        var shot = new Combo[4];
        var present = new bool[4];
        var nextLook = 0L;
        while (!_stop)
        {
            // Asking for a controller that isn't there is slow on Windows, so empty slots are only tried now and then.
            var now = Environment.TickCount64;
            var look = now >= nextLook;
            if (look) nextLook = now + 3000;
            var count = 0;
            for (uint i = 0; i < 4; i++)
            {
                if (!present[i] && !look) continue;
                present[i] = Read(i, out var down);
                if (!present[i]) down = 0; else count++;
                var fireClip = clip[i].Feed(Volatile.Read(ref _clipMask), down);
                var fireShot = shot[i].Feed(Volatile.Read(ref _shotMask), down);
                if (_paused) continue;
                if (fireClip) _clip();
                if (fireShot) _shot();
            }
            _connected = count;
            Thread.Sleep(count > 0 ? 16 : 500);
        }
    }

    /// <summary>A short rumble on every controller: <paramref name="pulses"/> beats.</summary>
    public static async Task RumbleAsync(int pulses)
    {
        if (!OperatingSystem.IsWindows()) return;
        var pads = Enumerable.Range(0, 4).Select(i => (uint)i).Where(i => Read(i, out _)).ToList();
        if (pads.Count == 0) return;
        for (var n = 0; n < pulses; n++)
        {
            foreach (var p in pads) Vibrate(p, 0x7000, 0x9000);
            await Task.Delay(90);
            foreach (var p in pads) Vibrate(p, 0, 0);
            await Task.Delay(110);
        }
    }

    public void Dispose()
    {
        lock (_gate) Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short Lx, Ly, Rx, Ry;
        public uint Reserved; // the "Ex" call may write a little past the documented struct
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vibration { public ushort Left, Right; }

    // Ordinal 100 is XInputGetState with the guide button, which the documented call leaves out.
    [DllImport("xinput1_4.dll", EntryPoint = "#100")] private static extern uint XInputGetStateEx(uint index, out State state);
    [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(uint index, out State state);
    [DllImport("xinput1_4.dll")] private static extern uint XInputSetState(uint index, ref Vibration vibration);

    private static bool _plain, _missing;

    private static bool Read(uint index, out uint down)
    {
        down = 0;
        if (_missing) return false;
        try
        {
            State s;
            uint code;
            if (_plain) code = XInputGetState(index, out s);
            else
            {
                try { code = XInputGetStateEx(index, out s); }
                catch (EntryPointNotFoundException) { _plain = true; code = XInputGetState(index, out s); }
            }
            if (code != 0) return false;
            down = s.Buttons | (s.LeftTrigger > 150 ? L2 : 0) | (s.RightTrigger > 150 ? R2 : 0);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _missing = true;
            Log.Warn($"XInput isn't here, so controller buttons can't save clips: {ex.Message}");
            return false;
        }
    }

    private static void Vibrate(uint index, ushort left, ushort right)
    {
        try
        {
            var v = new Vibration { Left = left, Right = right };
            XInputSetState(index, ref v);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* no rumble then */ }
    }
}

/// <summary>Pocket's keyboard shortcuts as Windows wants them.</summary>
public static class HandheldKeys
{
    /// <summary>"ctrl+shift+f9" as RegisterHotKey's modifiers and virtual key, or null when Windows can't watch for it.</summary>
    public static (bool Ctrl, bool Alt, bool Shift, bool Win, uint Key)? Parse(string? combo)
    {
        bool ctrl = false, alt = false, shift = false, win = false;
        uint key = 0;
        foreach (var part in (combo ?? "").ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part)
            {
                case "ctrl" or "rctrl": ctrl = true; continue;
                case "alt" or "ralt": alt = true; continue;
                case "shift" or "rshift": shift = true; continue;
                case "super" or "rsuper": win = true; continue;
            }
            if (key != 0 || Key(part) is not { } vk) return null; // RegisterHotKey takes one key besides the modifiers
            key = vk;
        }
        if (key == 0) return null;
        // On its own only a key nothing else uses: anything else would be taken away from every game.
        var spare = key is >= 0x7C and <= 0x87 or 0x2C or 0x91 or 0x13;
        return ctrl || alt || shift || win || spare ? (ctrl, alt, shift, win, key) : null;
    }

    private static uint? Key(string name)
    {
        if (name.Length == 1 && name[0] is >= 'a' and <= 'z' or >= '0' and <= '9') return char.ToUpperInvariant(name[0]);
        if (name.Length > 1 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out var n) && n is >= 1 and <= 24) return (uint)(0x70 + n - 1);
        return name switch
        {
            "esc" => 0x1B, "backspace" => 0x08, "tab" => 0x09, "enter" => 0x0D, "space" => 0x20, "capslock" => 0x14, "menu" => 0x5D,
            "pageup" => 0x21, "pagedown" => 0x22, "end" => 0x23, "home" => 0x24, "left" => 0x25, "up" => 0x26, "right" => 0x27, "down" => 0x28,
            "print" => 0x2C, "insert" => 0x2D, "delete" => 0x2E, "scrolllock" => 0x91, "pause" => 0x13,
            "semicolon" => 0xBA, "equal" => 0xBB, "comma" => 0xBC, "minus" => 0xBD, "period" => 0xBE, "slash" => 0xBF, "grave" => 0xC0,
            "leftbrace" => 0xDB, "backslash" => 0xDC, "rightbrace" => 0xDD, "apostrophe" => 0xDE,
            _ => null,
        };
    }
}

/// <summary>Whether this computer runs on its battery right now.</summary>
public static class BatteryPower
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte AcLine, BatteryFlag, Percent, Saver; public uint Life, FullLife; }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    public static bool OnBattery
    {
        get
        {
            try { return OperatingSystem.IsWindows() && GetSystemPowerStatus(out var s) && s.AcLine == 0; }
            catch { return false; }
        }
    }
}

using System.Runtime.InteropServices;

namespace Pocket.Core;

/// <summary>One input device under /dev/input, as /proc/bus/input/devices describes it.</summary>
public sealed record InputDevice(string Name, string EventPath, bool IsPad, bool IsKeyboard)
{
    /// <summary>Has force feedback with a rumble effect (FF_RUMBLE, bit 0x50 of its FF bits).</summary>
    public bool CanRumble { get; init; }

    /// <summary>
    /// Parses /proc/bus/input/devices. A gamepad has BTN_SOUTH (0x130) in its key bits; a keyboard
    /// has the letter keys. Steam's virtual pads and keyboards show up here like real ones, which
    /// is the point: whatever a button is mapped to in Steam Input is what's seen.
    /// </summary>
    public static IReadOnlyList<InputDevice> Parse(string text)
    {
        var list = new List<InputDevice>();
        foreach (var block in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string name = "", handlers = "", keys = "", ff = "";
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("N: Name=", StringComparison.Ordinal))
                {
                    name = line[8..].Trim().Trim('"');
                }
                else if (line.StartsWith("H: Handlers=", StringComparison.Ordinal))
                {
                    handlers = line[12..];
                }
                else if (line.StartsWith("B: KEY=", StringComparison.Ordinal))
                {
                    keys = line[7..].Trim();
                }
                else if (line.StartsWith("B: FF=", StringComparison.Ordinal))
                {
                    ff = line[6..].Trim();
                }
            }
            var ev = handlers.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(h => h.StartsWith("event", StringComparison.Ordinal));
            if (ev == null || keys.Length == 0)
            {
                continue;
            }
            var pad = HasBit(keys, 0x130);
            var keyboard = !pad && HasBit(keys, 30) && HasBit(keys, 16) && HasBit(keys, 57);  // A, Q and Space
            if (pad || keyboard)
            {
                list.Add(new InputDevice(name, "/dev/input/" + ev, pad, keyboard) { CanRumble = ff.Length > 0 && HasBit(ff, 0x50) });
            }
        }
        return list;
    }

    /// <summary>The KEY bitmap is hex words, most significant first, 64 bits each on x86_64.</summary>
    internal static bool HasBit(string hexWords, int bit)
    {
        var words = hexWords.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var index = words.Length - 1 - bit / 64;
        return index >= 0 && ulong.TryParse(words[index], System.Globalization.NumberStyles.HexNumber, null, out var w) && (w >> (bit % 64) & 1) == 1;
    }

    /// <summary>Every input device's name, for the log (also the ones that are neither pad nor keyboard).</summary>
    public static IReadOnlyList<string> Names()
    {
        try
        {
            return File.ReadAllText("/proc/bus/input/devices").Split('\n')
                .Where(l => l.StartsWith("N: Name=", StringComparison.Ordinal)).Select(l => l[8..].Trim().Trim('"')).Distinct().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<InputDevice> List()
    {
        try
        {
            return Parse(File.ReadAllText("/proc/bus/input/devices"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>
/// Listens to gamepads and keyboards straight from the kernel (evdev), which is the only place a
/// background program sees presses while a game has the screen in Game Mode. Each device gets one
/// blocking reader thread that sleeps until a button moves, so the cost while playing is nil.
/// Gamepads are readable by the logged-in user everywhere; keyboards need the one-time permission
/// the installer sets up (a udev rule), and without it keyboard binds simply don't fire.
/// </summary>
public sealed class EvdevListener : IDisposable
{
    private const int EvKey = 1, EvAbs = 3;
    // Pseudo button codes for analog triggers and the d-pad hat, so combos can use them.
    private const int TriggerL = 0x138, TriggerR = 0x139, DUp = 0x220, DDown = 0x221, DLeft = 0x222, DRight = 0x223;

    private readonly Dictionary<string, Reader> _readers = new();
    private readonly Dictionary<string, HidReader> _hid = new();
    private readonly HashSet<string> _hidNoted = new();
    private readonly HashSet<string> _hidIgnored = new();
    private readonly object _gate = new();
    private readonly Action<bool, int, bool> _onButton;
    private volatile bool _stop;
    private readonly Thread _scan;

    public int Pads { get; private set; }
    public int Keyboards { get; private set; }
    /// <summary>Controllers whose back buttons are being read below Steam.</summary>
    public int BackButtonDevices { get; private set; }
    /// <summary>
    /// Read back buttons (L4, R4, L5, R5) from the controller's own reports as well. Only switched on
    /// while a bind uses one: a Deck style controller reports a few hundred times a second.
    /// </summary>
    public volatile bool WantBackButtons;
    /// <summary>Keyboards are there but none could be opened.</summary>
    public bool KeyboardsBlocked { get; private set; }

    /// <param name="onButton">(isPad, code, pressed), called on a reader thread.</param>
    public EvdevListener(Action<bool, int, bool> onButton, bool backButtons = false)
    {
        _onButton = onButton;
        WantBackButtons = backButtons;
        _scan = new Thread(ScanLoop) { IsBackground = true, Name = "input scan" };
        _scan.Start();
    }

    /// <summary>Devices come and go (Steam makes a virtual pad per game, Bluetooth pads sleep): look again every few seconds.</summary>
    private void ScanLoop()
    {
        // Once, for the log: which controllers are here, so a new one can be recognised from a log alone.
        foreach (var d in HidrawDevice.List())
        {
            AppLog.Info($"input: hid '{d.Name}' {d.Vendor:x4}:{d.Product:x4} {System.IO.Path.GetFileName(d.Path)}{(d.Virtual ? " virtual" : "")}{(d.Kind != BackButtons.Kind.None ? ", back buttons: " + d.Kind : "")}");
        }
        AppLog.Info("input: devices: " + string.Join("; ", InputDevice.Names()));
        while (!_stop)
        {
            try
            {
                Rescan();
            }
            catch (Exception e)
            {
                AppLog.Warn("input scan: " + e.Message);
            }
            for (var i = 0; i < 30 && !_stop; i++)
            {
                Thread.Sleep(100);
            }
        }
    }

    private void Rescan()
    {
        var devices = InputDevice.List();
        var blocked = 0;
        lock (_gate)
        {
            foreach (var gone in _readers.Where(r => r.Value.Dead || devices.All(d => d.EventPath != r.Key)).Select(r => r.Key).ToList())
            {
                _readers[gone].Stop();
                _readers.Remove(gone);
            }
            foreach (var d in devices)
            {
                if (_readers.ContainsKey(d.EventPath))
                {
                    continue;
                }
                var r = Reader.Open(d, this);
                if (r != null)
                {
                    _readers[d.EventPath] = r;
                    AppLog.Info($"input: listening to {(d.IsPad ? "pad" : "keyboard")} '{d.Name}' ({d.EventPath})");
                }
                else if (d.IsKeyboard)
                {
                    blocked++;
                }
            }
            Pads = _readers.Values.Count(r => r.Device.IsPad);
            Keyboards = _readers.Values.Count(r => r.Device.IsKeyboard);
            KeyboardsBlocked = Keyboards == 0 && blocked > 0;
            RescanHid();
        }
    }

    private void RescanHid()
    {
        var devices = WantBackButtons ? HidrawDevice.List().Where(d => d.Kind != BackButtons.Kind.None).ToList() : [];
        _hidIgnored.RemoveWhere(p => devices.All(d => d.Path != p));
        devices.RemoveAll(d => _hidIgnored.Contains(d.Path));
        foreach (var gone in _hid.Where(r => r.Value.Dead || devices.All(d => d.Path != r.Key)).Select(r => r.Key).ToList())
        {
            if (_hid[gone].Ignore)
            {
                _hidIgnored.Add(gone);
                devices.RemoveAll(d => d.Path == gone);
            }
            _hid[gone].Stop();
            _hid.Remove(gone);
        }
        bool? steam = null;
        foreach (var d in devices)
        {
            if (_hid.ContainsKey(d.Path))
            {
                continue;
            }
            if (d.NeedsSteam && !(steam ??= HidrawDevice.SteamRunning()))
            {
                continue;
            }
            var r = HidReader.Open(d, this);
            if (r != null)
            {
                _hid[d.Path] = r;
            }
            if (_hidNoted.Add(d.Path + (r != null)))
            {
                AppLog.Info(r != null
                    ? $"input: reading back buttons from '{d.Name}' ({d.Path})"
                    : $"input: can't open '{d.Name}' ({d.Path}) for back buttons");
            }
        }
        BackButtonDevices = _hid.Count;
    }

    public void Dispose()
    {
        _stop = true;
        lock (_gate)
        {
            foreach (var r in _readers.Values)
            {
                r.Stop();
            }
            _readers.Clear();
            foreach (var r in _hid.Values)
            {
                r.Stop();
            }
            _hid.Clear();
        }
    }

    /// <summary>Reads one controller's raw reports and turns its back buttons into pad button presses.</summary>
    private sealed class HidReader
    {
        private readonly FileStream _stream;
        private readonly EvdevListener _owner;
        private readonly HidrawDevice _device;
        public volatile bool Dead;
        /// <summary>It turned out not to be a controller: don't open it again.</summary>
        public volatile bool Ignore;

        private HidReader(HidrawDevice device, FileStream stream, EvdevListener owner)
        {
            _device = device;
            _stream = stream;
            _owner = owner;
            new Thread(Run) { IsBackground = true, Name = "input " + device.Path }.Start();
        }

        public static HidReader? Open(HidrawDevice d, EvdevListener owner)
        {
            try
            {
                return new HidReader(d, new FileStream(d.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None), owner);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        public void Stop()
        {
            Dead = true;
            try
            {
                _stream.Dispose();
            }
            catch (IOException)
            {
            }
        }

        private void Run()
        {
            var buf = new byte[256];
            var held = 0;
            var seen = 0;
            var strange = 0;
            var known = false;
            try
            {
                while (!Dead)
                {
                    var n = _stream.Read(buf, 0, buf.Length);  // one report per read
                    if (n <= 0)
                    {
                        break;
                    }
                    var now = BackButtons.Read(_device.Kind, buf.AsSpan(0, n));
                    if (now < 0)
                    {
                        // Some other kind of device: after enough reports that aren't a controller's, leave it alone.
                        if (!known && ++strange > 500)
                        {
                            AppLog.Info($"input: '{_device.Name}' isn't a controller with back buttons, leaving it");
                            Ignore = true;
                            break;
                        }
                        continue;
                    }
                    if (!known)
                    {
                        known = true;
                        AppLog.Info($"input: '{_device.Name}' sends controller reports");
                    }
                    if (now == held)
                    {
                        continue;
                    }
                    foreach (var (bit, code) in BackButtons.Codes)
                    {
                        if (((now ^ held) & bit) == 0)
                        {
                            continue;
                        }
                        if ((seen & bit) == 0)
                        {
                            seen |= bit;
                            AppLog.Info($"input: back button {Binds.PadName(code)?.ToUpperInvariant()} seen on '{_device.Name}'");
                        }
                        _owner._onButton(true, code, (now & bit) != 0);
                    }
                    held = now;
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
            }
            foreach (var (bit, code) in BackButtons.Codes)
            {
                if ((held & bit) != 0)
                {
                    _owner._onButton(true, code, false);
                }
            }
            Dead = true;
        }
    }

    private sealed class Reader
    {
        private readonly FileStream _stream;
        private readonly EvdevListener _owner;
        private int _hatX, _hatY;
        private bool _lt, _rt;
        public InputDevice Device { get; }
        public volatile bool Dead;

        private Reader(InputDevice device, FileStream stream, EvdevListener owner)
        {
            Device = device;
            _stream = stream;
            _owner = owner;
            new Thread(Run) { IsBackground = true, Name = "input " + device.EventPath }.Start();
        }

        public static Reader? Open(InputDevice d, EvdevListener owner)
        {
            try
            {
                return new Reader(d, new FileStream(d.EventPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 24 * 16, FileOptions.None), owner);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        public void Stop()
        {
            Dead = true;
            try
            {
                _stream.Dispose();
            }
            catch (IOException)
            {
            }
        }

        private void Emit(int code, bool pressed) => _owner._onButton(Device.IsPad, code, pressed);

        private void Run()
        {
            // struct input_event on 64-bit: 16 bytes of time, u16 type, u16 code, s32 value.
            var buf = new byte[24];
            try
            {
                while (!Dead)
                {
                    var got = 0;
                    while (got < 24)
                    {
                        var n = _stream.Read(buf, got, 24 - got);
                        if (n <= 0)
                        {
                            throw new EndOfStreamException();
                        }
                        got += n;
                    }
                    var type = MemoryMarshal.Read<ushort>(buf.AsSpan(16));
                    var code = MemoryMarshal.Read<ushort>(buf.AsSpan(18));
                    var value = MemoryMarshal.Read<int>(buf.AsSpan(20));
                    if (type == EvKey)
                    {
                        if (value != 2)  // 2 = the kernel's key repeat
                        {
                            Emit(Device.IsPad ? Binds.NormalizePad(code) : Binds.NormalizeKey(code), value != 0);
                        }
                    }
                    else if (type == EvAbs && Device.IsPad)
                    {
                        Axis(code, value);
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException or UnauthorizedAccessException)
            {
                // unplugged, asleep, or Steam replaced its virtual pad: the scan picks up what comes next
            }
            Dead = true;
        }

        private void Axis(int code, int value)
        {
            switch (code)
            {
                case Binds.AbsHatX:
                    Hat(ref _hatX, value, DLeft, DRight);
                    break;
                case Binds.AbsHatY:
                    Hat(ref _hatY, value, DUp, DDown);
                    break;
                case Binds.AbsZ:
                    Trigger(ref _lt, value, TriggerL);
                    break;
                case Binds.AbsRz:
                    Trigger(ref _rt, value, TriggerR);
                    break;
            }
        }

        private void Hat(ref int state, int value, int negative, int positive)
        {
            var now = Math.Sign(value);
            if (now == state)
            {
                return;
            }
            if (state != 0)
            {
                Emit(state < 0 ? negative : positive, false);
            }
            if (now != 0)
            {
                Emit(now < 0 ? negative : positive, true);
            }
            state = now;
        }

        /// <summary>Triggers report 0-255 (xpad) or 0-32767; past roughly half counts as held.</summary>
        private void Trigger(ref bool state, int value, int code)
        {
            var on = state ? value > 40 : value > 120;
            if (on != state)
            {
                state = on;
                Emit(code, on);
            }
        }
    }
}

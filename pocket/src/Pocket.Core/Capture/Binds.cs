namespace Pocket.Core;

/// <summary>
/// Binds as they're stored in settings and shown on screen. A controller bind is a set of buttons
/// held together ("select" + "r3"); a keyboard bind is a set of keys ("ctrl+shift+f9", or one key
/// such as "f13" for a back paddle mapped in Steam Input). Names are lower case and stable.
/// </summary>
public static class Binds
{
    /// <summary>Linux evdev button codes for gamepads, by our names.</summary>
    public static readonly IReadOnlyDictionary<string, int> PadCodes = new Dictionary<string, int>
    {
        ["a"] = 0x130, ["b"] = 0x131, ["x"] = 0x133, ["y"] = 0x134,  // as xpad and Steam's virtual pads report them (BTN_A, BTN_B, BTN_X, BTN_Y)
        ["l1"] = 0x136, ["r1"] = 0x137, ["l2"] = 0x138, ["r2"] = 0x139,
        ["select"] = 0x13a, ["start"] = 0x13b, ["guide"] = 0x13c, ["l3"] = 0x13d, ["r3"] = 0x13e,
        ["up"] = 0x220, ["down"] = 0x221, ["left"] = 0x222, ["right"] = 0x223,
        // Back buttons, as current kernels report them for the Steam Deck and Xbox Elite pads
        // (BTN_GRIPL, GRIPR, GRIPL2, GRIPR2). They are also read below Steam, see BackButtons.
        ["l4"] = 0x224, ["r4"] = 0x225, ["l5"] = 0x226, ["r5"] = 0x227,
        // 8BitDo's paddles only exist in the controller's own reports; these codes are ours.
        ["pl"] = 0x2f0, ["pr"] = 0x2f1,
    };

    /// <summary>
    /// Older kernels report the Deck's back buttons as BTN_TRIGGER_HAPPY1 to 4 (L4, R4, L5, R5) and an
    /// Elite pad's paddles as 5 to 8 (upper right, lower right, upper left, lower left).
    /// </summary>
    public static int NormalizePad(int code) => code switch
    {
        >= 0x2c0 and <= 0x2c3 => 0x224 + (code - 0x2c0),
        0x2c4 => 0x225, 0x2c5 => 0x227, 0x2c6 => 0x224, 0x2c7 => 0x226,
        _ => code,
    };

    /// <summary>
    /// Buttons we have no name for (a generic controller's extra buttons) are kept by their code:
    /// "x2c8". Whatever the controller sends can be a bind.
    /// </summary>
    public static bool IsExtra(string name, out int code)
    {
        code = 0;
        return name.Length is >= 4 and <= 5 && name[0] == 'x'
            && int.TryParse(name.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out code)
            && code is >= 0x100 and < 0x300 && !PadCodes.Values.Contains(code);
    }

    /// <summary>
    /// A back button is out of the way enough to be a bind on its own. So is any button beyond the
    /// standard set: an 8BitDo Ultimate sends its paddles as BTN_C and BTN_Z ("x132", "x135").
    /// </summary>
    public static bool IsBackButton(string name) =>
        name is "l4" or "r4" or "l5" or "r5" or "pl" or "pr" || IsExtra(name, out _);

    /// <summary>Keys nothing else uses, which may be a keyboard bind on their own: F13 to F24, Print Screen, Scroll Lock, Pause.</summary>
    public static bool IsSpareKey(int code) => code is >= 183 and <= 194 or 99 or 70 or 119;

    /// <summary>Analog triggers and the d-pad hat arrive as axes; these pseudo buttons are made from them.</summary>
    public const int AbsZ = 0x02, AbsRz = 0x05, AbsHatX = 0x10, AbsHatY = 0x11;

    public static readonly IReadOnlyDictionary<string, int> KeyCodes = BuildKeys();

    private static Dictionary<string, int> BuildKeys()
    {
        var k = new Dictionary<string, int>
        {
            ["esc"] = 1, ["minus"] = 12, ["equal"] = 13, ["backspace"] = 14, ["tab"] = 15, ["enter"] = 28,
            ["ctrl"] = 29, ["shift"] = 42, ["alt"] = 56, ["space"] = 57, ["capslock"] = 58,
            ["rctrl"] = 97, ["rshift"] = 54, ["ralt"] = 100, ["super"] = 125, ["rsuper"] = 126, ["menu"] = 127,
            ["home"] = 102, ["up"] = 103, ["pageup"] = 104, ["left"] = 105, ["right"] = 106, ["end"] = 107, ["down"] = 108,
            ["pagedown"] = 109, ["insert"] = 110, ["delete"] = 111, ["print"] = 99, ["scrolllock"] = 70, ["pause"] = 119,
            ["comma"] = 51, ["period"] = 52, ["slash"] = 53, ["semicolon"] = 39, ["apostrophe"] = 40, ["grave"] = 41,
            ["leftbrace"] = 26, ["rightbrace"] = 27, ["backslash"] = 43,
            ["f11"] = 87, ["f12"] = 88,
        };
        var rows = new[] { ("1234567890", 2), ("qwertyuiop", 16), ("asdfghjkl", 30), ("zxcvbnm", 44) };
        foreach (var (chars, first) in rows)
        {
            for (var i = 0; i < chars.Length; i++)
            {
                k[chars[i].ToString()] = first + i;
            }
        }
        for (var i = 1; i <= 10; i++)
        {
            k["f" + i] = 58 + i;
        }
        for (var i = 13; i <= 24; i++)
        {
            k["f" + i] = 183 + (i - 13);
        }
        return k;
    }

    private static readonly Dictionary<int, int> ModifierTwin = new() { [97] = 29, [54] = 42, [100] = 56, [126] = 125 };

    /// <summary>Right-hand modifiers count as their left twin, so "ctrl" means either Ctrl key.</summary>
    public static int NormalizeKey(int code) => ModifierTwin.GetValueOrDefault(code, code);

    public static bool IsModifier(int code) => NormalizeKey(code) is 29 or 42 or 56 or 125;

    /// <summary>"ctrl+shift+f9" -> key codes; null when a name isn't known or nothing but modifiers is listed.</summary>
    public static HashSet<int>? ParseKeys(string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo))
        {
            return null;
        }
        var set = new HashSet<int>();
        foreach (var part in combo.ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!KeyCodes.TryGetValue(part, out var code))
            {
                return null;
            }
            set.Add(NormalizeKey(code));
        }
        return set.Count > 0 && set.Any(c => !IsModifier(c)) ? set : null;
    }

    /// <summary>Key names to codes, skipping names that aren't known (for showing a combo while it is being pressed).</summary>
    public static List<int>? ParseKeysLoose(IEnumerable<string> names)
    {
        var list = names.Where(n => KeyCodes.ContainsKey(n)).Select(n => NormalizeKey(KeyCodes[n])).Distinct().ToList();
        return list.Count > 0 ? list : null;
    }

    public static HashSet<int>? ParsePad(IEnumerable<string>? buttons)
    {
        var set = new HashSet<int>();
        foreach (var b in buttons ?? [])
        {
            if (!PadCodes.TryGetValue(b.ToLowerInvariant(), out var code) && !IsExtra(b.ToLowerInvariant(), out code))
            {
                return null;
            }
            set.Add(code);
        }
        return set.Count > 0 ? set : null;
    }

    public static string? KeyName(int code)
    {
        code = NormalizeKey(code);
        return KeyCodes.FirstOrDefault(kv => kv.Value == code && !kv.Key.StartsWith('r') || kv.Value == code && kv.Key.Length == 1).Key
            ?? KeyCodes.FirstOrDefault(kv => kv.Value == code).Key;
    }

    public static string? PadName(int code) =>
        PadCodes.FirstOrDefault(kv => kv.Value == code).Key ?? (code is >= 0x100 and < 0x300 ? "x" + code.ToString("x3", System.Globalization.CultureInfo.InvariantCulture) : null);

    /// <summary>Modifiers first, then the rest: "ctrl+shift+f9".</summary>
    public static string FormatKeys(IEnumerable<int> codes)
    {
        var order = new[] { 29, 42, 56, 125 };
        var list = codes.Select(NormalizeKey).Distinct().ToList();
        return string.Join('+', list.OrderBy(c => Array.IndexOf(order, c) is var i and >= 0 ? i : 99).ThenBy(c => c).Select(KeyName).Where(n => n != null));
    }

    /// <summary>How a key reads on screen: "Ctrl + Shift + F9".</summary>
    public static string ShowKeys(string combo) => string.Join(" + ", combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Length <= 3 && p.StartsWith('f') || p.Length == 1
        ? p.ToUpperInvariant()
        : char.ToUpperInvariant(p[0]) + p[1..]));
}

/// <summary>
/// Follows which buttons or keys are down and says when a combo was completed: every member held,
/// fired once on the press that completes it, and not again until one of them is released.
/// For keyboards, extra modifiers held make it a different combo (Ctrl+Shift+F9 isn't Ctrl+F9).
/// </summary>
public sealed class ComboTracker
{
    private readonly HashSet<int> _down = new();
    private readonly List<(string Name, HashSet<int> Codes, bool Exact)> _combos = new();
    private readonly HashSet<string> _latched = new();

    public void Set(string name, HashSet<int>? codes, bool exactModifiers)
    {
        _combos.RemoveAll(c => c.Name == name);
        if (codes is { Count: > 0 })
        {
            _combos.Add((name, codes, exactModifiers));
        }
        _latched.Remove(name);
    }

    public void Clear() => _down.Clear();

    /// <summary>Feeds one press or release. Returns the names of the combos this press completed.</summary>
    public IReadOnlyList<string> Feed(int code, bool pressed)
    {
        if (!pressed)
        {
            _down.Remove(code);
            _latched.RemoveWhere(n => _combos.Any(c => c.Name == n && c.Codes.Contains(code)));
            return [];
        }
        if (!_down.Add(code))
        {
            return [];  // auto-repeat
        }
        List<string>? fired = null;
        foreach (var (name, codes, exact) in _combos)
        {
            if (!codes.Contains(code) || _latched.Contains(name) || !codes.IsSubsetOf(_down))
            {
                continue;
            }
            if (exact && _down.Any(d => Binds.IsModifier(d) && !codes.Contains(d)))
            {
                continue;
            }
            _latched.Add(name);
            (fired ??= []).Add(name);
        }
        return fired ?? (IReadOnlyList<string>)[];
    }
}

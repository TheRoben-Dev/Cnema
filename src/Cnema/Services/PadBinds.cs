namespace Cnema.Services;

/// <summary>
/// Controller combos as they're stored in settings and shown on screen: a set of buttons held together
/// ("select" + "r3"), or one back button. Names are lower case, stable, and the same as Savefile Pocket's.
/// </summary>
public static class PadBinds
{
    /// <summary>Button codes by our names. They are Linux's own (evdev); the other systems' buttons are turned into these.</summary>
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

    /// <summary>Analog triggers and the d-pad hat arrive as axes; these pseudo buttons are made from them.</summary>
    public const int AbsZ = 0x02, AbsRz = 0x05, AbsHatX = 0x10, AbsHatY = 0x11;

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

    public static string? PadName(int code) =>
        PadCodes.FirstOrDefault(kv => kv.Value == code).Key ?? (code is >= 0x100 and < 0x300 ? "x" + code.ToString("x3", System.Globalization.CultureInfo.InvariantCulture) : null);

    /// <summary>How a combo reads on screen: "Select + R3".</summary>
    public static string Show(IEnumerable<string> combo) => string.Join(" + ", combo.Select(ShowOne));

    private static string ShowOne(string name) => name.ToLowerInvariant() switch
    {
        "up" => "↑", "down" => "↓", "left" => "←", "right" => "→",
        "select" => "Select", "start" => "Start", "guide" => "Guide",
        "pl" => "PL", "pr" => "PR",
        var n when IsExtra(n, out var code) => F("Button {0}", code.ToString("X", System.Globalization.CultureInfo.InvariantCulture)),
        var n => n.ToUpperInvariant(),
    };

    /// <summary>Two combos of the same buttons, in any order.</summary>
    public static bool Same(IEnumerable<string> a, IEnumerable<string> b) =>
        ParsePad(a) is { } x && ParsePad(b) is { } y && x.SetEquals(y);

    /// <summary>Uses a button that is only heard below Steam, in the controller's own reports (Linux).</summary>
    public static bool UsesBackButtons(IEnumerable<string> combo) =>
        combo.Any(b => BackButtons.Codes.Any(c => PadName(c.Code) == b.ToLowerInvariant()));
}

/// <summary>
/// Follows which buttons are down and says when a combo was completed: every member held, fired once on the
/// press that completes it, and not again until one of them is released.
/// </summary>
public sealed class PadCombos
{
    private readonly HashSet<int> _down = new();
    private readonly List<(string Name, HashSet<int> Codes)> _combos = new();
    private readonly HashSet<string> _latched = new();

    public void Set(string name, HashSet<int>? codes)
    {
        _combos.RemoveAll(c => c.Name == name);
        if (codes is { Count: > 0 })
        {
            _combos.Add((name, codes));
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
        foreach (var (name, codes) in _combos)
        {
            if (!codes.Contains(code) || _latched.Contains(name) || !codes.IsSubsetOf(_down))
            {
                continue;
            }
            _latched.Add(name);
            (fired ??= []).Add(name);
        }
        return fired ?? (IReadOnlyList<string>)[];
    }
}

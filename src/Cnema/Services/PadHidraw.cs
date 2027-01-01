using System.Globalization;

// Kept the same as Savefile Pocket's (pocket/src/Pocket.Core/Capture/Hidraw.cs), where it was tried on real handhelds.

namespace Cnema.Services;

/// <summary>
/// Back buttons and paddles (L4, R4, L5, R5, PL, PR; "M1" and "M2" on a ROG Ally) read straight
/// from the controller's own reports, below Steam. Steam talks to a Steam Deck style controller over hidraw and decides
/// itself what each button does, so a back button that is set to nothing in Steam never shows up
/// as a button press anywhere else. hidraw can be read by several programs at once, though, so we
/// read the same reports and pick out just those buttons. Handhelds such as the ROG Ally and
/// Legion Go present themselves to Steam as a Steam Deck (or DualSense Edge) controller on
/// SteamOS, which is why this covers them too.
/// </summary>
public static class BackButtons
{
    public enum Kind
    {
        None,
        /// <summary>Steam Deck, and handhelds that show up as one (ROG Ally, Legion Go and others on SteamOS).</summary>
        Deck,
        /// <summary>The first Steam Controller, wired or through its dongle.</summary>
        SteamController,
        /// <summary>The 2026 Steam Controller.</summary>
        SteamController2,
        /// <summary>DualSense Edge, and handhelds that show up as one.</summary>
        Edge,
        /// <summary>8BitDo Pro 2, Pro 3, Ultimate 2 and Ultimate 3-mode in their Bluetooth or D-input mode.</summary>
        EightBitDo,
        /// <summary>8BitDo Ultimate 2C over Bluetooth.</summary>
        EightBitDo2CBluetooth,
        /// <summary>8BitDo Ultimate 2C wired or through its dongle.</summary>
        EightBitDo2C,
    }

    /// <summary>Bits of the value <see cref="Read"/> returns, and the pad codes they become.</summary>
    public const int L4 = 1, R4 = 2, L5 = 4, R5 = 8, PL = 16, PR = 32;

    public static readonly (int Bit, int Code)[] Codes =
    [
        (L4, PadBinds.PadCodes["l4"]), (R4, PadBinds.PadCodes["r4"]), (L5, PadBinds.PadCodes["l5"]), (R5, PadBinds.PadCodes["r5"]),
        (PL, PadBinds.PadCodes["pl"]), (PR, PadBinds.PadCodes["pr"]),
    ];

    public static Kind Of(int vendor, int product) => (vendor, product) switch
    {
        (0x28DE, 0x1205) => Kind.Deck,
        (0x28DE, 0x1102 or 0x1142) => Kind.SteamController,
        (0x28DE, >= 0x1302 and <= 0x1305) => Kind.SteamController2,
        (0x054C, 0x0DF2) => Kind.Edge,
        (0x2DC8, 0x6003 or 0x6006 or 0x6009 or 0x6011 or 0x6012 or 0x202F) => Kind.EightBitDo,
        (0x2DC8, 0x301B) => Kind.EightBitDo2CBluetooth,
        (0x2DC8, 0x301C or 0x301D) => Kind.EightBitDo2C,
        _ => Kind.None,
    };

    /// <summary>Valve's controllers go quiet for everyone else while Steam has them open, and must only be opened then.</summary>
    public static bool NeedsSteam(Kind kind) => kind is Kind.Deck or Kind.SteamController or Kind.SteamController2;

    private static int Bit(ReadOnlySpan<byte> r, int at, int mask, int button) => (r[at] & mask) != 0 ? button : 0;

    /// <summary>The back buttons held in one input report, or -1 when the report isn't a controller state.</summary>
    public static int Read(Kind kind, ReadOnlySpan<byte> r)
    {
        switch (kind)
        {
            case Kind.Deck:
                // 64 bytes: 01 00 09 (Deck state). Byte 9 bit 7 = L5, byte 10 bit 0 = R5, byte 13 bit 1 = L4, bit 2 = R4 (as in the kernel's hid-steam).
                if (r.Length < 14 || r[0] != 1 || r[1] != 0 || r[2] != 9)
                {
                    return -1;
                }
                return Bit(r, 13, 0x02, L4) | Bit(r, 13, 0x04, R4) | Bit(r, 9, 0x80, L5) | Bit(r, 10, 0x01, R5);
            case Kind.SteamController:
                // 64 bytes: 01 00 01 (controller state). Byte 9 bit 7 = left grip, byte 10 bit 0 = right grip.
                if (r.Length < 11 || r[0] != 1 || r[1] != 0 || r[2] != 1)
                {
                    return -1;
                }
                return Bit(r, 9, 0x80, L4) | Bit(r, 10, 0x01, R4);
            case Kind.SteamController2:
                // 54 or 46 byte state reports. Byte 2 bit 7 = R4, byte 3 bit 0 = R5, byte 4 bit 1 = L4, bit 2 = L5.
                if (r.Length != 54 && r.Length != 46)
                {
                    return -1;
                }
                return Bit(r, 4, 0x02, L4) | Bit(r, 2, 0x80, R4) | Bit(r, 4, 0x04, L5) | Bit(r, 3, 0x01, R5);
            case Kind.Edge:
            {
                // USB report 01 has the third button byte at 10, Bluetooth report 31 one further on. Bits 6 and 7 are the paddles, 4 and 5 the Fn buttons.
                var at = r.Length > 0 && r[0] == 0x01 ? 10 : r.Length > 0 && r[0] == 0x31 ? 11 : -1;
                if (at < 0 || r.Length <= at)
                {
                    return -1;
                }
                return Bit(r, at, 0x40, L4) | Bit(r, at, 0x80, R4) | Bit(r, at, 0x10, L5) | Bit(r, at, 0x20, R5);
            }
            case Kind.EightBitDo:
                // Reports 01 (Bluetooth), 03 and 04 (USB), as SDL reads them. Byte 8: 0x20 = left paddle, 0x04 = right paddle.
                // Byte 10 has the extra L4 and R4 buttons of the models that have them.
                if (r.Length < 10 || r[0] is not (0x01 or 0x03 or 0x04))
                {
                    return -1;
                }
                return Bit(r, 8, 0x20, PL) | Bit(r, 8, 0x04, PR) | (r.Length > 10 ? Bit(r, 10, 0x01, L4) | Bit(r, 10, 0x02, R4) : 0);
            case Kind.EightBitDo2CBluetooth:
                if (r.Length < 10 || r[0] is not (0x01 or 0x03 or 0x04))
                {
                    return -1;
                }
                return Bit(r, 8, 0x04, L4) | Bit(r, 8, 0x20, R4);
            case Kind.EightBitDo2C:
                return r.Length < 10 ? -1 : Bit(r, 1, 0x04, L4) | Bit(r, 1, 0x20, R4);
            default:
                return -1;
        }
    }
}

/// <summary>One /dev/hidraw device, as /sys/class/hidraw describes it.</summary>
public sealed record HidrawDevice(string Path, int Vendor, int Product, string Name, bool Virtual = false)
{
    /// <summary>
    /// What to read it as. A handheld's controller service (InputPlumber on SteamOS) hands Steam a made-up
    /// controller that speaks the Steam Deck's reports under the handheld's own name and ids, so a virtual
    /// device we don't know is tried as a Deck: reports that don't look like a Deck's are skipped anyway.
    /// </summary>
    public BackButtons.Kind Kind => BackButtons.Of(Vendor, Product) is var k and not BackButtons.Kind.None ? k
        : Virtual ? BackButtons.Kind.Deck : BackButtons.Kind.None;

    /// <summary>Valve's own controllers go quiet for everyone else once opened, so they are only opened while Steam has them.</summary>
    public bool NeedsSteam => BackButtons.NeedsSteam(BackButtons.Of(Vendor, Product));

    /// <summary>Parses a hidraw device's uevent ("HID_ID=0003:000028DE:00001205", "HID_NAME=…").</summary>
    public static HidrawDevice? Parse(string node, string uevent)
    {
        int vendor = 0, product = 0;
        var name = "";
        var found = false;
        foreach (var line in uevent.Split('\n'))
        {
            if (line.StartsWith("HID_ID=", StringComparison.Ordinal))
            {
                var parts = line[7..].Trim().Split(':');
                found = parts.Length == 3
                    && int.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vendor)
                    && int.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out product);
            }
            else if (line.StartsWith("HID_NAME=", StringComparison.Ordinal))
            {
                name = line[9..].Trim();
            }
        }
        return found ? new HidrawDevice("/dev/" + node, vendor, product, name) : null;
    }

    public static IReadOnlyList<HidrawDevice> List(string sys = "/sys/class/hidraw")
    {
        var list = new List<HidrawDevice>();
        try
        {
            foreach (var dir in Directory.GetDirectories(sys).OrderBy(d => d, StringComparer.Ordinal))
            {
                try
                {
                    if (Parse(System.IO.Path.GetFileName(dir), File.ReadAllText(System.IO.Path.Combine(dir, "device", "uevent"))) is { } d)
                    {
                        // Made by a program through uhid (and Bluetooth devices, which arrive the same way).
                        var real = new DirectoryInfo(dir).ResolveLinkTarget(true)?.FullName ?? "";
                        list.Add(d with { Virtual = real.Contains("/uhid/", StringComparison.Ordinal) });
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return list;
    }

    /// <summary>
    /// Whether Steam is running. A Steam Deck controller is only read below Steam while Steam has
    /// it open: without Steam the kernel's own gamepad does the job, and opening the raw device
    /// would switch that gamepad off.
    /// </summary>
    public static bool SteamRunning()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var name = System.IO.Path.GetFileName(dir);
                if (name.Length == 0 || !char.IsAsciiDigit(name[0]))
                {
                    continue;
                }
                try
                {
                    if (File.ReadAllText(System.IO.Path.Combine(dir, "comm")).Trim() == "steam")
                    {
                        return true;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return false;
    }
}

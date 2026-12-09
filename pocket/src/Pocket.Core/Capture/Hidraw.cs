using System.Globalization;

namespace Pocket.Core;

/// <summary>
/// Back buttons (L4, R4, L5, R5; "M1" and "M2" on a ROG Ally) read straight from the controller's
/// own reports, below Steam. Steam talks to a Steam Deck style controller over hidraw and decides
/// itself what each button does, so a back button that is set to nothing in Steam never shows up
/// as a button press anywhere else. hidraw can be read by several programs at once, though, so we
/// read the same reports and pick out just those buttons. Handhelds such as the ROG Ally and
/// Legion Go present themselves to Steam as a Steam Deck (or DualSense Edge) controller on
/// SteamOS, which is why this covers them too.
/// </summary>
public static class BackButtons
{
    public enum Kind { None, Deck, Edge }

    /// <summary>Bits of the value <see cref="Read"/> returns, and the pad codes they become.</summary>
    public const int L4 = 1, R4 = 2, L5 = 4, R5 = 8;

    public static readonly (int Bit, int Code)[] Codes =
    [
        (L4, Binds.PadCodes["l4"]), (R4, Binds.PadCodes["r4"]), (L5, Binds.PadCodes["l5"]), (R5, Binds.PadCodes["r5"]),
    ];

    public static Kind Of(int vendor, int product) => (vendor, product) switch
    {
        (0x28DE, 0x1205) => Kind.Deck,
        (0x054C, 0x0DF2) => Kind.Edge,
        _ => Kind.None,
    };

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
                return ((r[13] & 0x02) != 0 ? L4 : 0) | ((r[13] & 0x04) != 0 ? R4 : 0) | ((r[9] & 0x80) != 0 ? L5 : 0) | ((r[10] & 0x01) != 0 ? R5 : 0);
            case Kind.Edge:
            {
                // USB report 01 has the third button byte at 10, Bluetooth report 31 one further on. Bits 6 and 7 are the paddles, 4 and 5 the Fn buttons.
                var at = r.Length > 0 && r[0] == 0x01 ? 10 : r.Length > 0 && r[0] == 0x31 ? 11 : -1;
                if (at < 0 || r.Length <= at)
                {
                    return -1;
                }
                var b = r[at];
                return ((b & 0x40) != 0 ? L4 : 0) | ((b & 0x80) != 0 ? R4 : 0) | ((b & 0x10) != 0 ? L5 : 0) | ((b & 0x20) != 0 ? R5 : 0);
            }
            default:
                return -1;
        }
    }
}

/// <summary>One /dev/hidraw device, as /sys/class/hidraw describes it.</summary>
public sealed record HidrawDevice(string Path, int Vendor, int Product, string Name)
{
    public BackButtons.Kind Kind => BackButtons.Of(Vendor, Product);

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
                        list.Add(d);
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

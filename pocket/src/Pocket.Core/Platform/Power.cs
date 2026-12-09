namespace Pocket.Core;

/// <summary>Whether the device runs on its battery, from /sys/class/power_supply. A desktop has no battery: false.</summary>
public static class Power
{
    public static bool OnBattery(string root = "/sys/class/power_supply")
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return false;
            }
            var discharging = false;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var type = Read(dir, "type");
                if (type == "Battery" && Read(dir, "scope") != "Device")  // not a controller's or mouse's battery
                {
                    discharging |= Read(dir, "status") == "Discharging";
                }
                else if (type is "Mains" or "USB" or "USB_PD" or "USB_C" && Read(dir, "online") == "1")
                {
                    return false;
                }
            }
            return discharging;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Read(string dir, string file)
    {
        try
        {
            var path = Path.Combine(dir, file);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}

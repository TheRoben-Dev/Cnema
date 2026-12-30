using System.Globalization;

namespace Pocket.App.Ui;

/// <summary>Small formatters for times, dates and sizes, in the app's language.</summary>
public static class Fmt
{
    private static CultureInfo Culture => Loc.Current == "sv" ? CultureInfo.GetCultureInfo("sv-SE") : CultureInfo.GetCultureInfo("en-GB");

    /// <summary>"0:30", "12:05", "1:02:03".</summary>
    public static string Duration(double seconds)
    {
        var s = (int)Math.Max(0, Math.Round(seconds));
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    /// <summary>"0:30.5": with tenths, for the trimmer.</summary>
    public static string Precise(double seconds)
    {
        seconds = Math.Max(0, seconds);
        var whole = (int)seconds;
        return $"{whole / 60}:{whole % 60:00}.{(int)((seconds - whole) * 10)}";
    }

    /// <summary>"Today 21:14", "Yesterday 09:02", "12 Nov", "12 Nov 2025".</summary>
    public static string When(DateTime local)
    {
        var today = DateTime.Now.Date;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == today)
        {
            return $"{Loc.T("Today")} {time}";
        }
        if (local.Date == today.AddDays(-1))
        {
            return $"{Loc.T("Yesterday")} {time}";
        }
        return local.ToString(local.Year == today.Year ? "d MMM" : "d MMM yyyy", Culture).Replace(".", "");
    }

    /// <summary>"12 November 2026, 21:14".</summary>
    public static string Long(DateTime local) => local.ToString("d MMMM yyyy, HH:mm", Culture);

    /// <summary>"840 KB", "24 MB", "1.2 GB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Culture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", Culture) + " MB",
        _ => Math.Max(1, bytes >> 10).ToString(Culture) + " KB",
    };

    /// <summary>A folder as people write it: "~/Videos/Savefile".</summary>
    public static string Folder(string path)
    {
        var home = Main.Instance.Paths.Home.TrimEnd('/');
        if (OperatingSystem.IsWindows())
        {
            return path;  // people know C:\Users\..., not ~
        }
        return home.Length > 1 && (path == home || path.StartsWith(home + "/", StringComparison.Ordinal)) ? "~" + path[home.Length..] : path;
    }
}

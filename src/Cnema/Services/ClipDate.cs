using System.Globalization;
using System.Text.RegularExpressions;

namespace Cnema.Services;

/// <summary>
/// Reads when a clip was recorded from its file name. Savefile, OBS, ShadowPlay, Steam, Medal and the Mac's screen
/// recorder all write the date year first; names with the day or month first are left alone, as they can't be told apart.
/// </summary>
public static partial class ClipDate
{
    [GeneratedRegex(@"(?<!\d)(?<y>20\d\d)(?<s>[-._ ]?)(?<m>\d\d)\k<s>(?<d>\d\d)(?:(?:[ _T-]*|\s+at\s+)(?<h>\d{1,2})(?<t>[-._:]?)(?<n>\d\d)\k<t>(?<c>\d\d)(?:\s*(?<ap>[AP])M\b)?|(?!\d))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Stamp();

    /// <summary>The date in the name (local time there), or <paramref name="modifiedUtc"/> when there's none that makes sense.</summary>
    public static DateTime Of(string fileName, DateTime modifiedUtc)
    {
        foreach (Match m in Stamp().Matches(fileName))
        {
            if (!DateTime.TryParseExact(m.Groups["y"].Value + m.Groups["m"].Value + m.Groups["d"].Value, "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
            if (day > DateTime.Today.AddDays(1)) continue;
            if (!m.Groups["h"].Success)
            {
                // Only a day: the file's own date knows the time, if it's from that day.
                return modifiedUtc.ToLocalTime().Date == day ? modifiedUtc : Utc(day);
            }
            var (h, n, c) = (Int(m, "h"), Int(m, "n"), Int(m, "c"));
            if (m.Groups["ap"].Success) h = h % 12 + (m.Groups["ap"].Value is "P" or "p" ? 12 : 0);
            if (h > 23 || n > 59 || c > 59) continue;
            return Utc(day.Add(new TimeSpan(h, n, c)));
        }
        return modifiedUtc;
    }

    private static int Int(Match m, string group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
    private static DateTime Utc(DateTime local) => DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
}

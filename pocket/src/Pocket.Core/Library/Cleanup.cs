namespace Pocket.Core;

/// <summary>
/// Keeping the clips folder within a limit the user set: the oldest clips go to the bin first.
/// Favourites are never picked, whatever the limits say, and screenshots are left alone (they're small).
/// </summary>
public static class Cleanup
{
    /// <param name="limitBytes">All clips together may take this much; 0 = no limit.</param>
    /// <param name="maxAgeDays">Clips older than this go; 0 = keep for ever.</param>
    public static List<ClipItem> Pick(IEnumerable<ClipItem> items, long limitBytes, int maxAgeDays, DateTime now)
    {
        var clips = items.Where(i => i.Kind == ClipKind.Clip).OrderBy(i => i.Created).ToList();
        var picked = new List<ClipItem>();
        if (maxAgeDays > 0)
        {
            picked.AddRange(clips.Where(c => !c.Favourite && now - c.Created > TimeSpan.FromDays(maxAgeDays)));
        }
        if (limitBytes > 0)
        {
            var total = clips.Sum(c => c.Size) - picked.Sum(c => c.Size);
            foreach (var c in clips)
            {
                if (total <= limitBytes)
                {
                    break;
                }
                if (c.Favourite || picked.Contains(c))
                {
                    continue;
                }
                picked.Add(c);
                total -= c.Size;
            }
        }
        return picked;
    }
}

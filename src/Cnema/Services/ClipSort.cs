using Cnema.Models;

namespace Cnema.Services;

/// <summary>Ways to sort the library. The numbers are saved in the settings: add new ones at the end.</summary>
public enum SortMode { Name = 0, Modified = 1, LastPlayed = 2, Length = 3, Size = 4, BestMoments = 5, Age = 6, Game = 7 }

public static class ClipSort
{
    /// <summary>The order they're listed in.</summary>
    public static readonly SortMode[] Menu =
    {
        SortMode.Age, SortMode.Name, SortMode.Game, SortMode.BestMoments, SortMode.LastPlayed, SortMode.Length, SortMode.Size, SortMode.Modified,
    };

    public static string Label(SortMode mode) => mode switch
    {
        SortMode.Age => "Clip age",
        SortMode.Game => "Game",
        SortMode.BestMoments => "Best moments",
        SortMode.LastPlayed => "Last played",
        SortMode.Length => "Length",
        SortMode.Size => "File size",
        SortMode.Modified => "Date modified",
        _ => "Name",
    };

    /// <summary>What comes first, in words (English; the caller translates).</summary>
    public static string Direction(SortMode mode, bool reversed) => mode switch
    {
        SortMode.Name or SortMode.Game => reversed ? "Z to A" : "A to Z",
        SortMode.BestMoments => reversed ? "Quietest first" : "Best first",
        SortMode.Length => reversed ? "Shortest first" : "Longest first",
        SortMode.Size => reversed ? "Smallest first" : "Largest first",
        SortMode.LastPlayed => reversed ? "Longest ago first" : "Most recent first",
        _ => reversed ? "Oldest first" : "Newest first",
    };

    public static bool IsAscending(SortMode mode, bool reversed) => (mode is SortMode.Name or SortMode.Game) != reversed;

    /// <summary>
    /// Sorts the videos. Ones that have nothing to sort by (never played, no game, not looked at yet) come last
    /// whichever way round it is, and equals are ordered newest first.
    /// </summary>
    public static IEnumerable<T> Order<T>(IEnumerable<T> items, SortMode mode, bool reversed, Func<T, VideoEntry> entry,
        Func<T, string> title, Func<VideoEntry, string?> game)
    {
        var text = StringComparer.CurrentCultureIgnoreCase;
        var up = IsAscending(mode, reversed);
        // Nothing to sort by: last, both ways round.
        var known = items.OrderBy(v => mode switch
        {
            SortMode.LastPlayed => entry(v).LastPlayedUtc is null,
            SortMode.Length => entry(v).DurationMs <= 0,
            SortMode.BestMoments => entry(v).Smart is null,
            SortMode.Game => game(entry(v)) is null,
            _ => false,
        });
        var sorted = mode switch
        {
            SortMode.Age => By(known, v => entry(v).RecordedUtc, up),
            SortMode.Modified => By(known, v => entry(v).ModifiedUtc, up),
            SortMode.LastPlayed => By(known, v => entry(v).LastPlayedUtc, up),
            SortMode.Length => By(known, v => entry(v).DurationMs, up),
            SortMode.Size => By(known, v => entry(v).Size, up),
            SortMode.BestMoments => By(known, v => entry(v).Smart?.Excitement, up),
            SortMode.Game => By(known, v => game(entry(v)), up, text),
            _ => By(known, title, up, text),
        };
        return sorted.ThenByDescending(v => entry(v).RecordedUtc);
    }

    private static IOrderedEnumerable<T> By<T, K>(IOrderedEnumerable<T> items, Func<T, K> key, bool up, IComparer<K>? compare = null) =>
        up ? items.ThenBy(key, compare) : items.ThenByDescending(key, compare);
}

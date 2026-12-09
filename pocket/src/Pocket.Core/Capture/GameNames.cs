using System.Text.RegularExpressions;
using Pocket.Core.Steam;

namespace Pocket.Core;

/// <summary>
/// The name of the game in front, for a clip's folder: gamescope says which Steam app id has the
/// screen, Steam's own files say what it's called (appmanifest for store games, shortcuts.vdf for
/// non-Steam ones). Read only at the moment a clip is saved.
/// </summary>
public static class GameNames
{
    /// <summary>Steam's own client and our own gallery aren't games.</summary>
    private const uint SteamClient = 769;

    public static string? Current(string home) => CurrentApp(home)?.Name;

    /// <summary>The game in front, with its Steam app id.</summary>
    public static (uint Id, string Name)? CurrentApp(string home)
    {
        var app = GamescopeFocus.FocusedAppNow();
        return app is null or 0 or SteamClient ? null : NameOf(app.Value, home) is { } name ? (app.Value, name) : null;
    }

    public static string? NameOf(uint appId, string home)
    {
        try
        {
            foreach (var root in SteamShortcuts.SteamRoots(home))
            {
                foreach (var lib in LibraryFolders(root))
                {
                    var manifest = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
                    if (File.Exists(manifest) && Regex.Match(File.ReadAllText(manifest), "\"name\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"") is { Success: true } m)
                    {
                        return Regex.Unescape(m.Groups[1].Value);
                    }
                }
            }
            foreach (var dir in SteamShortcuts.AccountConfigDirs(home))
            {
                if (SteamShortcuts.Load(dir).Find(appId) is { } e && (e.Str("AppName") ?? e.Str("appname")) is { Length: > 0 } name)
                {
                    return name.StartsWith(SteamSetup.AppName, StringComparison.OrdinalIgnoreCase) ? null : name;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Warn("game name: " + e.Message);
        }
        return null;
    }

    /// <summary>Steam's library folders (the internal drive, SD cards): steamapps/libraryfolders.vdf lists them.</summary>
    internal static IEnumerable<string> LibraryFolders(string steamRoot)
    {
        yield return steamRoot;
        var file = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(file))
        {
            yield break;
        }
        foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
        {
            var path = Regex.Unescape(m.Groups[1].Value);
            if (path != steamRoot && Directory.Exists(path))
            {
                yield return path;
            }
        }
    }
}

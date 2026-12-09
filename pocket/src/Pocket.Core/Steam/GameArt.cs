using System.Globalization;
using System.Text.RegularExpressions;
using Pocket.Core.Steam;

namespace Pocket.Core;

/// <summary>
/// A game's cover picture, from the files Steam already keeps on the device (nothing is downloaded).
/// A game's clips folder remembers the Steam app id in a small ".steam-app" file, written when a clip
/// is saved; folders from before that are matched by the game's name.
/// </summary>
public static class GameArt
{
    public const string Sidecar = ".steam-app";

    /// <summary>Remembers which Steam app a game folder belongs to. Called by the service when it saves there.</summary>
    public static void Remember(string gameDir, uint appId)
    {
        try
        {
            var file = Path.Combine(gameDir, Sidecar);
            if (appId != 0 && !File.Exists(file))
            {
                File.WriteAllText(file, appId.ToString(CultureInfo.InvariantCulture) + "\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static uint? AppOf(string gameDir, string home)
    {
        try
        {
            var file = Path.Combine(gameDir, Sidecar);
            if (File.Exists(file) && uint.TryParse(File.ReadAllText(file).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                return id;
            }
            // An older folder: find the installed game whose name gives this folder name.
            var folder = Path.GetFileName(gameDir.TrimEnd(Path.DirectorySeparatorChar));
            foreach (var root in SteamShortcuts.SteamRoots(home))
            {
                foreach (var lib in GameNames.LibraryFolders(root))
                {
                    var apps = Path.Combine(lib, "steamapps");
                    if (!Directory.Exists(apps))
                    {
                        continue;
                    }
                    foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                    {
                        var text = File.ReadAllText(manifest);
                        if (Regex.Match(text, "\"name\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"") is { Success: true } m
                            && ClipLibrary.SafeName(Regex.Unescape(m.Groups[1].Value)) == folder
                            && uint.TryParse(Path.GetFileNameWithoutExtension(manifest)["appmanifest_".Length..], out var found))
                        {
                            return found;
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    private static readonly string[] Names = ["library_600x900.jpg", "library_capsule.jpg", "library_600x900.png", "header.jpg", "library_header.jpg"];

    /// <summary>The cover Steam has cached for an app (a tall capsule when there is one, else the wide header), or null.</summary>
    public static string? Find(uint appId, string home)
    {
        try
        {
            foreach (var root in SteamShortcuts.SteamRoots(home))
            {
                var cache = Path.Combine(root, "appcache", "librarycache");
                var dir = Path.Combine(cache, appId.ToString(CultureInfo.InvariantCulture));
                if (Directory.Exists(dir))
                {
                    // Newer Steam keeps each picture in a folder named after its hash.
                    var files = Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }).ToList();
                    foreach (var name in Names)
                    {
                        if (files.FirstOrDefault(f => Path.GetFileName(f) == name) is { } hit)
                        {
                            return hit;
                        }
                    }
                }
                foreach (var name in Names)
                {
                    var flat = Path.Combine(cache, $"{appId}_{name}");
                    if (File.Exists(flat))
                    {
                        return flat;
                    }
                }
            }
            // A non-Steam game: the pictures the user (or a tool) set for the shortcut.
            foreach (var config in SteamShortcuts.AccountConfigDirs(home))
            {
                foreach (var name in new[] { $"{appId}p.png", $"{appId}p.jpg", $"{appId}.png", $"{appId}.jpg" })
                {
                    var grid = Path.Combine(config, "grid", name);
                    if (File.Exists(grid))
                    {
                        return grid;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The cover for a game's clips folder, or null.</summary>
    public static string? For(string gameDir, string home) => AppOf(gameDir, home) is { } id ? Find(id, home) : null;
}

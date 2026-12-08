using System.Diagnostics;
using Pocket.Core;
using Pocket.Core.Steam;

namespace Pocket.Core;

/// <summary>
/// "Add SavefilePocket to Steam": a non-Steam shortcut with SavefilePocket's own library art, in every Steam account
/// on the device, so it opens from Game Mode. Steam only reads shortcuts when it starts and
/// overwrites the file when it exits, so the shortcut is written while Steam is closed.
/// </summary>
public static class SteamSetup
{
    public const string AppName = "Savefile Pocket";

    /// <summary>The steam-art folder shipped next to the app.</summary>
    public static string ArtDir(string installDir) => Path.Combine(installDir, Platform.IsMacOS ? "Contents/Resources/steam-art" : "steam-art");

    /// <param name="launcher">What Steam starts, when not the app binary in <paramref name="installDir"/>
    /// (a package's /usr/bin/savefile-pocket, which starts the app in the same process).</param>
    public static SteamShortcut Shortcut(string installDir, string? launcher = null) => new()
    {
        AppName = AppName,
        Exe = launcher ?? Path.Combine(installDir, Platform.IsMacOS ? "Contents/MacOS/SavefilePocket" : Platform.AppBinary),
        StartDir = installDir,
        Icon = File.Exists(Path.Combine(ArtDir(installDir), "icon.png")) ? Path.Combine(ArtDir(installDir), "icon.png") : "",
        Tags = ["Media"],
    };

    /// <summary>True when every account already has the shortcut.</summary>
    public static bool IsAdded(string home, string installDir)
    {
        var dirs = SteamShortcuts.AccountConfigDirs(home);
        var id = Shortcut(installDir).AppId;
        return dirs.Count > 0 && dirs.All(d => SteamShortcuts.Load(d).Find(id) != null);
    }

    /// <summary>
    /// An entry named SavefilePocket that isn't <paramref name="current"/> but starts the same install
    /// (or a SavefilePocket binary that no longer exists).
    /// </summary>
    internal static bool IsStale(Pocket.Core.Steam.VdfMap e, SteamShortcut current, string installDir)
    {
        var name = e.Str("AppName") ?? e.Str("appname") ?? "";
        if (!name.Equals(AppName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var exe = (e.Str("Exe") ?? e.Str("exe") ?? "").Trim().Trim('"');
        if (exe.Length == 0 || SteamShortcut.ComputeAppId($"\"{exe}\"", name) == current.AppId || PathEq(exe, current.Exe))
        {
            return false;
        }
        var file = Path.GetFileName(exe);
        var ours = file is "SavefilePocket.x86_64" or "savefile-pocket" or "SavefilePocket.exe" or "SavefilePocket";
        if (!ours)
        {
            return false;
        }
        if (!File.Exists(exe))
        {
            return true;
        }
        return PathEq(Path.GetDirectoryName(Real(exe)) ?? "", Real(installDir));
    }

    private static string Real(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path).TrimEnd('/', '\\');
        }
        catch (IOException)
        {
            return path;
        }
    }

    private static bool PathEq(string a, string b) =>
        string.Equals(a.TrimEnd('/', '\\'), b.TrimEnd('/', '\\'), Platform.PathComparison);

    /// <summary>True in Game Mode (gamescope session), where Steam can't be closed from an app.</summary>
    public static bool InGameMode =>
        Platform.IsLinux && (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Contains("gamescope", StringComparison.OrdinalIgnoreCase) == true ||
        Environment.GetEnvironmentVariable("SteamGamepadUI") == "1");

    /// <summary>Adds (or updates) the shortcut and its art. Returns the number of accounts changed.</summary>
    public static int Add(string home, string installDir, string? launcher = null)
    {
        if (!File.Exists(Shortcut(installDir, launcher).Exe))
        {
            throw new InvalidOperationException("Savefile Pocket isn't installed from a release here, so there's no app for Steam to start.");
        }
        if (SteamShortcuts.SteamRunning(home))
        {
            throw new InvalidOperationException(InGameMode
                ? "Steam is running. Switch to Desktop Mode, close Steam, and add Savefile Pocket from there (or run the installer)."
                : "Close Steam first (Steam → Exit), then try again: Steam only reads shortcuts when it starts.");
        }
        var dirs = SteamShortcuts.AccountConfigDirs(home);
        if (dirs.Count == 0)
        {
            throw new InvalidOperationException("No Steam account found on this device. Sign in to Steam once, then try again.");
        }
        var s = Shortcut(installDir, launcher);
        foreach (var d in dirs)
        {
            var file = SteamShortcuts.Load(d);
            // One SavefilePocket per install: drop older shortcuts to this same install under another
            // path (the app binary vs /usr/bin/savefile-pocket) and ones whose program is gone.
            var gone = file.RemoveWhere(e => IsStale(e, s, installDir));
            if (gone > 0)
            {
                AppLog.Info($"Steam: removed {gone} old SavefilePocket shortcut(s) in {d}");
            }
            file.AddOrUpdate(s);
            file.Save();
            SteamShortcuts.InstallArtwork(d, s.AppId, ArtDir(installDir));
        }
        AppLog.Info($"added to Steam ({dirs.Count} account(s)), app id {s.AppId}");
        return dirs.Count;
    }

    /// <summary>Asks a running Steam to exit and waits up to <paramref name="timeout"/> for it.</summary>
    public static bool CloseSteam(string home, TimeSpan timeout)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(SteamCommand() ?? "steam", "-shutdown") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (!SteamShortcuts.SteamRunning(home))
            {
                return true;
            }
            Thread.Sleep(500);
        }
        return false;
    }

    /// <summary>steam.exe on Windows (from the registry); "steam" from PATH on Linux.</summary>
    private static string? SteamCommand() => OperatingSystem.IsWindows() ? Pocket.Core.WindowsSteam.Exe()
        : OperatingSystem.IsMacOS() ? "/Applications/Steam.app/Contents/MacOS/steam_osx" : "steam";

    public static void StartSteam()
    {
        try
        {
            Process.Start(new ProcessStartInfo(SteamCommand() ?? "steam") { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}

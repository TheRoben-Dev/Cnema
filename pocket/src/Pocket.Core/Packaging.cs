namespace Pocket.Core;

/// <summary>
/// Whether this copy was installed by the system's package manager (pacman, a .deb, ...) rather
/// than from the release tarball or installer. A packaged install never updates or rolls itself
/// back, never asks GitHub for new versions and never writes inside its install folder.
/// Signals: the file <see cref="MarkerFile"/> (shipped by the package) or SAVEFILE_POCKET_PACKAGED=1.
/// Linux and macOS only; Windows installs are never packaged this way.
/// </summary>
public static class Packaging
{
    public const string MarkerFile = "/usr/share/savefile-pocket/packaged";
    public const string EnvVar = "SAVEFILE_POCKET_PACKAGED";

    /// <param name="env">Environment lookup (tests pass their own).</param>
    /// <param name="fileExists">File check (tests pass their own).</param>
    /// <param name="windows">True on Windows, where neither signal applies.</param>
    public static bool Detect(Func<string, string?> env, Func<string, bool> fileExists, bool windows)
    {
        if (windows)
        {
            return false;
        }
        var v = env(EnvVar)?.Trim();
        if (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return fileExists(MarkerFile);
    }

    /// <summary>This process's answer (decided once).</summary>
    public static bool IsPackaged { get; } = Detect(Environment.GetEnvironmentVariable, File.Exists, OperatingSystem.IsWindows());
}

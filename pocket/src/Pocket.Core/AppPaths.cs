namespace Pocket.Core;

/// <summary>
/// SavefilePocket's own directories. Linux: XDG (~/.config/savefile-pocket, ~/.local/share/savefile-pocket, ~/.cache/savefile-pocket).
/// Windows: %APPDATA%\SavefilePocket (settings) and %LOCALAPPDATA%\SavefilePocket (data, cache).
/// macOS: ~/Library/Application Support/SavefilePocket and ~/Library/Caches/SavefilePocket.
/// Media files are only ever read where they are; nothing is written next to them.
/// </summary>
public sealed class AppPaths
{
    public const string Name = "savefile-pocket";
    public const string DisplayName = "Savefile Pocket";

    public string Data { get; }
    public string Config { get; }
    public string Cache { get; }
    public string Runtime { get; }
    public string Home { get; }

    /// <param name="env">Environment variables (tests pass their own).</param>
    /// <param name="os">"linux", "windows" or "macos"; null = the OS SavefilePocket runs on.</param>
    public AppPaths(Func<string, string?>? env = null, string? os = null)
    {
        env ??= System.Environment.GetEnvironmentVariable;
        os ??= Platform.IsWindows ? "windows" : Platform.IsMacOS ? "macos" : "linux";
        if (os == "windows")
        {
            Home = NonEmpty(env("USERPROFILE")) ?? System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            var local = Path.Combine(NonEmpty(env("LOCALAPPDATA")) ?? Path.Combine(Home, "AppData", "Local"), DisplayName);
            Data = local;
            Config = Path.Combine(NonEmpty(env("APPDATA")) ?? Path.Combine(Home, "AppData", "Roaming"), DisplayName);
            Cache = Path.Combine(local, "cache");
            Runtime = Path.Combine(local, "run");
            _windows = true;
            return;
        }
        Home = NonEmpty(env("HOME")) ?? System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        if (os == "macos")
        {
            var support = Path.Combine(Home, "Library", "Application Support", DisplayName);
            Data = support;
            Config = support;
            Cache = Path.Combine(Home, "Library", "Caches", DisplayName);
            Runtime = Path.Combine(support, "run");
            return;
        }
        Data = Path.Combine(Xdg(env, "XDG_DATA_HOME", Home, ".local/share"), Name);
        Config = Path.Combine(Xdg(env, "XDG_CONFIG_HOME", Home, ".config"), Name);
        Cache = Path.Combine(Xdg(env, "XDG_CACHE_HOME", Home, ".cache"), Name);
        var runtime = env("XDG_RUNTIME_DIR");
        Runtime = string.IsNullOrEmpty(runtime) ? Path.Combine(Path.GetTempPath(), Name + "-" + System.Environment.UserName) : Path.Combine(runtime, Name);
    }

    private readonly bool _windows;

    public string SettingsFile => Path.Combine(Config, "settings.json");

    
    

    
    

    
    

    
    

    /// <summary>Favourites, titles and what's known about each clip (the files themselves stay where they are).</summary>
    public string LibraryFile => Path.Combine(Data, "library.json");

    /// <summary>Thumbnails and timeline strips made for the gallery.</summary>
    public string ThumbsDir => Path.Combine(Cache, "thumbs");

    /// <summary>Where the clipping service listens for the gallery and the command line.</summary>
    public string ServiceSocket => Path.Combine(Runtime, "service.sock");

    /// <summary>The recorder's copy that was given permission to read the screen (see Capture/Recorder).</summary>
    public string GrantedRecorderDir => Path.Combine(Data, "recorder");

    public string LogsDir => Path.Combine(Data, "logs");

    /// <summary>The user's Videos (or Pictures) folder: XDG user dirs, else ~/Videos.</summary>
    public string UserDir(string xdgName, string fallback)
    {
        if (_windows)
        {
            // The known folder: it may be on another drive or in OneDrive.
            var known = OperatingSystem.IsWindows()
                ? System.Environment.GetFolderPath(xdgName == "VIDEOS" ? System.Environment.SpecialFolder.MyVideos : System.Environment.SpecialFolder.MyPictures)
                : "";
            return known.Length > 0 ? known : Path.Combine(Home, fallback);
        }
        try
        {
            var file = Path.Combine(Path.GetDirectoryName(Config)!, "user-dirs.dirs");
            if (File.Exists(file))
            {
                foreach (var line in File.ReadLines(file))
                {
                    var t = line.Trim();
                    if (t.StartsWith($"XDG_{xdgName}_DIR=", StringComparison.Ordinal))
                    {
                        var v = t[(t.IndexOf('=') + 1)..].Trim().Trim('"').Replace("$HOME", Home);
                        if (v.Length > 1 && Path.IsPathRooted(v) && v.TrimEnd('/') != Home.TrimEnd('/'))
                        {
                            return v;
                        }
                    }
                }
            }
        }
        catch (IOException)
        {
        }
        return Path.Combine(Home, fallback);
    }

    public string DefaultClipsDir => Path.Combine(UserDir("VIDEOS", "Videos"), "Savefile");
    public string DefaultShotsDir => Path.Combine(UserDir("PICTURES", "Pictures"), "Savefile");

    private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private static string Xdg(Func<string, string?> env, string name, string home, string fallback)
    {
        var v = env(name);
        return string.IsNullOrEmpty(v) ? Path.Combine(home, fallback) : v;
    }
}

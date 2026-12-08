using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pocket.Core;

/// <summary>
/// Everything the user can change, in one file (~/.config/savefile-pocket/settings.json) that both
/// the gallery and the clipping service read. The gallery writes it; the service only reads it and
/// picks changes up within a couple of seconds.
/// </summary>
public sealed record PocketSettings
{
    // ---- clipping (the background service) ----
    /// <summary>Keep the last seconds of play ready to save. Off = the service idles and records nothing.</summary>
    public bool Clipping { get; init; } = true;
    /// <summary>How much a save keeps, in seconds.</summary>
    public int ClipSeconds { get; init; } = 30;
    public int Fps { get; init; } = 60;
    /// <summary>"medium", "high" or "ultra": the recorder's bitrate for the screen's size.</summary>
    public string Quality { get; init; } = "high";
    /// <summary>0 = the screen's own size, else the height to scale down to (720, 1080).</summary>
    public int Height { get; init; }
    /// <summary>"h264" plays everywhere (Discord, phones); "hevc" and "av1" are smaller.</summary>
    public string Codec { get; init; } = "h264";
    public bool GameSound { get; init; } = true;
    public bool Microphone { get; init; }
    /// <summary>Game sound and microphone as two tracks instead of one mix.</summary>
    public bool SeparateTracks { get; init; }
    /// <summary>The little jingle when a clip or screenshot is saved (it isn't recorded into the next clip's start: it plays after the save).</summary>
    public bool SaveSound { get; init; } = true;
    public string SaveSoundStyle { get; init; } = "crystal";
    /// <summary>Only record while a game has the screen in Game Mode (saves a little battery on the home screen).</summary>
    public bool OnlyInGames { get; init; }

    // ---- binds (read by the service while a game runs) ----
    /// <summary>Controller buttons held together, e.g. ["select", "r3"]. Empty = no controller bind.</summary>
    public List<string> ClipPad { get; init; } = ["select", "r3"];
    /// <summary>Keyboard combo, e.g. "ctrl+shift+f9" (or a single key such as "f13"). Empty = none.</summary>
    public string ClipKeys { get; init; } = "ctrl+shift+f9";
    public List<string> ShotPad { get; init; } = ["select", "l3"];
    public string ShotKeys { get; init; } = "ctrl+shift+f8";

    // ---- folders ----
    /// <summary>Empty = ~/Videos/Savefile.</summary>
    public string ClipsDir { get; init; } = "";
    /// <summary>Empty = ~/Pictures/Savefile.</summary>
    public string ShotsDir { get; init; } = "";
    /// <summary>Where "Export everything" copies to (an SD card, a USB drive, a mounted share).</summary>
    public string ExportDir { get; init; } = "";
    /// <summary>Copy new clips to <see cref="ExportDir"/> whenever the gallery opens.</summary>
    public bool ExportOnOpen { get; init; }

    // ---- backup to your own server (SFTP), only while the gallery is open ----
    public bool Backup { get; init; }
    public string BackupHost { get; init; } = "";
    public int BackupPort { get; init; } = 22;
    public string BackupUser { get; init; } = "";
    public string BackupFolder { get; init; } = "Savefile";
    /// <summary>The server's key fingerprint, remembered the first time (trust on first use).</summary>
    public string BackupHostKey { get; init; } = "";

    // ---- the gallery ----
    /// <summary>"system", "dark" or "light".</summary>
    public string Theme { get; init; } = "dark";
    /// <summary>"auto", "en" or "sv".</summary>
    public string Language { get; init; } = "auto";
    public bool ReduceMotion { get; init; }
    public bool Mochi { get; init; } = true;
    /// <summary>Mochi's speech bubbles.</summary>
    public bool MochiTalks { get; init; } = true;
    /// <summary>Cards play a silent preview when you rest on them.</summary>
    public bool Previews { get; init; } = true;
    public bool Background { get; init; } = true;
    /// <summary>Menu sounds, 0-100.</summary>
    public int SoundVolume { get; init; } = 40;
    public bool Haptics { get; init; } = true;
    /// <summary>"auto", "xbox", "playstation", "nintendo", "deck" or "keyboard".</summary>
    public string GlyphStyle { get; init; } = "auto";
    /// <summary>"newest", "oldest", "longest" or "game".</summary>
    public string Sort { get; init; } = "newest";
    public string Hwdec { get; init; } = "auto";
    /// <summary>Deleted clips wait this many hours in the bin before they're gone for good.</summary>
    public int BinHours { get; init; } = 24;

    // ---- updates ----
    public bool CheckForUpdates { get; init; } = true;
    /// <summary>Install updates as they're found (at start-up, before the gallery shows).</summary>
    public bool AutoUpdate { get; init; } = true;
    public bool TestChannel { get; init; }
    public string LastSeenVersion { get; init; } = "";
    public bool Welcomed { get; init; }
    /// <summary>Mochi lines said recently, so the same one doesn't come back at once.</summary>
    public List<string> MochiSaid { get; init; } = [];
    public string LastOpened { get; init; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(PocketSettings))]
[JsonSerializable(typeof(LibraryIndex))]
[JsonSerializable(typeof(ServiceRequest))]
[JsonSerializable(typeof(ServiceStatus))]
[JsonSerializable(typeof(BinIndex))]
public sealed partial class PocketJson : JsonSerializerContext;

/// <summary>Loads and saves <see cref="PocketSettings"/>. A damaged file is kept as settings.json.bad and defaults are used.</summary>
public sealed class SettingsStore
{
    private readonly string _file;
    private DateTime _stamp;

    public SettingsStore(AppPaths paths)
    {
        Paths = paths;
        _file = paths.SettingsFile;
        Current = Load();
    }

    public AppPaths Paths { get; }
    public PocketSettings Current { get; private set; }
    public event Action? Changed;

    public string ClipsDir => Current.ClipsDir is { Length: > 0 } d ? d : Paths.DefaultClipsDir;
    public string ShotsDir => Current.ShotsDir is { Length: > 0 } d ? d : Paths.DefaultShotsDir;

    private PocketSettings Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                _stamp = File.GetLastWriteTimeUtc(_file);
                return JsonSerializer.Deserialize(File.ReadAllText(_file), PocketJson.Default.PocketSettings) ?? new PocketSettings();
            }
        }
        catch (JsonException e)
        {
            AppLog.Warn($"settings.json couldn't be read ({e.Message}); starting from defaults, the old file is kept as settings.json.bad");
            try
            {
                File.Copy(_file, _file + ".bad", overwrite: true);
            }
            catch (IOException)
            {
            }
        }
        catch (IOException e)
        {
            AppLog.Warn("settings.json: " + e.Message);
        }
        return new PocketSettings();
    }

    public void Save(PocketSettings settings)
    {
        Current = settings;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, PocketJson.Default.PocketSettings));
            File.Move(tmp, _file, overwrite: true);
            _stamp = File.GetLastWriteTimeUtc(_file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("couldn't save settings: " + e.Message);
        }
        Changed?.Invoke();
    }

    /// <summary>Reads the file again if another process wrote it. True when something changed.</summary>
    public bool Reload()
    {
        try
        {
            var stamp = File.Exists(_file) ? File.GetLastWriteTimeUtc(_file) : default;
            if (stamp == _stamp)
            {
                return false;
            }
            var before = Current;
            Current = Load();
            if (Current != before)
            {
                Changed?.Invoke();
                return true;
            }
        }
        catch (IOException)
        {
        }
        return false;
    }
}

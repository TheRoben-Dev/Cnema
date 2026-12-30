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
    // Plain setters on purpose: the JSON source generator fills init-only properties that a file leaves out
    // with zero/null, not with the defaults below, so a settings file from an older version would lose them.
    // ---- clipping (the background service) ----
    /// <summary>Keep the last seconds of play ready to save. Off = the service idles and records nothing.</summary>
    public bool Clipping { get; set; } = true;
    /// <summary>How much a save keeps, in seconds.</summary>
    public int ClipSeconds { get; set; } = 30;
    public int Fps { get; set; } = 60;
    /// <summary>"medium", "high" or "ultra": the recorder's bitrate for the screen's size.</summary>
    public string Quality { get; set; } = "high";
    /// <summary>Windows: the clips' bitrate, as the desktop app counts it (it stands in for <see cref="Quality"/> there).</summary>
    public int BitrateMbps { get; set; } = 12;
    /// <summary>0 = the screen's own size, else the height to scale down to (720, 1080).</summary>
    public int Height { get; set; }
    /// <summary>"h264" plays everywhere (Discord, phones); "hevc" and "av1" are smaller.</summary>
    public string Codec { get; set; } = "h264";
    public bool GameSound { get; set; } = true;
    public bool Microphone { get; set; }
    /// <summary>Game sound and microphone as two tracks instead of one mix.</summary>
    public bool SeparateTracks { get; set; }
    /// <summary>The little jingle when a clip or screenshot is saved (it isn't recorded into the next clip's start: it plays after the save).</summary>
    public bool SaveSound { get; set; } = true;
    public string SaveSoundStyle { get; set; } = "crystal";
    /// <summary>How loud the save sound is, 0 to 100, on top of the system volume.</summary>
    public int SaveSoundVolume { get; set; } = 30;

    /// <summary>The setting as a gain: the steps should sound evenly spaced, so it isn't a straight line.</summary>
    public static double SoundGain(int volume) => Math.Pow(Math.Clamp(volume, 0, 100) / 100.0, 1.6);
    /// <summary>A short rumble on the controller when a clip or screenshot is saved.</summary>
    public bool SaveRumble { get; set; } = true;
    /// <summary>On battery, record at 30 frames a second and one step lower quality, to draw less power.</summary>
    public bool BatterySaver { get; set; }
    /// <summary>Only record while a game has the screen in Game Mode (saves a little battery on the home screen).</summary>
    public bool OnlyInGames { get; set; }

    // ---- binds (read by the service while a game runs) ----
    /// <summary>Controller buttons held together, e.g. ["select", "r3"]. Empty = no controller bind.</summary>
    public List<string> ClipPad { get; set; } = ["select", "r3"];
    /// <summary>Keyboard combo, e.g. "ctrl+shift+f9" (or a single key such as "f13"). Empty = none.</summary>
    public string ClipKeys { get; set; } = "ctrl+shift+f9";
    public List<string> ShotPad { get; set; } = ["select", "l3"];
    public string ShotKeys { get; set; } = "ctrl+shift+f8";

    // ---- Windows: clipping is done by the desktop app, Savefile ----
    /// <summary>Start Savefile (in the tray) when the gallery opens and it isn't running.</summary>
    public bool StartDesktop { get; set; } = true;
    /// <summary>The Savefile that answered last, to find it again.</summary>
    public string DesktopExe { get; set; } = "";

    // ---- folders ----
    /// <summary>Empty = ~/Videos/Savefile.</summary>
    public string ClipsDir { get; set; } = "";
    /// <summary>Empty = ~/Pictures/Savefile.</summary>
    public string ShotsDir { get; set; } = "";
    /// <summary>Where "Export everything" copies to (an SD card, a USB drive, a mounted share).</summary>
    public string ExportDir { get; set; } = "";
    /// <summary>Copy new clips to <see cref="ExportDir"/> whenever the gallery opens.</summary>
    public bool ExportOnOpen { get; set; }

    /// <summary>All clips together may take this many gigabytes; the oldest go to the bin first. 0 = no limit.</summary>
    public int StorageLimitGb { get; set; }
    /// <summary>Clips older than this many days go to the bin. 0 = keep for ever. Favourites always stay.</summary>
    public int StorageMaxDays { get; set; }
    /// <summary>Discord-size copies may be 50 MB instead of 10.</summary>
    public bool DiscordNitro { get; set; }

    // ---- backup to your own server (SFTP), only while the gallery is open ----
    public bool Backup { get; set; }
    public string BackupHost { get; set; } = "";
    public int BackupPort { get; set; } = 22;
    public string BackupUser { get; set; } = "";
    public string BackupFolder { get; set; } = "Savefile";
    /// <summary>The server's key fingerprint, remembered the first time (trust on first use).</summary>
    public string BackupHostKey { get; set; } = "";

    // ---- the gallery ----
    /// <summary>Windows: "auto" (on handhelds and in Steam's Big Picture), "on" or "off".</summary>
    public string FullScreen { get; set; } = "auto";
    /// <summary>"system", "dark" or "light".</summary>
    public string Theme { get; set; } = "dark";
    /// <summary>"auto", "en" or "sv".</summary>
    public string Language { get; set; } = "auto";
    public bool ReduceMotion { get; set; }
    /// <summary>"Send to a device" in the menus: LocalSend on the local network. Nothing runs unless you open it.</summary>
    public bool LocalSend { get; set; } = true;
    public bool Mochi { get; set; } = true;
    /// <summary>Mochi's speech bubbles.</summary>
    public bool MochiTalks { get; set; } = true;
    /// <summary>Cards play a silent preview when you rest on them.</summary>
    public bool Previews { get; set; } = true;
    public bool Background { get; set; } = true;
    /// <summary>Menu sounds, 0-100.</summary>
    public int SoundVolume { get; set; } = 40;
    public bool Haptics { get; set; } = true;
    /// <summary>"auto", "xbox", "playstation", "nintendo", "deck" or "keyboard".</summary>
    public string GlyphStyle { get; set; } = "auto";
    /// <summary>"newest", "oldest", "longest" or "game".</summary>
    public string Sort { get; set; } = "newest";
    public string Hwdec { get; set; } = "auto";
    /// <summary>Deleted clips wait this many hours in the bin before they're gone for good.</summary>
    public int BinHours { get; set; } = 24;

    // ---- updates ----
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Install updates as they're found (at start-up, before the gallery shows).</summary>
    public bool AutoUpdate { get; set; } = true;
    public bool TestChannel { get; set; }
    public string LastSeenVersion { get; set; } = "";
    public bool Welcomed { get; set; }
    /// <summary>Mochi lines said recently, so the same one doesn't come back at once.</summary>
    public List<string> MochiSaid { get; set; } = [];
    public string LastOpened { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(PocketSettings))]
[JsonSerializable(typeof(LibraryIndex))]
[JsonSerializable(typeof(ServiceRequest))]
[JsonSerializable(typeof(ServiceStatus))]
[JsonSerializable(typeof(BinIndex))]
[JsonSerializable(typeof(Share.LocalSendInfo))]
[JsonSerializable(typeof(Share.LocalSendPrepare))]
[JsonSerializable(typeof(Share.LocalSendSession))]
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

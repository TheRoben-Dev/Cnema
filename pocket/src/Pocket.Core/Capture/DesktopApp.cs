using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pocket.Core;

/// <summary>
/// On Windows Savefile Pocket has no clipping service of its own: the desktop app, Savefile, records the screen,
/// and Pocket asks it over a named pipe (one line of JSON each way; see HandheldLink in the desktop app).
/// Without Savefile, Pocket is a gallery.
/// </summary>
public static class DesktopApp
{
    /// <summary>The first Savefile that answers Pocket.</summary>
    public const string NeededVersion = "0.58.0";
    public const string DownloadPage = "https://github.com/TheRoben-Dev/Cnema-releases/releases/latest";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7E6B1C3A-5D2F-4E8B-9A41-2C5D7F1E0B93}_is1";

    /// <summary>Whether clipping goes through the desktop app. (The variable is for trying it on Linux.)</summary>
    public static bool Used { get; } = OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("SAVEFILE_POCKET_DESKTOP") == "1";

    public static string PipeName => "savefile-pocket-" + Environment.UserName;

    /// <summary>One question, one answer; null when no Savefile that knows Pocket is running, or it took too long.</summary>
    public static DesktopReply? Send(DesktopRequest request, int timeoutMs = 4000, string? pipeForTests = null)
    {
        try
        {
            using var limit = new CancellationTokenSource(timeoutMs);
            return SendAsync(request, pipeForTests ?? PipeName, limit.Token).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task<DesktopReply?> SendAsync(DesktopRequest request, string name, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(400, ct).ConfigureAwait(false);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, DesktopJson.Default.DesktopRequest) + "\n"), ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
        using var all = new MemoryStream();
        var buf = new byte[16384];
        while (true)
        {
            var n = await pipe.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0)
            {
                break;
            }
            all.Write(buf, 0, n);
            if (Array.IndexOf(buf, (byte)'\n', 0, n) >= 0)
            {
                break;
            }
        }
        return all.Length == 0 ? null : JsonSerializer.Deserialize(Encoding.UTF8.GetString(all.ToArray()), DesktopJson.Default.DesktopReply);
    }

    /// <summary>A Savefile is running (any version): it holds this mutex for as long as it lives.</summary>
    public static bool Running()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        try
        {
            if (Mutex.TryOpenExisting("cnema-" + Environment.UserName, out var m))
            {
                m.Dispose();
                return true;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return true;  // it exists, and belongs to a copy started as administrator
        }
        return false;
    }

    /// <summary>Where Savefile is installed: the one that answered last, the installer's entry, or the usual folders. Null = not here.</summary>
    public static string? FindExe(string remembered)
    {
        if (remembered.Length > 0 && File.Exists(remembered))
        {
            return remembered;
        }
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        var folders = new[]
        {
            WindowsSteam.Read(Microsoft.Win32.Registry.CurrentUser, UninstallKey, "InstallLocation"),
            WindowsSteam.Read(Microsoft.Win32.Registry.LocalMachine, UninstallKey, "InstallLocation"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Savefile"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Savefile"),
        };
        return folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.Combine(f!, "Cnema.exe")).FirstOrDefault(File.Exists);
    }

    /// <summary>Starts Savefile in the tray, with no window.</summary>
    public static bool Start(string exe)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--background")
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!,
            });
            return p != null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("couldn't start Savefile: " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// The clips folder from Savefile's own settings, for when it isn't running (or is too old to ask):
    /// the gallery then still shows the right folder. Null when there are no settings or no folder in them.
    /// </summary>
    public static string? ClipsDirFromSettings(string localAppData)
    {
        try
        {
            var file = Path.Combine(localAppData, "Cnema", "settings.json");
            if (!File.Exists(file))
            {
                return null;
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.TryGetProperty("Clip", out var clip) && clip.TryGetProperty("Folder", out var folder)
                && folder.ValueKind == JsonValueKind.String && folder.GetString() is { Length: > 0 } dir ? dir : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---- settings, both ways ----

    /// <summary>The capture settings belong to Savefile: <paramref name="s"/> with what it answered.</summary>
    public static PocketSettings Adopt(PocketSettings s, DesktopReply r) => s with
    {
        Clipping = r.Clipping,
        ClipSeconds = r.Seconds,
        Fps = r.Fps,
        Height = r.Height,
        BitrateMbps = r.BitrateMbps,
        Codec = r.Codec,
        GameSound = r.GameSound,
        Microphone = r.Microphone,
        SeparateTracks = r.SeparateTracks,
        SaveSound = r.SaveSound,
        SaveSoundStyle = r.SaveSoundStyle,
        ClipsDir = r.ClipsDir,
        DesktopExe = r.Exe,
    };

    /// <summary>What to tell Savefile: Pocket's own part always, the capture settings only where they differ from its last answer.</summary>
    public static DesktopRequest Configure(PocketSettings s, string shotsDir, DesktopReply? known)
    {
        var r = new DesktopRequest
        {
            Cmd = "configure",
            ClipPad = s.ClipPad, ShotPad = s.ShotPad, ClipKeys = s.ClipKeys, ShotKeys = s.ShotKeys,
            Rumble = s.SaveRumble, BatterySaver = s.BatterySaver, ShotsDir = shotsDir,
        };
        if (known == null)
        {
            return r;
        }
        r.Clipping = Changed(s.Clipping, known.Clipping);
        r.Seconds = Changed(s.ClipSeconds, known.Seconds);
        r.Fps = Changed(s.Fps, known.Fps);
        r.Height = Changed(s.Height, known.Height);
        r.BitrateMbps = Changed(s.BitrateMbps, known.BitrateMbps);
        r.Codec = s.Codec == known.Codec ? null : s.Codec;
        r.GameSound = Changed(s.GameSound, known.GameSound);
        r.Microphone = Changed(s.Microphone, known.Microphone);
        r.SeparateTracks = Changed(s.SeparateTracks, known.SeparateTracks);
        r.SaveSound = Changed(s.SaveSound, known.SaveSound);
        r.SaveSoundStyle = s.SaveSoundStyle == known.SaveSoundStyle ? null : s.SaveSoundStyle;
        return r;
    }

    private static T? Changed<T>(T mine, T theirs) where T : struct => mine.Equals(theirs) ? null : mine;

    /// <summary>The answer in the shape the gallery knows from the Linux service.</summary>
    public static ServiceStatus ToStatus(DesktopReply r) => new()
    {
        State = r.Allowed ? r.State : "blocked",
        Error = r.Error, Detail = r.Detail, Version = r.Version, Recorder = r.Recorder, Game = r.Game, LastFile = r.LastFile,
        Result = r.Result, Pads = r.Pads, Keyboards = 1, ClipsSaved = r.ClipsSaved, Pid = r.Pid, RefusedKeys = r.RefusedKeys ?? [],
    };
}

/// <summary>How the desktop app is doing, seen from Pocket.</summary>
public enum DesktopState
{
    /// <summary>Not looked yet.</summary>
    Unknown,
    /// <summary>It answers.</summary>
    Linked,
    /// <summary>It runs but doesn't answer yet: still starting.</summary>
    Starting,
    /// <summary>It runs and never answers: a version from before Pocket came to Windows.</summary>
    TooOld,
    /// <summary>Installed, not running.</summary>
    Stopped,
    /// <summary>Not on this computer.</summary>
    Missing,
}

public sealed class DesktopRequest
{
    /// <summary>"status", "configure", "clip", "screenshot", "hold", "release", "library", "mark", "show" or "forget".</summary>
    public string Cmd { get; set; } = "status";
    public bool? Clipping { get; set; }
    public int? Seconds { get; set; }
    public int? Fps { get; set; }
    public int? Height { get; set; }
    public int? BitrateMbps { get; set; }
    public string? Codec { get; set; }
    public bool? GameSound { get; set; }
    public bool? Microphone { get; set; }
    public bool? SeparateTracks { get; set; }
    public bool? SaveSound { get; set; }
    public string? SaveSoundStyle { get; set; }
    public List<string>? ClipPad { get; set; }
    public List<string>? ShotPad { get; set; }
    public string? ClipKeys { get; set; }
    public string? ShotKeys { get; set; }
    public bool? Rumble { get; set; }
    public bool? BatterySaver { get; set; }
    public string? ShotsDir { get; set; }
    public List<DesktopMark>? Marks { get; set; }
}

/// <summary>A clip's star and title.</summary>
public sealed class DesktopMark
{
    public string Path { get; set; } = "";
    public bool? Favourite { get; set; }
    public string? Title { get; set; }
}

public sealed class DesktopReply
{
    public int Protocol { get; set; }
    public string Version { get; set; } = "";
    public string Exe { get; set; } = "";
    public int Pid { get; set; }
    public bool Allowed { get; set; } = true;
    public string State { get; set; } = "off";
    public string Error { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Recorder { get; set; } = "";
    public string Game { get; set; } = "";
    public string LastFile { get; set; } = "";
    public string Result { get; set; } = "";
    public int ClipsSaved { get; set; }
    public int Pads { get; set; }
    public List<string>? RefusedKeys { get; set; }
    public bool Session { get; set; }
    public string ClipsDir { get; set; } = "";
    public string ShotsDir { get; set; } = "";
    public bool Clipping { get; set; }
    public int Seconds { get; set; } = 30;
    public int Fps { get; set; } = 60;
    public int Height { get; set; }
    public int BitrateMbps { get; set; } = 12;
    public string Codec { get; set; } = "h264";
    public bool GameSound { get; set; }
    public bool Microphone { get; set; }
    public bool SeparateTracks { get; set; }
    public bool SaveSound { get; set; }
    public string SaveSoundStyle { get; set; } = "crystal";
    public List<DesktopMark>? Marks { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DesktopRequest))]
[JsonSerializable(typeof(DesktopReply))]
public sealed partial class DesktopJson : JsonSerializerContext;

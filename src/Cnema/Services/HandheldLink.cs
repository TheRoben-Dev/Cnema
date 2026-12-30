using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnema.Services;

/// <summary>
/// What Savefile Pocket (the handheld edition's gallery) set up here. Empty until it connects for the first
/// time, and nothing below runs until then. Windows only: on Linux Pocket has its own clipping service.
/// </summary>
public sealed class HandheldSettings
{
    /// <summary>Pocket has connected at least once: its settings row shows up, and its buttons count.</summary>
    public bool Linked { get; set; }
    /// <summary>Off: Pocket is told so, and its buttons and shortcuts do nothing.</summary>
    public bool Allow { get; set; } = true;
    /// <summary>Controller buttons held together, by Pocket's names: "select", "r3".</summary>
    public List<string> ClipPad { get; set; } = new();
    public List<string> ShotPad { get; set; } = new();
    /// <summary>Keyboard shortcuts as Pocket writes them: "ctrl+shift+f9", or a lone "f13".</summary>
    public string ClipKeys { get; set; } = "";
    public string ShotKeys { get; set; } = "";
    public bool Rumble { get; set; } = true;
    /// <summary>On battery: at most 30 frames a second and a lower bitrate.</summary>
    public bool BatterySaver { get; set; }
    public string ShotsDir { get; set; } = "";
    /// <summary>The microphone that was recorded before Pocket switched it off, to pick the same one again.</summary>
    public string? Microphone { get; set; }

    [JsonIgnore] public bool Active => Linked && Allow;
    [JsonIgnore] public string ResolvedShotsDir => string.IsNullOrWhiteSpace(ShotsDir)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Savefile")
        : ShotsDir;
}

/// <summary>One request from Pocket. Everything but <see cref="Cmd"/> is optional; for "configure", null means "leave it".</summary>
public sealed class HandheldRequest
{
    /// <summary>"status", "configure", "clip", "screenshot", "hold", "release", "library", "mark", "show" or "forget".</summary>
    public string Cmd { get; set; } = "status";

    // configure: the capture itself, shared with Savefile's own settings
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

    // configure: Pocket's own part
    public List<string>? ClipPad { get; set; }
    public List<string>? ShotPad { get; set; }
    public string? ClipKeys { get; set; }
    public string? ShotKeys { get; set; }
    public bool? Rumble { get; set; }
    public bool? BatterySaver { get; set; }
    public string? ShotsDir { get; set; }

    // mark: favourites and titles set in Pocket
    public List<HandheldMark>? Marks { get; set; }
}

/// <summary>A clip's favourite star and title. Null in a request = leave it.</summary>
public sealed class HandheldMark
{
    public string Path { get; set; } = "";
    public bool? Favourite { get; set; }
    public string? Title { get; set; }
}

/// <summary>The answer to every request: how capture is doing, and the settings it runs with.</summary>
public sealed class HandheldReply
{
    public int Protocol { get; set; } = HandheldLink.Protocol;
    public string Version { get; set; } = "";
    public string Exe { get; set; } = "";
    public int Pid { get; set; }
    public bool Allowed { get; set; } = true;
    /// <summary>"off", "starting", "recording" or "error".</summary>
    public string State { get; set; } = "off";
    public string Error { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Recorder { get; set; } = "";
    public string Game { get; set; } = "";
    public string LastFile { get; set; } = "";
    /// <summary>"ok", or why the request failed. Empty for a plain status.</summary>
    public string Result { get; set; } = "";
    public int ClipsSaved { get; set; }
    /// <summary>Controllers heard (XInput).</summary>
    public int Pads { get; set; }
    /// <summary>Shortcuts Windows refused because another app has them.</summary>
    public List<string> RefusedKeys { get; set; } = new();
    public bool Session { get; set; }
    public string ClipsDir { get; set; } = "";
    public string ShotsDir { get; set; } = "";

    public bool Clipping { get; set; }
    public int Seconds { get; set; }
    public int Fps { get; set; }
    public int Height { get; set; }
    public int BitrateMbps { get; set; }
    public string Codec { get; set; } = "";
    public bool GameSound { get; set; }
    public bool Microphone { get; set; }
    public bool SeparateTracks { get; set; }
    public bool SaveSound { get; set; }
    public string SaveSoundStyle { get; set; } = "";

    /// <summary>"library" only: every video in the clips folder, with its star and title.</summary>
    public List<HandheldMark>? Marks { get; set; }
}

/// <summary>
/// The line Savefile Pocket talks over: one line of JSON in, one line out, on a pipe only this Windows user can
/// open. It is separate from <see cref="SingleInstance"/>'s one-byte pipe, which stays as it is.
/// </summary>
public sealed class HandheldLink : IDisposable
{
    public const int Protocol = 1;
    private const int MaxLine = 4 * 1024 * 1024; // a big library's marks
    private const int Listeners = 4;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string PipeName => "savefile-pocket-" + Environment.UserName;

    private readonly CancellationTokenSource _cts = new();
    private readonly string _name;
    private readonly Func<HandheldRequest, Task<HandheldReply>> _answer;

    public HandheldLink(Func<HandheldRequest, Task<HandheldReply>> answer, string? pipeForTests = null)
    {
        _answer = answer;
        _name = pipeForTests ?? PipeName;
    }

    /// <summary>Several listeners, so a status question is answered while a clip is being written.</summary>
    public void Listen()
    {
        for (var i = 0; i < Listeners; i++) _ = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_name, PipeDirection.InOut, Listeners,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                if (await ReadLineAsync(server, limit.Token) is not { Length: > 0 } line) continue;
                HandheldReply reply;
                try
                {
                    var request = JsonSerializer.Deserialize<HandheldRequest>(line, Json) ?? new HandheldRequest();
                    reply = await _answer(request);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Savefile Pocket's request failed: {ex.Message}");
                    reply = new HandheldReply { State = "error", Error = ex.Message, Result = ex.Message };
                }
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, Json) + "\n");
                using var write = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                write.CancelAfter(TimeSpan.FromSeconds(5));
                await server.WriteAsync(bytes, write.Token);
                await server.FlushAsync(write.Token);
                // Closing at once would drop what the other side has not read yet: wait until it hangs up.
                try { await server.ReadAsync(new byte[1], write.Token); } catch { /* it hung up */ }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // Someone connected and said nothing: on to the next.
            }
            catch (Exception)
            {
                try { await Task.Delay(1000, _cts.Token); } catch { return; }
            }
        }
    }

    private static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        using var all = new MemoryStream();
        var buffer = new byte[8192];
        while (all.Length < MaxLine)
        {
            var n = await s.ReadAsync(buffer, ct);
            if (n == 0) return null;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, n);
            all.Write(buffer, 0, end < 0 ? n : end);
            if (end >= 0) return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
        }
        return null;
    }

    public void Dispose() => _cts.Cancel();

    /// <summary>
    /// Puts the parts of <paramref name="r"/> that belong to Savefile's own capture settings into
    /// <paramref name="clip"/>, within the limits the Settings page allows. The microphone is handled by the
    /// caller, which has to look for one. True when anything changed.
    /// </summary>
    public static bool ApplyTo(ClipSettings clip, HandheldRequest r)
    {
        var before = JsonSerializer.Serialize(clip);
        if (r.Clipping is { } on) clip.Enabled = on;
        if (r.Seconds is { } s) clip.Seconds = Math.Clamp(s, 5, 600);
        if (r.Fps is { } fps) clip.Fps = Math.Clamp(fps, 15, 120);
        if (r.Height is { } h) clip.Height = h <= 0 ? 0 : Math.Clamp(h, 360, 2160);
        if (r.BitrateMbps is { } b) clip.BitrateMbps = Math.Clamp(b, 1, 100);
        if (r.Codec is "h264" or "hevc" or "av1") clip.Codec = r.Codec;
        if (r.SeparateTracks is { } tracks) clip.SeparateTracks = tracks;
        if (r.SaveSound is { } sound) clip.Sound = sound;
        if (r.SaveSoundStyle is { Length: > 0 } style && PlatformShell.SaveSounds.Any(x => x.Id == style)) clip.SoundStyle = style;
        if (r.GameSound is { } game) SetAudio(clip, game ? CaptureProbe.SystemAudio : null, MicrophoneOf(clip));
        return JsonSerializer.Serialize(clip) != before;
    }

    public static bool HasGameSound(ClipSettings c) => c.Audio1 == CaptureProbe.SystemAudio || c.Audio2 == CaptureProbe.SystemAudio;

    /// <summary>The recorded device that isn't System audio, or null.</summary>
    public static string? MicrophoneOf(ClipSettings c) =>
        new[] { c.Audio1, c.Audio2 }.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a) && a != CaptureProbe.SystemAudio);

    /// <summary>System audio first, then the microphone; one alone always goes first.</summary>
    public static void SetAudio(ClipSettings c, string? system, string? microphone)
    {
        c.Audio1 = system ?? microphone;
        c.Audio2 = system is null ? null : microphone;
        c.AudioSettled = true;
    }

    /// <summary>The likely microphone among the recording devices: not a loopback of what's playing.</summary>
    public static string? PickMicrophone(IEnumerable<string> devices, string? remembered)
    {
        var list = devices.Where(d => d != CaptureProbe.SystemAudio).ToList();
        if (remembered is not null && list.Contains(remembered)) return remembered;
        static bool Loopback(string d) => new[] { "stereo mix", "stereomix", "what u hear", "virtual-audio-capturer", "loopback", "cable output" }
            .Any(x => d.Contains(x, StringComparison.OrdinalIgnoreCase));
        return list.FirstOrDefault(d => !Loopback(d) && d.Contains("mic", StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault(d => !Loopback(d));
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cnema.Services;

/// <summary>The last clip Savefile saved in this run.</summary>
public sealed record LastClip(string Path, DateTimeOffset At, int Seconds);

/// <summary>
/// What <c>savefile status --json</c> prints, for panel widgets and scripts on the desktop:
/// <code>
/// { "running": true, "clipping": true, "bufferSeconds": 30,
///   "session": { "active": false, "startedAt": null, "bookmarks": 0 },
///   "backend": "gpu-screen-recorder", "lastClip": { "path": "…", "at": "2026-11-30T18:02:11Z", "seconds": 30 } }
/// </code>
/// With no copy running, just <c>{ "running": false }</c>. Times are UTC, ISO 8601.
/// </summary>
public sealed record DesktopStatus(
    bool Clipping, int BufferSeconds, bool SessionActive, DateTimeOffset? SessionStartedAt, int Bookmarks,
    string Backend, LastClip? LastClip)
{
    public const string NotRunningJson = "{\"running\":false}";

    /// <summary>Reads the running copy's state (safe from any thread: plain field reads).</summary>
    public static DesktopStatus From(ClipService clips, ClipSettings clip, DateTimeOffset now)
    {
        var session = clips.IsSession;
        return new DesktopStatus(
            clips.State == ClipState.Recording,
            clip.BufferSeconds,
            session,
            session ? now - clips.SessionElapsed : null,
            session ? clips.BookmarkCount : 0,
            BackendName(clips.Kind),
            clips.LastClip);
    }

    /// <summary>The recorder by its own name: gpu-screen-recorder on Wayland and gamescope, ffmpeg's x11grab on X11.</summary>
    public static string BackendName(CaptureBackendKind kind) => kind == CaptureBackendKind.Gsr ? "gpu-screen-recorder" : "x11grab";

    public string ToJson(bool indented = false)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            w.WriteBoolean("running", true);
            w.WriteBoolean("clipping", Clipping);
            w.WriteNumber("bufferSeconds", BufferSeconds);
            w.WriteStartObject("session");
            w.WriteBoolean("active", SessionActive);
            if (SessionStartedAt is { } started) w.WriteString("startedAt", Iso(started));
            else w.WriteNull("startedAt");
            w.WriteNumber("bookmarks", Bookmarks);
            w.WriteEndObject();
            w.WriteString("backend", Backend);
            if (LastClip is { } last)
            {
                w.WriteStartObject("lastClip");
                w.WriteString("path", last.Path);
                w.WriteString("at", Iso(last.At));
                w.WriteNumber("seconds", last.Seconds);
                w.WriteEndObject();
            }
            else w.WriteNull("lastClip");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>For people: <c>savefile status</c> without --json.</summary>
    public static string ToText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!r.TryGetProperty("running", out var running) || !running.GetBoolean()) return "Savefile isn't running.";
            if (!r.TryGetProperty("clipping", out var clipping)) return "Savefile is running.";
            var sb = new StringBuilder("Savefile is running.\n");
            sb.Append(clipping.GetBoolean()
                ? $"Clipping: on, keeping the last {r.GetProperty("bufferSeconds").GetInt32()} s ({r.GetProperty("backend").GetString()})\n"
                : "Clipping: off\n");
            var session = r.GetProperty("session");
            if (session.GetProperty("active").GetBoolean())
                sb.Append($"Session: recording since {session.GetProperty("startedAt").GetString()}, {session.GetProperty("bookmarks").GetInt32()} bookmark(s)\n");
            else sb.Append("Session: none\n");
            var last = r.GetProperty("lastClip");
            sb.Append(last.ValueKind == JsonValueKind.Object
                ? $"Last clip: {last.GetProperty("path").GetString()} ({last.GetProperty("seconds").GetInt32()} s, {last.GetProperty("at").GetString()})"
                : "Last clip: none since Savefile started");
            return sb.ToString();
        }
        catch (Exception)
        {
            return json;
        }
    }

    private static string Iso(DateTimeOffset t) =>
        t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}

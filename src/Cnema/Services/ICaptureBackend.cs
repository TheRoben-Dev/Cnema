namespace Cnema.Services;

public enum ClipState { Off, Starting, Recording, Error }

/// <summary>
/// One way of recording the screen in the background. <see cref="ClipService"/> picks one and forwards to it,
/// so the rest of the app (the sidebar card, hotkeys, sessions, bookmarks, crash recovery) has one code path:
/// <list type="bullet">
/// <item><see cref="FfmpegCapture"/>: ffmpeg writing a rolling buffer of 2-second segments (macOS, Windows, X11).</item>
/// <item><see cref="GsrCapture"/>: gpu-screen-recorder in replay mode (Wayland and gamescope on Linux).</item>
/// </list>
/// </summary>
public interface ICaptureBackend : IDisposable
{
    ClipState State { get; }
    string? Error { get; }
    /// <summary>The raw recorder output behind <see cref="Error"/>, for diagnostics.</summary>
    string? ErrorDetail { get; }
    /// <summary>Which capture is in use ("ddagrab", "x11grab", "gsr portal", …).</summary>
    string? CaptureMode { get; }
    string? Encoder { get; }
    CodecOption? Codec { get; }
    string? CaptureNote { get; }
    string? CameraNote { get; }
    string? SystemAudioMode { get; }
    string? ActiveGame { get; set; }

    bool IsSession { get; }
    TimeSpan SessionElapsed { get; }
    int BookmarkCount { get; }

    event Action? Changed;
    event Action<string, int>? ClipSaved;
    event Action<string, IReadOnlyList<long>>? SessionSaved;

    Task ApplyAsync();
    Task<string?> SaveClipAsync(string? label = null, int? seconds = null);
    bool StartSession(string? label);
    TimeSpan? AddBookmark();
    Task<string?> StopSessionAsync();
    Task RecoverAtLaunchAsync();

    /// <summary>Saves the newest recorded frame as a picture, for screenshots where the screen can't be read directly. False when there is none.</summary>
    Task<bool> SaveLastFrameAsync(string output) => Task.FromResult(false);
}

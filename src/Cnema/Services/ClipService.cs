namespace Cnema.Services;

/// <summary>
/// The background clipping service ("save the last 30 seconds"). It picks a capture backend for this session
/// (see <see cref="CaptureBackends"/>) and forwards to it, switching when the setting or the session changes:
/// ffmpeg's segment buffer on macOS, Windows and X11, gpu-screen-recorder on Wayland and gamescope.
/// </summary>
public sealed class ClipService : IDisposable
{
    public const int SegmentSeconds = FfmpegCapture.SegmentSeconds;

    private readonly SettingsStore _settings;
    private ICaptureBackend _backend;
    private string? _activeGame;

    public ClipService(SettingsStore settings)
    {
        _settings = settings;
        Choice = CaptureBackends.Current(settings.Current.Clip.Backend);
        _backend = Create(Choice.Kind);
    }

    /// <summary>The backend in use and why it was picked.</summary>
    public BackendChoice Choice { get; private set; }
    public CaptureBackendKind Kind => Choice.Kind;

    public ClipState State => _backend.State;
    public string? Error => _backend.Error;
    public string? ErrorDetail => _backend.ErrorDetail;
    public string? CaptureMode => _backend.CaptureMode;
    public string? Encoder => _backend.Encoder;
    public CodecOption? Codec => _backend.Codec;
    public string? CaptureNote => _backend.CaptureNote;
    public string? CameraNote => _backend.CameraNote;
    public string? SystemAudioMode => _backend.SystemAudioMode;
    public bool IsSession => _backend.IsSession;
    public TimeSpan SessionElapsed => _backend.SessionElapsed;
    public int BookmarkCount => _backend.BookmarkCount;
    /// <summary>The last clip saved in this run (for <c>savefile status</c>), null until one is.</summary>
    public LastClip? LastClip { get; private set; }

    public string? ActiveGame
    {
        get => _activeGame;
        set { _activeGame = value; _backend.ActiveGame = value; }
    }

    /// <summary>Raised on any thread when State/Error change.</summary>
    public event Action? Changed;
    /// <summary>Raised on any thread after a clip was written; the arguments are its path and length.</summary>
    public event Action<string, int>? ClipSaved;
    /// <summary>The finished session file and its bookmarks (ms from the start of the file).</summary>
    public event Action<string, IReadOnlyList<long>>? SessionSaved;

    private ICaptureBackend Create(CaptureBackendKind kind)
    {
        ICaptureBackend b = kind == CaptureBackendKind.Gsr ? new GsrCapture(_settings) : new FfmpegCapture(_settings);
        b.ActiveGame = _activeGame;
        b.Changed += () => Changed?.Invoke();
        b.ClipSaved += (p, s) =>
        {
            LastClip = new LastClip(p, DateTimeOffset.UtcNow, s);
            ClipSaved?.Invoke(p, s);
        };
        b.SessionSaved += (p, m) => SessionSaved?.Invoke(p, m);
        return b;
    }

    /// <summary>Starts, restarts or stops capture so it matches the current settings (switching backend if needed).</summary>
    public async Task ApplyAsync()
    {
        var choice = CaptureBackends.Current(_settings.Current.Clip.Backend);
        if (choice.Kind != Choice.Kind)
        {
            Log.Info($"Capture backend: {choice.Kind} ({choice.Reason})");
            var old = _backend;
            Choice = choice;
            _backend = Create(choice.Kind);
            await Task.Run(old.Dispose); // saves a running session first
        }
        else Choice = choice;
        await _backend.ApplyAsync();
    }

    public Task<string?> SaveClipAsync(string? label = null, int? seconds = null) => _backend.SaveClipAsync(label, seconds);
    public bool StartSession(string? label) => _backend.StartSession(label);
    public TimeSpan? AddBookmark() => _backend.AddBookmark();
    public Task<string?> StopSessionAsync() => _backend.StopSessionAsync();
    public Task<bool> SaveLastFrameAsync(string output) => _backend.SaveLastFrameAsync(output);
    public Task RecoverAtLaunchAsync() => _backend.RecoverAtLaunchAsync();

    public void Dispose() => _backend.Dispose();
}

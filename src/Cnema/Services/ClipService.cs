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
    public string? CaptureNote
    {
        get
        {
            var notes = new[] { _backend.CaptureNote, _audioNote, _soundNote }.Where(n => !string.IsNullOrEmpty(n)).ToList();
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }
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
            if (OperatingSystem.IsLinux() && LinuxAudio.WantsSound(_settings.Current.Clip)) _ = Task.Run(() => CheckSoundAsync(p));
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
        var clip = _settings.Current.Clip;
        var signature = $"{clip.Enabled}|{clip.Audio1}|{clip.Audio2}";
        if (signature != _audioSignature)
        {
            _audioSignature = signature;
            _soundNote = null;
            _silentClips = 0;
            _audioNote = clip.Enabled ? await LinuxAudio.PreflightAsync(clip) : null;
            if (_audioNote is not null) Log.Warn("Clips: " + _audioNote);
        }
        await _backend.ApplyAsync();
    }

    // ---- Linux: clips that come out without sound must not go unnoticed ----
    private string? _audioSignature;
    private string? _audioNote;
    private string? _soundNote;
    private int _silentClips;

    /// <summary>
    /// After a clip is saved, checks it has the sound that was asked for. A missing track is reported at once;
    /// silence only after two clips in a row, since a quiet moment is possible.
    /// </summary>
    private async Task CheckSoundAsync(string path)
    {
        var sound = await LinuxAudio.CheckClipAsync(path);
        if (sound is null) return;
        Log.Info($"Clips: sound check: {sound.Tracks} track(s), loudest {(sound.MaxDb is { } db ? db.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " dB" : "-")}");
        string? note;
        if (sound.Tracks == 0)
        {
            note = T("Your last clip was saved without any sound track. Use Copy diagnostics in Settings and send them along so this can be fixed.");
            _silentClips = 0;
        }
        else if (sound.Silent)
        {
            _silentClips++;
            if (_silentClips < 2) return;
            var info = await LinuxAudio.ProbeAsync();
            Log.Warn("Clips: two silent clips in a row. " + info.Describe());
            note = info.Problem ?? (info.DefaultSink is { Length: > 0 } sink
                ? F("Your last clips were silent. System audio records your default output ({0}). If your game plays through another device, make that the default in your sound settings, or pick its monitor under Settings › Clipping.", sink)
                : T("Your last clips were silent. If your game plays through another device, make that the default in your sound settings, or pick its monitor under Settings › Clipping."));
        }
        else
        {
            _silentClips = 0;
            note = null;
        }
        if (note == _soundNote) return;
        _soundNote = note;
        Changed?.Invoke();
    }

    public Task<string?> SaveClipAsync(string? label = null, int? seconds = null) => _backend.SaveClipAsync(label, seconds);
    public bool StartSession(string? label) => _backend.StartSession(label);
    public TimeSpan? AddBookmark() => _backend.AddBookmark();
    public Task<string?> StopSessionAsync() => _backend.StopSessionAsync();
    public Task RecoverAtLaunchAsync() => _backend.RecoverAtLaunchAsync();

    public void Dispose() => _backend.Dispose();
}

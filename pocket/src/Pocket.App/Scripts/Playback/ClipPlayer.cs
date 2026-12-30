using Godot;
using Pocket.Core;
using Pocket.Playback;

namespace Pocket.App.Playback;

/// <summary>
/// One libmpv player for the whole app: the clip viewer, the trimmer and the silent previews on
/// gallery cards all show its texture. libmpv draws straight into a Godot texture through an
/// OpenGL framebuffer (hardware-decoded frames never leave the GPU); a software path covers
/// drivers that can't, and headless test runs.
/// </summary>
public partial class ClipPlayer : Node
{
    private MpvPlayer? _mpv;
    private MpvRenderContext? _render;
    private ImageTexture? _texture;
    private Image? _image;
    private byte[] _buffer = [];
    private Vector2I _size = new(1280, 720);
    private int _fbo;
    private bool _software;
    private volatile bool _frameShown;
    private bool _ended;
    private int _maxHeight;

    public static ClipPlayer Instance { get; private set; } = null!;

    public Texture2D? Texture => _texture;

    /// <summary>The file loaded now, or null.</summary>
    public string? File { get; private set; }

    public bool Active => File != null && _mpv != null;

    /// <summary>The loaded file's first picture has been drawn.</summary>
    public bool FrameShown => _frameShown && File != null;

    public double Position { get; private set; }

    public double Duration { get; private set; }

    public string RenderPath => _software ? "software" : $"OpenGL ({GlProc.Api})";

    public string Decoder { get; private set; } = "";

    /// <summary>Reached the end (with looping off).</summary>
    public event Action? Finished;

    /// <summary>The file couldn't be played: (file, reason).</summary>
    public event Action<string, string>? LoadFailed;

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        // No GPU (Mesa drawing on the CPU: a virtual machine, a test screen): mpv's own software
        // renderer. Sharing a texture with the page's renderer came out black every few runs there.
        var adapter = RenderingServer.GetVideoAdapterName();
        var cpu = adapter.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase) || adapter.Contains("softpipe", StringComparison.OrdinalIgnoreCase)
                  // Windows without a usable OpenGL driver: Godot draws through ANGLE, which mpv is not set up for.
                  || OperatingSystem.IsWindows() && adapter.Contains("ANGLE", StringComparison.OrdinalIgnoreCase);
        var forced = OS.GetEnvironment("SAVEFILE_POCKET_VIDEO_SW");
        _software = OS.GetCmdlineUserArgs().Contains("--video-sw") || forced == "1"
                    || DisplayServer.GetName() == "headless" || cpu && forced != "0";
    }

    /// <summary>True when libmpv can be loaded; otherwise a reason for the user.</summary>
    public static bool EngineAvailable(out string? why) => MpvLibrary.TryLoad(out why);

    private static bool Quiet => OS.GetCmdlineUserArgs().Contains("--smoke") || OS.GetEnvironment("SAVEFILE_POCKET_AO") is { Length: > 0 };

    private bool EnsurePlayer()
    {
        if (_mpv != null)
        {
            return true;
        }
        try
        {
            GlProc.Detect();
            var hw = Main.Instance.Settings.Current.Hwdec;
            var o = new Dictionary<string, string>
            {
                ["hwdec"] = hw == "off" ? "no" : _software ? "auto-copy-safe" : "auto-safe",
                ["config"] = "no",
                ["audio-display"] = "no",
                ["keep-open"] = "yes",
                ["sid"] = "no",
                ["hr-seek"] = "yes",
                ["msg-level"] = "all=warn",
                ["volume-max"] = "100",
            };
            if (Quiet)
            {
                o["ao"] = OS.GetEnvironment("SAVEFILE_POCKET_AO") is { Length: > 0 } ao ? ao : "null";
            }
            // SAVEFILE_POCKET_MPV_LOG=v (or debug): the engine's own log on the terminal, for bug reports.
            if (OS.GetEnvironment("SAVEFILE_POCKET_MPV_LOG") is { Length: > 0 } level)
            {
                o["terminal"] = "yes";
                o["msg-level"] = "all=" + level;
            }
            _mpv = new MpvPlayer(o);
            foreach (var p in new[] { "pause", "duration" })
            {
                _mpv.Observe(p);
            }
            AppLog.Info($"mpv {_mpv.GetString("mpv-version")} from {MpvLibrary.LoadedFrom}, render {RenderPath}");
        }
        catch (Exception e) when (e is MpvException or DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Error("mpv: " + e.Message);
            Main.Instance.Error("Can't play: the video engine didn't load. " + e.Message);
            _mpv = null;
            return false;
        }
        if (_software)
        {
            _render = MpvRenderContext.CreateSoftware(_mpv);
        }
        else
        {
            RenderingServer.CallOnRenderThread(Callable.From(CreateGlContext));
        }
        return true;
    }

    private unsafe void CreateGlContext()
    {
        try
        {
            GlProc.Init();
            Gl.Load();
            if (!Gl.Loaded)
            {
                throw new InvalidOperationException("GL functions not found");
            }
            _render = MpvRenderContext.CreateOpenGl(_mpv!, &GlProc.MpvGetProc);
        }
        catch (Exception e)
        {
            AppLog.Warn($"GL render path unavailable ({e.Message}); using software rendering");
            _software = true;
            _render = MpvRenderContext.CreateSoftware(_mpv!);
        }
    }

    private void Guard(Action a)
    {
        try
        {
            a();
        }
        catch (MpvException e)
        {
            AppLog.Warn("mpv: " + e.Message);
        }
    }

    /// <summary>
    /// Loads a clip. <paramref name="preview"/>: silent, looping and drawn small (a gallery card).
    /// </summary>
    public bool Play(string file, double start = 0, bool preview = false, bool paused = false, bool loop = false)
    {
        if (!EnsurePlayer())
        {
            return false;
        }
        _frameShown = false;
        _ended = false;
        Session++;
        _loadedAtMs = Time.GetTicksMsec();
        File = file;
        Position = start;
        Duration = 0;
        Decoder = "";
        _maxHeight = preview ? 360 : 0;
        Guard(() =>
        {
            _mpv!.SetString("mute", preview ? "yes" : "no");
            _mpv.SetString("loop-file", preview || loop ? "inf" : "no");
            _mpv.SetString("ab-loop-a", "no");
            _mpv.SetString("ab-loop-b", "no");
            _mpv.SetString("speed", "1");
            _mpv.Paused = paused;
            _mpv.Load(file, start);
        });
        return true;
    }

    /// <summary>Counts up with every <see cref="Play"/>: who started what is playing now.</summary>
    public int Session { get; private set; }

    /// <summary>Stops, unless something else has started playing since <paramref name="session"/>.</summary>
    public void StopIf(int session)
    {
        if (Session == session)
        {
            Stop();
        }
    }

    public void Stop()
    {
        if (_mpv == null || File == null)
        {
            return;
        }
        File = null;
        _frameShown = false;
        Guard(() => _mpv.Command("stop"));
    }

    public bool Paused
    {
        get => _mpv?.Paused ?? true;
        set
        {
            if (_mpv != null && File != null)
            {
                if (!value && _ended)
                {
                    // Play again from the top after the end.
                    _ended = false;
                    Guard(() => _mpv.Seek(0));
                }
                Guard(() => _mpv.Paused = value);
            }
        }
    }

    public bool Ended => _ended;

    /// <summary>Jumps to a time. Exact = frame accurate (the trimmer); otherwise to the nearest keyframe first, which is instant.</summary>
    public void Seek(double seconds, bool exact = true)
    {
        if (_mpv == null || File == null)
        {
            return;
        }
        seconds = Math.Clamp(seconds, 0, Math.Max(0, Duration - 0.05));
        _ended = false;
        Position = seconds;
        var s = seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        Guard(() => _mpv.Command("seek", s, exact ? "absolute+exact" : "absolute+keyframes"));
    }

    /// <summary>One frame forward or back (paused).</summary>
    public void Step(int dir)
    {
        if (_mpv != null && File != null)
        {
            _ended = false;
            Guard(() => _mpv.Command(dir > 0 ? "frame-step" : "frame-back-step"));
        }
    }

    /// <summary>Loops between two times (the trimmer's preview), or clears the loop.</summary>
    public void LoopBetween(double? a, double? b)
    {
        if (_mpv == null)
        {
            return;
        }
        static string F(double? v) => v?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "no";
        Guard(() =>
        {
            _mpv.SetString("ab-loop-a", F(a));
            _mpv.SetString("ab-loop-b", F(b));
        });
    }

    public int Volume
    {
        set
        {
            if (_mpv != null)
            {
                Guard(() => _mpv.SetString("volume", Math.Clamp(value, 0, 100).ToString()));
            }
        }
    }

    public bool Muted
    {
        get => _mpv?.GetString("mute") == "yes";
        set
        {
            if (_mpv != null)
            {
                Guard(() => _mpv.SetString("mute", value ? "yes" : "no"));
            }
        }
    }

    public override void _Process(double delta)
    {
        if (_mpv == null)
        {
            return;
        }
        foreach (var e in _mpv.Poll())
        {
            switch (e.Id)
            {
                case MpvEventId.FileLoaded:
                case MpvEventId.PropertyChange when e.Property == "duration":
                    Duration = _mpv.Duration ?? Duration;
                    break;
                case MpvEventId.EndFile when e.EndReason == 4 && File is { } failed:
                    var why = e.Error != 0 ? MpvPlayer.ErrorText(e.Error) : "unknown error";
                    AppLog.Warn($"can't play {failed}: {why}");
                    File = null;
                    LoadFailed?.Invoke(failed, why);
                    break;
            }
        }
        if (File == null)
        {
            return;
        }
        Position = _mpv.Position ?? Position;
        if (!_ended && _mpv.GetString("eof-reached") == "yes")
        {
            _ended = true;
            Finished?.Invoke();
        }
        DrawFrame();
        if (_frameShown && Decoder.Length == 0)
        {
            Decoder = _mpv.GetString("hwdec-current") is { Length: > 0 } d and not "no" ? d : "software";
            AppLog.Info($"decoder: {Decoder} for {_mpv.GetString("video-codec") ?? "?"}, render {RenderPath}");
        }
    }

    private void EnsureTexture(Vector2I size)
    {
        if (_texture != null && _size == size)
        {
            return;
        }
        _size = size;
        _image = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
        _image.Fill(Colors.Black);
        if (_texture == null)
        {
            _texture = ImageTexture.CreateFromImage(_image);
        }
        else
        {
            _texture.SetImage(_image);
        }
        _buffer = new byte[size.X * size.Y * 4];
        if (!_software && _fbo != 0)
        {
            var old = _fbo;
            _fbo = 0;
            RenderingServer.CallOnRenderThread(Callable.From(() => Gl.DeleteFramebuffer(old)));
        }
    }

    /// <summary>Size to draw at: the video's own, capped to the window (or to a card for previews).</summary>
    private Vector2I TargetSize()
    {
        var w = (int)(_mpv?.GetDouble("video-params/dw") ?? 0);
        var h = (int)(_mpv?.GetDouble("video-params/dh") ?? 0);
        if (w <= 0 || h <= 0)
        {
            return _size;
        }
        var win = DisplayServer.WindowGetSize();
        var maxH = _maxHeight > 0 ? _maxHeight : Math.Max(360, win.Y);
        var maxW = _maxHeight > 0 ? _maxHeight * 16 / 9 : Math.Max(640, win.X);
        var scale = Math.Min(1.0, Math.Min((double)maxW / w, (double)maxH / h));
        return new Vector2I(Math.Max(2, (int)(w * scale)) & ~1, Math.Max(2, (int)(h * scale)) & ~1);
    }

    private ulong _loadedAtMs;
    private ulong _forcedAtMs;

    /// <summary>
    /// A clip loaded paused shows its first picture without mpv always saying so. Until a picture
    /// is up: ask mpv outright, and failing that draw what it has, a few times a second.
    /// </summary>
    private bool FirstFrameDue(MpvRenderContext render)
    {
        if (_frameShown)
        {
            return false;
        }
        if (render.PollFrame())
        {
            return true;
        }
        var now = Time.GetTicksMsec();
        if (now - _loadedAtMs < 350 || now - _forcedAtMs < 250)
        {
            return false;
        }
        _forcedAtMs = now;
        return true;
    }

    private void DrawFrame()
    {
        if (_render == null || _mpv == null)
        {
            return;
        }
        if ((_mpv.GetDouble("video-params/dw") ?? 0) <= 0)
        {
            return;
        }
        EnsureTexture(TargetSize());
        if (_software)
        {
            if (_render.TakeFrame() || FirstFrameDue(_render))
            {
                _render.RenderSoftware(_buffer, _size.X, _size.Y);
                _frameShown = true;
                _image!.SetData(_size.X, _size.Y, false, Image.Format.Rgba8, _buffer);
                _texture!.Update(_image);
            }
            return;
        }
        var tex = _texture!;
        var size = _size;
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            if (_render == null || !(_render.TakeFrame() || FirstFrameDue(_render)))
            {
                return;
            }
            if (_fbo == 0)
            {
                _fbo = Gl.FramebufferFor(RenderingServer.TextureGetNativeHandle(tex.GetRid()));
                if (_fbo == 0)
                {
                    AppLog.Warn("couldn't attach a framebuffer to the video texture");
                    return;
                }
            }
            var prev = Gl.BoundFramebuffer();
            Gl.WithCleanState(() => _render.RenderGl(_fbo, size.X, size.Y));
            Gl.Bind(prev);
            _frameShown = true;
            _render.ReportSwap();
        }));
    }

    public override void _ExitTree()
    {
        var rc = _render;
        _render = null;
        if (rc != null)
        {
            if (rc.Software)
            {
                rc.Dispose();
            }
            else
            {
                RenderingServer.CallOnRenderThread(Callable.From(rc.Dispose));
                RenderingServer.ForceSync();
            }
        }
        _mpv?.Dispose();
        _mpv = null;
        _texture = null;
    }
}

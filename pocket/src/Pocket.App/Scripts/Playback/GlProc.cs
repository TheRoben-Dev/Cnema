using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;

namespace Pocket.App.Playback;

/// <summary>
/// OpenGL function lookup for the context Godot's Compatibility renderer runs, which is what
/// mpv's render API draws with: GLX (Linux X11, opengl3), EGL (opengl3_es, or any Wayland
/// session), WGL (Windows) or CGL (macOS).
/// </summary>
public static unsafe class GlProc
{
    public static bool UseEgl { get; private set; }
    private static nint _gl;

    public static string Api => OperatingSystem.IsWindows() ? "WGL" : OperatingSystem.IsMacOS() ? "CGL" : UseEgl ? "EGL" : "GLX";

    /// <summary>Picks the lookup for Godot's current driver. Call on the main thread before <see cref="Init"/>.</summary>
    public static void Detect() =>
        UseEgl = OperatingSystem.IsLinux() &&
                 (RenderingServer.GetCurrentRenderingDriverName() == "opengl3_es" || DisplayServer.GetName() == "Wayland");

    /// <summary>Loads the GL library where lookups need it. Call once, on the render thread.</summary>
    public static void Init()
    {
        if (OperatingSystem.IsMacOS())
        {
            _gl = NativeLibrary.Load("/System/Library/Frameworks/OpenGL.framework/OpenGL");
        }
        else if (OperatingSystem.IsWindows())
        {
            _gl = NativeLibrary.Load("opengl32.dll");
        }
    }

    [DllImport("libEGL.so.1")] private static extern nint eglGetProcAddress(nint name);
    [DllImport("libGL.so.1")] private static extern nint glXGetProcAddressARB(nint name);
    [DllImport("opengl32.dll")] private static extern nint wglGetProcAddress(nint name);

    /// <summary>For mpv: (ctx, name) -> function pointer.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static nint MpvGetProc(nint ctx, nint name) => Resolve(name);

    public static nint Resolve(nint name)
    {
        if (OperatingSystem.IsWindows())
        {
            var p = wglGetProcAddress(name);
            if (p is 0 or 1 or 2 or 3 or -1)
            {
                NativeLibrary.TryGetExport(_gl, Marshal.PtrToStringAnsi(name)!, out p);
            }
            return p;
        }
        if (OperatingSystem.IsMacOS())
        {
            return NativeLibrary.TryGetExport(_gl, Marshal.PtrToStringAnsi(name)!, out var p) ? p : 0;
        }
        return UseEgl ? eglGetProcAddress(name) : glXGetProcAddressARB(name);
    }

    public static nint Resolve(string name)
    {
        var n = Marshal.StringToHGlobalAnsi(name);
        try
        {
            return Resolve(n);
        }
        finally
        {
            Marshal.FreeHGlobal(n);
        }
    }
}

/// <summary>The few GL calls needed to point an FBO at a Godot texture.</summary>
public static unsafe class Gl
{
    public const uint Framebuffer = 0x8D40, ColorAttachment0 = 0x8CE0, Texture2D = 0x0DE1, FramebufferBinding = 0x8CA6, FramebufferComplete = 0x8CD5;

    private static delegate* unmanaged<uint, int*, void> _getIntegerv;
    private static delegate* unmanaged<int, uint*, void> _genFramebuffers;
    private static delegate* unmanaged<int, uint*, void> _deleteFramebuffers;
    private static delegate* unmanaged<uint, uint, void> _bindFramebuffer;
    private static delegate* unmanaged<uint, uint, uint, uint, int, void> _framebufferTexture2D;
    private static delegate* unmanaged<uint, uint> _checkFramebufferStatus;

    private static delegate* unmanaged<uint, byte> _isEnabled;
    private static delegate* unmanaged<uint, void> _enable;
    private static delegate* unmanaged<uint, void> _disable;

    public static bool Loaded { get; private set; }

    private const uint ScissorTest = 0x0C11;
    private static delegate* unmanaged<void> _flush;  // glFinish
    private static delegate* unmanaged<uint, void> _useProgram;
    private static delegate* unmanaged<uint, void> _activeTexture;
    private static delegate* unmanaged<uint, uint, void> _bindTexture;
    private static delegate* unmanaged<uint, void> _bindVertexArray;
    private static delegate* unmanaged<int, int, int, int, void> _viewport;

    /// <summary>
    /// mpv draws assuming GL's default state and leaves its own behind, while the app's renderer
    /// remembers what it set and skips what it thinks is still in place. So: the scissor test off
    /// for <paramref name="draw"/> (anything that clips its children leaves it on, and the picture
    /// would be cut down to that rectangle), and afterwards the program, the texture unit and its
    /// texture, the vertex array, the viewport, blending and the scissor test back as they were.
    /// </summary>
    public static void WithCleanState(Action draw)
    {
        if (_isEnabled == null || _disable == null || _enable == null || _useProgram == null || _activeTexture == null
            || _bindTexture == null || _bindVertexArray == null || _viewport == null)
        {
            draw();
            return;
        }
        var scissor = _isEnabled(ScissorTest) != 0;
        var blend = _isEnabled(Blend) != 0;
        int program, unit, texture, vao;
        var vp = stackalloc int[4];
        _getIntegerv(0x8B8D, &program);
        _getIntegerv(0x84E0, &unit);
        _getIntegerv(0x85B5, &vao);
        _getIntegerv(0x0BA2, vp);
        _activeTexture(0x84C0);
        _getIntegerv(0x8069, &texture);
        if (scissor)
        {
            _disable(ScissorTest);
        }
        try
        {
            draw();
        }
        finally
        {
            // Finish, not just flush: without it the page sometimes drew the texture before mpv's
            // picture was in it (seen on Mesa: black video, a whole run at a time).
            if (_flush != null)
            {
                _flush();
            }
            _activeTexture(0x84C0);
            _bindTexture(Texture2D, (uint)texture);
            _activeTexture((uint)unit);
            _useProgram((uint)program);
            _bindVertexArray((uint)vao);
            _viewport(vp[0], vp[1], vp[2], vp[3]);
            if (scissor)
            {
                _enable(ScissorTest);
            }
            if (blend)
            {
                _enable(Blend);
            }
            else
            {
                _disable(Blend);
            }
        }
    }

    private const uint Blend = 0x0BE2;
    public static void Load()
    {
        if (Loaded)
        {
            return;
        }
        _getIntegerv = (delegate* unmanaged<uint, int*, void>)GlProc.Resolve("glGetIntegerv");
        _genFramebuffers = (delegate* unmanaged<int, uint*, void>)GlProc.Resolve("glGenFramebuffers");
        _deleteFramebuffers = (delegate* unmanaged<int, uint*, void>)GlProc.Resolve("glDeleteFramebuffers");
        _bindFramebuffer = (delegate* unmanaged<uint, uint, void>)GlProc.Resolve("glBindFramebuffer");
        _framebufferTexture2D = (delegate* unmanaged<uint, uint, uint, uint, int, void>)GlProc.Resolve("glFramebufferTexture2D");
        _checkFramebufferStatus = (delegate* unmanaged<uint, uint>)GlProc.Resolve("glCheckFramebufferStatus");
        _isEnabled = (delegate* unmanaged<uint, byte>)GlProc.Resolve("glIsEnabled");
        _enable = (delegate* unmanaged<uint, void>)GlProc.Resolve("glEnable");
        _disable = (delegate* unmanaged<uint, void>)GlProc.Resolve("glDisable");
        _flush = (delegate* unmanaged<void>)GlProc.Resolve("glFinish");
        _useProgram = (delegate* unmanaged<uint, void>)GlProc.Resolve("glUseProgram");
        _activeTexture = (delegate* unmanaged<uint, void>)GlProc.Resolve("glActiveTexture");
        _bindTexture = (delegate* unmanaged<uint, uint, void>)GlProc.Resolve("glBindTexture");
        _bindVertexArray = (delegate* unmanaged<uint, void>)GlProc.Resolve("glBindVertexArray");
        _viewport = (delegate* unmanaged<int, int, int, int, void>)GlProc.Resolve("glViewport");
        Loaded = _getIntegerv != null && _genFramebuffers != null && _bindFramebuffer != null && _framebufferTexture2D != null;
    }

    public static int BoundFramebuffer()
    {
        int v;
        _getIntegerv(FramebufferBinding, &v);
        return v;
    }

    public static void Bind(int fbo) => _bindFramebuffer(Framebuffer, (uint)fbo);

    /// <summary>Creates an FBO drawing into GL texture <paramref name="texture"/>. Returns 0 if it isn't complete.</summary>
    public static int FramebufferFor(ulong texture)
    {
        var prev = BoundFramebuffer();
        uint fbo;
        _genFramebuffers(1, &fbo);
        _bindFramebuffer(Framebuffer, fbo);
        _framebufferTexture2D(Framebuffer, ColorAttachment0, Texture2D, (uint)texture, 0);
        var ok = _checkFramebufferStatus(Framebuffer) == FramebufferComplete;
        _bindFramebuffer(Framebuffer, (uint)prev);
        if (!ok)
        {
            _deleteFramebuffers(1, &fbo);
            return 0;
        }
        return (int)fbo;
    }

    public static void DeleteFramebuffer(int fbo)
    {
        if (fbo != 0 && _deleteFramebuffers != null)
        {
            var f = (uint)fbo;
            _deleteFramebuffers(1, &f);
        }
    }
}

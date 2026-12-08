using System.Reflection;
using System.Runtime.InteropServices;

namespace Pocket.Playback;

/// <summary>
/// Finds and loads libmpv. Release builds bundle it (lib/ next to the app on Linux and Windows,
/// Contents/Frameworks in the macOS bundle), so the app never depends on what the system has;
/// development builds fall back to the system's libmpv. SAVEFILE_POCKET_LIBMPV=<path> overrides both
/// (for example a distro's /usr/lib/libmpv.so.2); if that file can't be loaded or its client API is
/// too old, the bundled library is used and <see cref="OverrideProblem"/> says why.
/// </summary>
public static class MpvLibrary
{
    private static readonly object Gate = new();
    private static bool _resolverSet;
    private static nint _handle;
    private static string? _error;

    /// <summary>The file libmpv was loaded from, once loaded.</summary>
    public static string? LoadedFrom { get; private set; }

    /// <summary>libmpv's client API version, "2.1" etc.; null until loaded.</summary>
    public static string? ApiVersion { get; private set; }

    /// <summary>File names libmpv has on an OS, most specific first.</summary>
    internal static IReadOnlyList<string> FileNames(OSPlatform os) =>
        os == OSPlatform.Windows ? ["libmpv-2.dll", "mpv-2.dll", "mpv-1.dll"]
        : os == OSPlatform.OSX ? ["libmpv.2.dylib", "libmpv.dylib"]
        : ["libmpv.so.2", "libmpv.so"];

    /// <summary>Folders searched before the system's library path, in order.</summary>
    internal static IReadOnlyList<string> BundleDirs(string baseDir, OSPlatform os)
    {
        var dirs = new List<string> { Path.Combine(baseDir, "lib"), baseDir };
        if (os == OSPlatform.OSX)
        {
            // Contents/MacOS/<binary> -> Contents/Frameworks
            dirs.Insert(0, Path.GetFullPath(Path.Combine(baseDir, "..", "Frameworks")));
        }
        return dirs;
    }

    /// <summary>Every path tried, in order: the override, the bundle, then bare names for the system loader.</summary>
    internal static IEnumerable<string> Candidates(string baseDir, OSPlatform os, string? overridePath)
    {
        if (!string.IsNullOrEmpty(overridePath))
        {
            yield return overridePath;
        }
        foreach (var dir in BundleDirs(baseDir, os))
        {
            foreach (var name in FileNames(os))
            {
                yield return Path.Combine(dir, name);
            }
        }
        foreach (var name in FileNames(os))
        {
            yield return name;
        }
        if (os == OSPlatform.OSX)
        {
            // Homebrew, for development on a Mac.
            yield return "/opt/homebrew/lib/libmpv.2.dylib";
            yield return "/usr/local/lib/libmpv.2.dylib";
        }
    }

    private static OSPlatform CurrentOs =>
        OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;

    /// <summary>Loads libmpv once. False (with a reason) when no usable libmpv is found.</summary>
    public static bool TryLoad(out string? error)
    {
        lock (Gate)
        {
            if (!_resolverSet)
            {
                _resolverSet = true;
                NativeLibrary.SetDllImportResolver(typeof(MpvLibrary).Assembly, Resolve);
            }
            if (_handle == 0 && _error == null)
            {
                Load();
            }
            error = _error;
            return _handle != 0;
        }
    }

    public static bool Available => TryLoad(out _);

    private static nint Resolve(string name, Assembly asm, DllImportSearchPath? path) =>
        name == MpvNative.Lib && TryLoad(out _) ? _handle : 0;

    /// <summary>The file SAVEFILE_POCKET_LIBMPV named, when that is what got loaded.</summary>
    public static bool FromOverride { get; private set; }

    /// <summary>Why SAVEFILE_POCKET_LIBMPV wasn't used (then the bundled library was), or null.</summary>
    public static string? OverrideProblem { get; private set; }

    /// <summary>The oldest client API SavefilePocket works with (mpv 0.33+: render API with the options we set).</summary>
    public static readonly Version MinApi = new(2, 0);

    /// <summary>The environment variable that points SavefilePocket at another libmpv (a system one, a debug build).</summary>
    public const string OverrideVariable = "SAVEFILE_POCKET_LIBMPV";

    private static void Load()
    {
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var overridePath = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            if (TryCandidate(overridePath, out var h, out var api, out var why))
            {
                Use(overridePath, h, api);
                FromOverride = true;
                return;
            }
            OverrideProblem = $"{OverrideVariable}={overridePath}: {why}; using the bundled libmpv instead";
        }
        var tried = new List<string>();
        // The app binary's folder first (a Godot export keeps its .NET assemblies, and so
        // AppContext.BaseDirectory, in a data_* subfolder), then the assemblies' folder.
        var candidates = Candidates(exeDir, CurrentOs, null)
            .Concat(Candidates(AppContext.BaseDirectory, CurrentOs, null))
            .Distinct();
        string? lastWhy = null;
        foreach (var c in candidates)
        {
            if (Path.IsPathRooted(c) && !File.Exists(c))
            {
                continue;
            }
            tried.Add(c);
            if (TryCandidate(c, out var h, out var api, out var why))
            {
                Use(c, h, api);
                return;
            }
            lastWhy = $"{c}: {why}";
        }
        _error = lastWhy != null && lastWhy.Contains("client API", StringComparison.Ordinal)
            ? $"libmpv at {lastWhy}"
            : $"libmpv not found (tried {string.Join(", ", tried)})";
    }

    private static void Use(string path, nint handle, Version api)
    {
        _handle = handle;
        LoadedFrom = path;
        ApiVersion = $"{api.Major}.{api.Minor}";
    }

    /// <summary>
    /// Loads one candidate and checks it: the render API is there and the client API is new enough.
    /// The version is read through the candidate's own export, never the P/Invoke binding (which
    /// would stay bound to a rejected library). A rejected library is unloaded again.
    /// </summary>
    private static unsafe bool TryCandidate(string path, out nint handle, out Version api, out string why)
    {
        handle = 0;
        api = new Version(0, 0);
        if (Path.IsPathRooted(path) && !File.Exists(path))
        {
            why = "file not found";
            return false;
        }
        nint h;
        try
        {
            h = NativeLibrary.Load(path);
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
        {
            why = "could not be loaded (" + e.Message.Split('\n')[0] + ")";
            return false;
        }
        if (!NativeLibrary.TryGetExport(h, "mpv_render_context_create", out _) || !NativeLibrary.TryGetExport(h, "mpv_client_api_version", out var fn))
        {
            NativeLibrary.Free(h);
            why = "not a libmpv with the render API";
            return false;
        }
        var v = ((delegate* unmanaged[Cdecl]<ulong>)fn)();
        api = new Version((int)(v >> 16), (int)(v & 0xffff));
        if (api < MinApi)
        {
            NativeLibrary.Free(h);
            why = $"client API {api.Major}.{api.Minor} is too old (need {MinApi.Major}.{MinApi.Minor} or newer)";
            return false;
        }
        handle = h;
        why = "";
        return true;
    }

    /// <summary>
    /// The hardware decoders FFmpeg was built with, when it is linked into the loaded libmpv (as in
    /// SavefilePocket's bundle): found by FFmpeg's hwaccel names in the file ("h264_nvdec"...). Null when
    /// that can't be told (libmpv not loaded, or a system libmpv with FFmpeg in separate libraries).
    /// libmpv itself has no way to list them: it accepts any hwdec name and skips missing ones.
    /// </summary>
    public static IReadOnlyList<string>? BuiltInHwaccels() => (_hwaccels ??= new(ScanHwaccels)).Value;

    private static Lazy<IReadOnlyList<string>?>? _hwaccels;

    private static IReadOnlyList<string>? ScanHwaccels()
    {
        if (LoadedFrom is not { } path || !Path.IsPathRooted(path) || !File.Exists(path))
        {
            return null;
        }
        var bytes = File.ReadAllBytes(path);
        var found = new List<string>();
        foreach (var (name, marker) in new[]
        {
            ("vaapi", "h264_vaapi"), ("nvdec", "h264_nvdec"), ("vulkan", "h264_vulkan"), ("vdpau", "h264_vdpau"),
            ("videotoolbox", "h264_videotoolbox"), ("d3d11va", "h264_d3d11va"), ("dxva2", "h264_dxva2"),
        })
        {
            var m = System.Text.Encoding.ASCII.GetBytes(marker + "\0");
            if (bytes.AsSpan().IndexOf(m) >= 0)
            {
                found.Add(name);
            }
        }
        return found.Count > 0 ? found : null;
    }
}

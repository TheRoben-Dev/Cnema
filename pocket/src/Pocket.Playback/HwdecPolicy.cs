namespace Pocket.Playback;

/// <summary>The GPU that draws SavefilePocket (and so decodes its video), as far as hwdec cares.</summary>
public enum GpuVendor
{
    Unknown,
    /// <summary>NVIDIA's own driver (proprietary or open kernel modules): NVDEC through CUDA.</summary>
    Nvidia,
    Amd,
    Intel,
    /// <summary>Anything else, including NVIDIA cards on Mesa (nouveau / NVK), which have no NVDEC.</summary>
    Other,
}

/// <summary>
/// Which mpv hwdec modes to try, in order. The user setting is "auto" (default), "copy" (GPU decode,
/// frames copied back: safest), or "off". "auto" picks the zero-copy path where our GL context can
/// do interop:
/// <list type="bullet">
/// <item>Linux, AMD / Intel: VA-API, mapped into GL through EGL dma-buf (zero-copy) when Godot runs
/// on EGL, else vaapi-copy.</item>
/// <item>Linux, NVIDIA's driver: NVDEC first (CUDA-GL interop: the frame goes GPU-to-GPU into the
/// GL texture, no trip through system memory), then Vulkan video if the libmpv build has it (only
/// as vulkan-copy: mpv has no Vulkan-to-GL interop), then VA-API (nvidia-vaapi-driver, if installed).</item>
/// <item>macOS: VideoToolbox. Windows: copy-back (we draw through OpenGL, which can't share D3D11 frames reliably).</item>
/// </list>
/// Every list ends in auto-copy-safe, and mpv decodes on the CPU when nothing on the list works, so a
/// missing driver never shows an error. mpv skips modes its build lacks (current libmpv accepts any
/// name); <see cref="Supported"/> also drops any name a build refuses outright, so one unknown name
/// can never stop the player from starting.
/// </summary>
public static class HwdecPolicy
{
    public const string Auto = "auto", Copy = "copy", Off = "off";

    public static readonly (string Id, string Label)[] Choices =
    [
        (Auto, "Automatic"),
        (Copy, "Hardware, copy-back"),
        (Off, "Software only"),
    ];

    /// <summary>
    /// The GPU vendor from the GL strings Godot reports and whether NVIDIA's kernel driver is loaded
    /// (/proc/driver/nvidia/version). A laptop drawing on its Intel or AMD iGPU next to an NVIDIA dGPU
    /// counts as Intel / AMD: the GPU that draws is the one whose frames we can share.
    /// </summary>
    public static GpuVendor DetectVendor(string? glVendor, string? glRenderer, bool nvidiaDriverLoaded)
    {
        var s = $"{glVendor} {glRenderer}".ToLowerInvariant();
        var software = s.Contains("llvmpipe") || s.Contains("softpipe") || s.Trim().Length == 0;
        if (s.Contains("nvidia") && nvidiaDriverLoaded && !s.Contains("nvk") && !s.Contains("nouveau") && !s.Contains("zink"))
        {
            return GpuVendor.Nvidia;
        }
        if (s.Contains("amd") || s.Contains("radeon") || s.Contains("ati technologies"))
        {
            return GpuVendor.Amd;
        }
        if (s.Contains("intel"))
        {
            return GpuVendor.Intel;
        }
        if (software)
        {
            // GL on the CPU (or no GL, headless) next to NVIDIA's driver: NVDEC still works.
            return nvidiaDriverLoaded ? GpuVendor.Nvidia : GpuVendor.Unknown;
        }
        return GpuVendor.Other;
    }

    /// <summary>The hwdec modes to try, best first.</summary>
    /// <param name="setting">The user's setting (null = auto).</param>
    /// <param name="os">"linux", "windows" or "macos".</param>
    /// <param name="egl">True when the GL context is EGL (Godot's opengl3_es driver, or Wayland).</param>
    /// <param name="vendor">The GPU that draws (Linux only; ignored elsewhere).</param>
    public static IReadOnlyList<string> Order(string? setting, string os, bool egl, GpuVendor vendor = GpuVendor.Unknown) => (setting ?? Auto) switch
    {
        Off => ["no"],
        Copy => os switch
        {
            "macos" => ["videotoolbox-copy"],
            "linux" when vendor == GpuVendor.Nvidia => ["nvdec-copy", "auto-copy-safe"],
            _ => ["auto-copy-safe"],
        },
        _ => os switch
        {
            "linux" when vendor == GpuVendor.Nvidia => ["nvdec", "vulkan-copy", egl ? "vaapi" : "vaapi-copy", "auto-copy-safe"],
            "linux" => egl ? ["vaapi", "auto-copy-safe"] : ["vaapi-copy", "auto-copy-safe"],
            "macos" => ["videotoolbox", "auto-copy-safe"],
            _ => ["auto-copy-safe"],
        },
    };

    /// <summary>The list as mpv's hwdec option ("nvdec,vaapi-copy,auto-copy-safe").</summary>
    public static string Resolve(string? setting, string os, bool egl, GpuVendor vendor = GpuVendor.Unknown) =>
        string.Join(',', Order(setting, os, egl, vendor));

    /// <summary>
    /// The entries of <paramref name="order"/> the loaded libmpv accepts. <paramref name="accepts"/>
    /// sets hwdec to one name and says whether mpv took it. Never empty: "no" (software) at worst.
    /// </summary>
    public static IReadOnlyList<string> Supported(IReadOnlyList<string> order, Func<string, bool> accepts)
    {
        var ok = order.Where(accepts).ToList();
        return ok.Count > 0 ? ok : ["no"];
    }

    /// <summary>
    /// How frames from this hwdec (mpv's hwdec-current) reach our GL texture, for the log and the
    /// stats overlay: "zero-copy", "GPU copy" (device to device, no CPU) or "CPU copy".
    /// </summary>
    public static string FramePath(string? hwdecCurrent) => hwdecCurrent switch
    {
        null or "" or "no" => "software decode",
        "vaapi" or "videotoolbox" or "drm" or "vdpau" => "zero-copy",
        "nvdec" or "cuda" => "GPU copy, no CPU",
        var h when h.EndsWith("-copy", StringComparison.Ordinal) => "CPU copy",
        "vulkan" or "d3d11va" or "dxva2" => "CPU copy",
        _ => "unknown path",
    };

    public static string Describe(string? setting) => (setting ?? Auto) switch
    {
        Off => "Decode on the CPU. Uses more power; only for files the GPU decodes wrongly.",
        Copy => "Decode on the GPU and copy frames back. Works everywhere, uses a little more power than Automatic.",
        _ => "The fastest path this device supports (VAAPI on Steam Deck and AMD/Intel, NVDEC on NVIDIA, VideoToolbox on Mac). Falls back by itself.",
    };
}

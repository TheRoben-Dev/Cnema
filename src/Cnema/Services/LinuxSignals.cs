using System.Runtime.InteropServices;

namespace Cnema.Services;

/// <summary>
/// Sends POSIX signals to a child process (gpu-screen-recorder is driven by signals). Resolved from libc at
/// run time, so nothing here is touched on macOS or Windows.
/// </summary>
internal static unsafe class LinuxSignals
{
    public const int SIGINT = 2;
    public const int SIGUSR1 = 10;

    private static readonly Lazy<(IntPtr Kill, IntPtr RtMin)> Libc = new(() =>
    {
        IntPtr lib = IntPtr.Zero;
        foreach (var name in new[] { "libc.so.6", "libc" })
            if (NativeLibrary.TryLoad(name, out lib)) break;
        if (lib == IntPtr.Zero) return (IntPtr.Zero, IntPtr.Zero);
        NativeLibrary.TryGetExport(lib, "kill", out var kill);
        NativeLibrary.TryGetExport(lib, "__libc_current_sigrtmin", out var rtmin);
        return (kill, rtmin);
    });

    /// <summary>SIGRTMIN as this C library numbers it (34 with glibc; it reserves the first two).</summary>
    public static int SigRtMin => Libc.Value.RtMin != IntPtr.Zero
        ? ((delegate* unmanaged<int>)Libc.Value.RtMin)()
        : 34;

    /// <summary>True when the signal was delivered.</summary>
    public static bool Send(int pid, int signal)
    {
        if (!OperatingSystem.IsLinux() || Libc.Value.Kill == IntPtr.Zero) return false;
        return ((delegate* unmanaged<int, int, int>)Libc.Value.Kill)(pid, signal) == 0;
    }
}

using System.Runtime.InteropServices;

namespace Cnema.Services;

/// <summary>
/// A short rumble on the controller when a clip or screenshot is saved, so you know it worked
/// without looking away from the game. It goes through the kernel's force feedback on the same
/// gamepads the binds are heard on (in Game Mode that is Steam's virtual pad, which passes it on
/// to the real one). One thread for a fraction of a second per save; nothing runs otherwise.
/// </summary>
public static class EvdevRumble
{
    private const int ORdwr = 2, OCloexec = 0x80000, ONonblock = 0x800;
    private const ulong EviocSff = 0x40304580, EviocRmff = 0x40044581;
    private const ushort EvFf = 0x15, FfRumble = 0x50;
    private static int _busy;

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPStr)] string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, ulong request, byte[] arg);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int ioctl_int(int fd, ulong request, int arg);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, byte[] buf, nint count);

    /// <summary>struct ff_effect for a rumble: 48 bytes on 64-bit, the strengths at 16 and 18.</summary>
    public static byte[] Effect(int milliseconds, ushort strong, ushort weak)
    {
        var e = new byte[48];
        BitConverter.TryWriteBytes(e.AsSpan(0), FfRumble);
        BitConverter.TryWriteBytes(e.AsSpan(2), (short)-1);  // id: the kernel picks one
        BitConverter.TryWriteBytes(e.AsSpan(10), (ushort)milliseconds);  // replay.length
        BitConverter.TryWriteBytes(e.AsSpan(16), strong);
        BitConverter.TryWriteBytes(e.AsSpan(18), weak);
        return e;
    }

    /// <summary>struct input_event that starts (value 1) or stops (0) an uploaded effect.</summary>
    public static byte[] PlayEvent(short id, int value)
    {
        var ev = new byte[24];
        BitConverter.TryWriteBytes(ev.AsSpan(16), EvFf);
        BitConverter.TryWriteBytes(ev.AsSpan(18), id);
        BitConverter.TryWriteBytes(ev.AsSpan(20), value);
        return ev;
    }

    /// <summary>Pulses every gamepad that can rumble. Returns at once; the work happens on its own thread.</summary>
    public static void Play(int pulses)
    {
        if (!OperatingSystem.IsLinux() || Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return;
        }
        new Thread(() =>
        {
            try
            {
                var pads = InputDevice.List().Where(d => d.IsPad && d.CanRumble).ToList();
                var open = new List<(int Fd, short Id)>();
                foreach (var d in pads)
                {
                    var fd = EvdevRumble.open(d.EventPath, ORdwr | OCloexec | ONonblock);
                    if (fd < 0)
                    {
                        continue;
                    }
                    var effect = Effect(110, 0x5000, 0x9000);
                    if (ioctl(fd, EviocSff, effect) < 0)
                    {
                        close(fd);
                        continue;
                    }
                    open.Add((fd, BitConverter.ToInt16(effect, 2)));
                }
                for (var n = 0; n < pulses && open.Count > 0; n++)
                {
                    foreach (var (fd, id) in open)
                    {
                        write(fd, PlayEvent(id, 1), 24);
                    }
                    Thread.Sleep(n < pulses - 1 ? 190 : 130);
                }
                foreach (var (fd, id) in open)
                {
                    ioctl_int(fd, EviocRmff, id);
                    close(fd);
                }
            }
            catch (Exception e)
            {
                Log.Warn("rumble: " + e.Message);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }) { IsBackground = true, Name = "rumble" }.Start();
    }
}

using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Cnema.Services;

/// <summary>
/// A screenshot of the screen the game is on, for Savefile Pocket's screenshot button. GDI copies the screen in
/// a few milliseconds; a game that owns the screen exclusively comes out black that way, and then one frame is
/// taken through Desktop Duplication (ffmpeg's ddagrab) instead. Works with clipping on or off.
/// </summary>
public static class WindowsScreenshot
{
    /// <summary>"Pictures\Savefile\Warframe\Warframe 2026-12-30 18-01-41.jpg", a free name.</summary>
    public static string PathFor(string root, string? game, DateTime now)
    {
        var name = SafeName(game ?? "Screenshot");
        var folder = game is null ? root : Path.Combine(root, name);
        var stamp = $"{name} {now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)}";
        var path = Path.Combine(folder, stamp + ".jpg");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stamp} ({n}).jpg");
        return path;
    }

    private static string SafeName(string name)
    {
        var safe = new string(name.Select(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.', ' ');
        while (safe.Contains("  ")) safe = safe.Replace("  ", " ");
        return safe.Length == 0 ? "Screenshot" : safe;
    }

    /// <summary>Takes the picture and returns its path. Throws with a readable reason when it can't.</summary>
    public static async Task<string> TakeAsync(string root, string? game)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Screenshots are for Windows.");
        var (area, index) = FrontScreen();
        using var picture = Copy(area);
        var path = PathFor(root, game, DateTime.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Written under a hidden name and moved, so no gallery sees half a picture.
        var partial = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileNameWithoutExtension(path) + ".part.jpg");
        try
        {
            if (picture is null || IsBlack(picture))
            {
                Log.Info("Screenshot: the screen came out black, taking a frame through Desktop Duplication");
                if (!await FromDuplicationAsync(index, partial) && picture is null)
                    throw new InvalidOperationException("Windows didn't let Savefile read the screen.");
            }
            if (!File.Exists(partial) || new FileInfo(partial).Length == 0) await Task.Run(() => Save(picture!, partial));
            File.Move(partial, path);
            return path;
        }
        finally
        {
            try { File.Delete(partial); } catch { /* moved */ }
        }
    }

    private static void Save(SKBitmap picture, string path)
    {
        using var file = File.Create(path);
        if (!picture.Encode(file, SKEncodedImageFormat.Jpeg, 95)) throw new IOException("The picture couldn't be written.");
    }

    /// <summary>Looks at a grid of points: a real picture has at least one that isn't black.</summary>
    public static bool IsBlack(SKBitmap b)
    {
        const int steps = 48;
        for (var y = 0; y < steps; y++)
            for (var x = 0; x < steps; x++)
            {
                var c = b.GetPixel(x * (b.Width - 1) / (steps - 1), y * (b.Height - 1) / (steps - 1));
                if (c.Red > 6 || c.Green > 6 || c.Blue > 6) return false;
            }
        return true;
    }

    private static async Task<bool> FromDuplicationAsync(int screen, string path)
    {
        var ffmpeg = await CaptureProbe.FindCaptureFfmpegAsync();
        if (ffmpeg is null || !await CaptureProbe.HasDdagrabAsync(ffmpeg)) return false;
        var run = ProcessRunner.RunAsync(ffmpeg, new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi",
            "-i", $"ddagrab=output_idx={screen}:framerate=30:draw_mouse=0,hwdownload,format=bgra",
            "-frames:v", "1", "-q:v", "2", path,
        });
        if (await Task.WhenAny(run, Task.Delay(6000)) != run) return false;
        var r = await run;
        if (r.ExitCode != 0) Log.Warn($"Screenshot through Desktop Duplication failed: {r.StdErr}");
        return r.ExitCode == 0 && File.Exists(path) && new FileInfo(path).Length > 0;
    }

    /// <summary>The screen with the window in front, and its number the way Desktop Duplication counts.</summary>
    private static (ScreenArea Area, int Index) FrontScreen()
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var monitor = MonitorFromWindow(GetForegroundWindow(), 1 /* the main one when there is no window */);
        if (!GetMonitorInfo(monitor, ref info)) throw new InvalidOperationException("No screen was found.");
        var r = info.Monitor;
        var area = new ScreenArea(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        for (var i = 0; i < 8 && WindowsScreens.Area(i) is { } a; i++)
            if (a.X == area.X && a.Y == area.Y) return (area, i);
        return (area, 0);
    }

    private static SKBitmap? Copy(ScreenArea a)
    {
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        var dc = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, a.Width, a.Height);
        var old = SelectObject(dc, bmp);
        try
        {
            if (!BitBlt(dc, 0, 0, a.Width, a.Height, screen, a.X, a.Y, 0x00CC0020 | 0x40000000)) return null; // SRCCOPY | CAPTUREBLT
            SelectObject(dc, old);
            var header = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = a.Width, Height = -a.Height, Planes = 1, BitCount = 32,
            };
            var picture = new SKBitmap(new SKImageInfo(a.Width, a.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            if (GetDIBits(dc, bmp, 0, (uint)a.Height, picture.GetPixels(), ref header, 0) != 0) return picture;
            picture.Dispose();
            return null;
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important;
        public int Mask0, Mask1, Mask2; // room for the colour table GetDIBits may fill in
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int sx, int sy, uint op);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr bits, ref BitmapInfoHeader info, uint usage);
}

namespace Cnema.Services;

/// <summary>
/// A picture of the screen, full size, saved as a JPEG. Every system has its own way in:
/// <list type="bullet">
/// <item>Windows: <see cref="WindowsScreenshot"/>.</item>
/// <item>macOS: the system's own screencapture, for the display with the window in front (it needs the same Screen
/// Recording permission as clipping).</item>
/// <item>Linux on X11: one frame through ffmpeg.</item>
/// <item>gamescope and Wayland: gamescope itself, gpu-screen-recorder, the newest frame of the clip buffer, or the
/// desktop's own screenshot tool, whichever works first (the order Savefile Pocket found on real devices).</item>
/// </list>
/// </summary>
public static class ScreenshotService
{
    /// <summary>A second capture that takes longer than this shows a later moment than the press.</summary>
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(0.7);
    private static bool _fromBuffer, _recorderFast, _noGamescope;

    /// <summary>Takes the picture and returns its path. Throws with a readable reason when it can't. Call it on the UI thread.</summary>
    /// <param name="lastFrame">Saves the newest frame of the clip buffer to the path it's given (see <see cref="ICaptureBackend.SaveLastFrameAsync"/>).</param>
    public static async Task<string> TakeAsync(string root, string? game, Func<string, Task<bool>> lastFrame)
    {
        if (OperatingSystem.IsWindows()) return await WindowsScreenshot.TakeAsync(root, game);
        var display = 1;
        if (OperatingSystem.IsMacOS())
        {
            if (!PlatformShell.EnsureScreenCaptureAccess())
                throw new InvalidOperationException(T("macOS needs to allow it first: System Settings › Privacy & Security › Screen Recording."));
            display = PlatformShell.MacFrontDisplay();
        }
        var path = WindowsScreenshot.PathFor(root, game, DateTime.Now);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        // Written under a hidden name and moved, so no gallery sees half a picture.
        var partial = Path.Combine(dir, "." + Path.GetFileNameWithoutExtension(path) + ".part.jpg");
        try
        {
            var from = OperatingSystem.IsMacOS() ? await FromMacAsync(display, partial) : await FromLinuxAsync(partial, lastFrame);
            File.Move(partial, path);
            Log.Info($"Screenshot taken through {from}");
            return path;
        }
        finally
        {
            Delete(partial);
        }
    }

    private static async Task<string> FromMacAsync(int display, string output)
    {
        const string tool = "/usr/sbin/screencapture";
        var error = await RunAsync(tool, new[] { "-x", "-t", "jpg", "-D", display.ToString(), output }, output, 8);
        if (error is not null && display != 1) error = await RunAsync(tool, new[] { "-x", "-t", "jpg", output }, output, 8);
        return error is null ? "screencapture" : throw new InvalidOperationException(error);
    }

    private static async Task<string> FromLinuxAsync(string output, Func<string, Task<bool>> lastFrame)
    {
        var session = CaptureBackends.CurrentSession;
        string? error = null;
        if (session is LinuxSession.X11 or LinuxSession.None)
        {
            if (ToolLocator.Ffmpeg is not { } ffmpeg) throw new InvalidOperationException(T("Screenshots need ffmpeg, which wasn't found."));
            error = await RunAsync(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y", "-f", "x11grab", "-draw_mouse", "0",
                "-i", Environment.GetEnvironmentVariable("DISPLAY") ?? ":0", "-frames:v", "1", "-pix_fmt", "yuvj444p", "-q:v", "1", "-f", "image2", output,
            }, output, 8);
            return error is null ? "x11grab" : throw new InvalidOperationException(error);
        }
        if (session == LinuxSession.Gamescope && await FromGamescopeAsync(output)) return "gamescope";
        Delete(output);
        if (!_fromBuffer)
        {
            (var from, error) = await FromRecorderAsync(output, lastFrame);
            if (from is not null) return from;
        }
        else if (await lastFrame(output)) return "the clip buffer";
        else _fromBuffer = false; // clipping was switched off since
        // The desktop's own tool: KDE, wlroots desktops (Sway, Hyprland), GNOME.
        foreach (var (name, args) in new[]
                 {
                     ("spectacle", new[] { "-b", "-n", "-f", "-o", output }),
                     ("grim", new[] { "-t", "jpeg", "-q", "95", output }),
                     ("gnome-screenshot", new[] { "-f", output }),
                 })
        {
            if (ToolLocator.Find(name) is not { } tool) continue;
            var failed = await RunAsync(tool, args, output, 8);
            if (failed is null) return name;
            error = failed;
        }
        throw new InvalidOperationException(error ?? T("Screenshots on Wayland need gpu-screen-recorder. Install it with your package manager."));
    }

    /// <summary>The picture gamescope composites, at full size. It writes a PNG a moment after being asked.</summary>
    private static async Task<bool> FromGamescopeAsync(string output)
    {
        if (_noGamescope || ToolLocator.Find("gamescopectl") is not { } ctl || ToolLocator.Ffmpeg is not { } ffmpeg) return false;
        var png = Path.Combine(Path.GetTempPath(), $"savefile-shot-{Guid.NewGuid():N}.png");
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            if ((await ProcessRunner.RunAsync(ctl, new[] { "screenshot", png }, ct: limit.Token)).ExitCode != 0) return false;
            long last = -1;
            var ready = false;
            for (var i = 0; i < 30 && !ready; i++)
            {
                await Task.Delay(100, limit.Token);
                var size = File.Exists(png) ? new FileInfo(png).Length : 0;
                ready = size > 0 && size == last;
                last = size;
            }
            if (!ready)
            {
                _noGamescope = true;
                Log.Info("gamescope didn't write a screenshot; not asking it again");
                return false;
            }
            return await RunAsync(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y", "-i", png, "-frames:v", "1", "-update", "1",
                "-pix_fmt", "yuvj444p", "-q:v", "1", "-f", "image2", output,
            }, output, 8) is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            Delete(png);
        }
    }

    /// <summary>
    /// gpu-screen-recorder starts a second capture for a picture, which on some setups takes seconds or never answers
    /// while it also records. Until it has proved quick, the newest frame of the clip buffer is fetched alongside it,
    /// and the one that shows the moment of the press is kept.
    /// </summary>
    private static async Task<(string? From, string? Error)> FromRecorderAsync(string output, Func<string, Task<bool>> lastFrame)
    {
        if (await GsrInfo.FindAsync() is not { } gsr) return (null, null);
        var bufferFile = output + ".buffer.jpg";
        try
        {
            var buffer = _recorderFast ? null : lastFrame(bufferFile);
            using var stop = new CancellationTokenSource();
            var args = new List<string> { "-w", "screen" };
            if (gsr.Has("-q")) args.AddRange(new[] { "-q", "very_high" });
            args.AddRange(new[] { "-o", output });
            var direct = RunAsync(gsr.Path, args, output, 5, stop.Token);
            var quick = await Task.WhenAny(direct, Task.Delay(Slow)) == direct;
            var buffered = buffer is not null && await buffer;
            if (!quick && buffered)
            {
                stop.Cancel();
                await direct;
                return UseBuffer("gpu-screen-recorder is slow at it");
            }
            var error = await direct;
            _recorderFast = error is null && quick;
            if (error is null) return ("gpu-screen-recorder", null);
            if (buffer is null) buffered = await lastFrame(bufferFile);
            return buffered ? UseBuffer(error) : (null, error);
        }
        finally
        {
            Delete(bufferFile);
        }

        (string?, string?) UseBuffer(string why)
        {
            Delete(output);
            File.Move(bufferFile, output);
            _fromBuffer = true;
            Log.Info($"Screenshots come from the clip buffer from now on ({why})");
            return ("the clip buffer", null);
        }
    }

    /// <summary>Runs a tool that writes <paramref name="output"/>. Null when the picture is there, otherwise what went wrong.</summary>
    private static async Task<string?> RunAsync(string tool, IEnumerable<string> args, string output, int seconds, CancellationToken stop = default)
    {
        var name = Path.GetFileName(tool);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));
            var r = await ProcessRunner.RunAsync(tool, args, ct: limit.Token);
            if (r.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0) return null;
            var line = r.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            return line ?? F("{0} gave no picture.", name);
        }
        catch (OperationCanceledException)
        {
            return F("{0} didn't answer.", name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return ex.Message;
        }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); } catch { /* moved, or never there */ }
    }
}

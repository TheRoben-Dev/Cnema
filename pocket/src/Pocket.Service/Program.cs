using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Pocket.Core;
using Pocket.Core.Steam;
using Pocket.Core.Updates;

namespace Pocket.Service;

/// <summary>
/// `savefile-pocket`: the command line and the background service in one small native program.
/// With no arguments it opens the gallery.
/// </summary>
public static class Program
{
    private const string Help = """
        Savefile Pocket

          savefile-pocket                 open the gallery
          savefile-pocket clip            save a clip now (the last seconds of play)
          savefile-pocket screenshot      take a screenshot now
          savefile-pocket status [--json] what the clipping service is doing
          savefile-pocket service         run the clipping service (systemd starts this)
          savefile-pocket install         set up the service, the one-time permission and the Steam shortcut
          savefile-pocket setup           only the one-time permission step (asks for the password)
          savefile-pocket steam-add [--restart]   add Savefile Pocket to Steam
          savefile-pocket uninstall       stop and remove the service (clips and settings stay)
          savefile-pocket version
        """;

    public static async Task<int> Main(string[] args)
    {
        var paths = new AppPaths();
        var cmd = args.Length > 0 ? args[0].TrimStart('-') : "";
        try
        {
            switch (cmd)
            {
                case "":
                    return OpenGallery(args);
                case "service":
                    return await RunService(paths);
                case "clip" or "save-clip" or "screenshot" or "reload":
                    return Ask(paths, cmd == "save-clip" ? "clip" : cmd, args.Contains("--json"));
                case "status":
                    return Ask(paths, "status", args.Contains("--json"));
                case "version":
                    Console.WriteLine(AppUpdater.DisplayVersion(AppUpdater.CurrentAppVersion(), AppUpdater.CurrentAppTestBuild()));
                    return 0;
                case "install":
                    return Install(paths, args);
                case "setup":
                    return SetupStep(paths, args);
                case "steam-add":
                    return SteamAdd(paths, args.Contains("--restart"));
                case "uninstall":
                    Setup.RemoveService(paths);
                    Console.WriteLine("The clipping service is stopped and removed. Your clips and settings are untouched.");
                    return 0;
                case "help" or "h" or "?":
                    Console.WriteLine(Help);
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown command '{args[0]}'.\n\n{Help}");
                    return 2;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static string InstallDir => Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory)!;

    private static int OpenGallery(string[] args)
    {
        var app = Path.Combine(InstallDir, Platform.AppBinary);
        if (!File.Exists(app))
        {
            Console.Error.WriteLine($"The gallery ({Platform.AppBinary}) isn't next to this program.\n\n{Help}");
            return 1;
        }
        using var p = Process.Start(new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = InstallDir });
        p!.WaitForExit();
        return p.ExitCode;
    }

    // ---------------------------------------------------------------- client commands

    private static int Ask(AppPaths paths, string cmd, bool json)
    {
        var status = ServiceClient.Send(paths, cmd, cmd == "status" ? 3000 : 35000);
        if (status == null)
        {
            if (json)
            {
                Console.WriteLine("{\"State\":\"stopped\"}");
            }
            else
            {
                Console.Error.WriteLine("The clipping service isn't running. Start it with: systemctl --user start savefile-pocket");
            }
            return 3;
        }
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(status, PocketJson.Default.ServiceStatus));
            return status.Result == "failed" ? 1 : 0;
        }
        if (cmd is "clip" or "screenshot")
        {
            Console.WriteLine(status.Result == "saved" ? status.LastFile : $"Not saved: {(status.Error.Length > 0 ? status.Error : "clipping is " + status.State)}");
            return status.Result == "saved" ? 0 : 1;
        }
        Console.WriteLine($"Clipping: {status.State}{(status.Error.Length > 0 ? " (" + status.Error + ")" : "")}");
        Console.WriteLine($"Recorder: {(status.Recorder.Length > 0 ? status.Recorder : "none")}");
        Console.WriteLine($"Listening to {status.Pads} controller(s) and {status.Keyboards} keyboard(s){(status.KeyboardsBlocked ? " (keyboards need the one-time permission: savefile-pocket setup)" : "")}");
        Console.WriteLine($"Saved since it started: {status.ClipsSaved}");
        return 0;
    }

    // ---------------------------------------------------------------- install

    private static int Install(AppPaths paths, string[] args)
    {
        var cli = Environment.ProcessPath!;
        Setup.StageRecorder(paths);
        var (needRecorder, needKeyboards) = Setup.Missing(paths);
        if ((needRecorder || needKeyboards) && !args.Contains("--no-setup"))
        {
            Console.WriteLine("One step needs your password, once: it lets the recorder read the screen in Game Mode\nand lets clip and screenshot binds see keyboard keys.");
            var problem = Setup.Grant(paths, keyboards: true, preferSudo: !args.Contains("--pkexec") && Console.IsInputRedirected == false && Environment.GetEnvironmentVariable("TERM") is { Length: > 0 });
            Console.WriteLine(problem == null ? "Permission set." : $"{problem}\nYou can finish this later from the gallery: Settings, Clipping, Finish setup.");
        }
        if (Setup.InstallService(paths, cli) is { } note)
        {
            Console.WriteLine(note);
        }
        else
        {
            Console.WriteLine("The clipping service is running and starts with this device.");
        }
        return 0;
    }

    private static int SetupStep(AppPaths paths, string[] args)
    {
        if (args.Contains("--check"))
        {
            var (r, k) = Setup.Missing(paths);
            Console.WriteLine($"recorder permission: {(r ? "missing" : "ok")}\nkeyboard binds: {(k ? "missing" : "ok")}");
            return r ? 1 : 0;
        }
        var problem = Setup.Grant(paths, keyboards: !args.Contains("--no-keyboards"), preferSudo: args.Contains("--sudo"));
        if (problem != null)
        {
            Console.Error.WriteLine(problem);
            return 1;
        }
        Setup.RestartService();
        Console.WriteLine("Permission set. Clipping is ready.");
        return 0;
    }

    private static int SteamAdd(AppPaths paths, bool restart)
    {
        var home = paths.Home;
        if (SteamShortcuts.AccountConfigDirs(home).Count == 0)
        {
            Console.WriteLine("No Steam account found on this device yet. Sign in to Steam once, then run this again.");
            return 0;
        }
        var wasRunning = SteamShortcuts.SteamRunning(home);
        if (wasRunning && restart)
        {
            Console.WriteLine("Closing Steam...");
            if (!SteamSetup.CloseSteam(home, TimeSpan.FromSeconds(40)))
            {
                Console.Error.WriteLine("Steam didn't close. Close it yourself (Steam, Exit) and run this again.");
                return 1;
            }
        }
        var n = SteamSetup.Add(home, InstallDir);
        Console.WriteLine($"Savefile Pocket is in your Steam library ({n} account{(n == 1 ? "" : "s")}). Find it under Non-Steam in Game Mode.");
        if (wasRunning && restart)
        {
            SteamSetup.StartSteam();
        }
        return 0;
    }

    // ---------------------------------------------------------------- the service

    private static async Task<int> RunService(AppPaths paths)
    {
        AppLog.Open(paths.LogsDir, "service.log");
        Directory.CreateDirectory(paths.Runtime);
        if (ServiceClient.Send(paths, "status", 1000) != null)
        {
            Console.Error.WriteLine("The clipping service is already running.");
            return 0;
        }
        var settings = new SettingsStore(paths);
        using var service = new ClipService(settings);
        using var quit = new CancellationTokenSource();
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
        {
            c.Cancel = true;
            quit.Cancel();
        });
        using var intr = PosixSignalRegistration.Create(PosixSignal.SIGINT, c =>
        {
            c.Cancel = true;
            quit.Cancel();
        });
        try
        {
            File.Delete(paths.ServiceSocket);
        }
        catch (IOException)
        {
        }
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(paths.ServiceSocket));
        listener.Listen(8);
        AppLog.Info($"service listening on {paths.ServiceSocket}");
        await service.StartAsync();
        _ = Task.Run(() => AcceptLoop(listener, service, quit));
        try
        {
            while (!quit.IsCancellationRequested)
            {
                await Task.Delay(3000, quit.Token);
                await service.TickAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        AppLog.Info("service stopping");
        try
        {
            File.Delete(paths.ServiceSocket);
        }
        catch (IOException)
        {
        }
        return 0;
    }

    private static async Task AcceptLoop(Socket listener, ClipService service, CancellationTokenSource quit)
    {
        while (!quit.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(quit.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        client.ReceiveTimeout = 2000;
                        var buf = new byte[4096];
                        var sb = new StringBuilder();
                        while (!sb.ToString().Contains('\n') && sb.Length < 4096)
                        {
                            var n = await client.ReceiveAsync(buf);
                            if (n <= 0)
                            {
                                break;
                            }
                            sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                        }
                        var req = JsonSerializer.Deserialize(sb.ToString(), PocketJson.Default.ServiceRequest) ?? new ServiceRequest();
                        var result = "";
                        switch (req.Cmd)
                        {
                            case "clip":
                                result = await service.SaveClipAsync() != null ? "saved" : "failed";
                                break;
                            case "screenshot":
                                result = await service.ScreenshotAsync() != null ? "saved" : "failed";
                                break;
                            case "reload":
                                await service.TickAsync();
                                await service.ApplyAsync();
                                break;
                            case "quit":
                                quit.Cancel();
                                break;
                        }
                        var line = JsonSerializer.Serialize(service.Status(result), PocketJson.Default.ServiceStatus).ReplaceLineEndings("") + "\n";
                        await client.SendAsync(Encoding.UTF8.GetBytes(line));
                    }
                    catch (Exception e) when (e is SocketException or IOException or JsonException)
                    {
                        AppLog.Warn("service request: " + e.Message);
                    }
                }
            });
        }
    }
}

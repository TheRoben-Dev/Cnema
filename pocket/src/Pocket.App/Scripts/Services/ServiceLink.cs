using Godot;
using Pocket.Core;
using Pocket.Core.Updates;
using Pocket.App.Ui;

namespace Pocket.App;

/// <summary>
/// The gallery's line to the clipping service (a separate small program that keeps running in
/// Game Mode). Asks it how it's doing every couple of seconds, only while the gallery is in front.
/// </summary>
public partial class ServiceLink : Node
{
    private readonly AppPaths _paths;
    private double _clock = 10;
    private bool _asking;
    private int _saved = -1;
    private string _lastFile = "";

    public ServiceLink(AppPaths paths) => _paths = paths;

    /// <summary>What the service last said, or null when it isn't running.</summary>
    public ServiceStatus? Status { get; private set; }

    /// <summary>True once the service has been asked at least once.</summary>
    public bool Known { get; private set; }

    public event Action? Changed;

    /// <summary>A clip or screenshot was saved since the last look.</summary>
    public event Action? NewCapture;

    public override void _Process(double delta)
    {
        if (!Main.Awake)
        {
            return;
        }
        _clock += delta;
        if (_clock >= 2 && !_asking)
        {
            _clock = 0;
            if (DesktopApp.Used)
            {
                AskDesktop();
            }
            else
            {
                Ask("status");
            }
        }
    }

    public void Poke() => _clock = 10;

    private async void Ask(string cmd)
    {
        _asking = true;
        ServiceStatus? status = null;
        try
        {
            status = await Task.Run(() => ServiceClient.Send(_paths, cmd, 1500));
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or TimeoutException or System.Text.Json.JsonException)
        {
        }
        finally
        {
            _asking = false;
        }
        if (!IsInstanceValid(this) || !IsInsideTree())
        {
            return;
        }
        Take(status, false);
    }

    private void Take(ServiceStatus? status, bool changed)
    {
        var before = Signature(Status);
        Status = status;
        Known = true;
        if (status != null)
        {
            if (_saved >= 0 && (status.ClipsSaved != _saved || status.LastFile != _lastFile))
            {
                NewCapture?.Invoke();
            }
            _saved = status.ClipsSaved;
            _lastFile = status.LastFile;
        }
        if (changed || before != Signature(status))
        {
            Changed?.Invoke();
        }
    }

    private static string Signature(ServiceStatus? s) =>
        s == null ? "-" : $"{s.State}|{s.Error}|{s.Detail}|{s.Game}|{s.Pads}|{s.Keyboards}|{s.KeyboardsBlocked}|{s.Recorder}|{string.Join(',', s.RefusedKeys)}";

    /// <summary>Sends a command (clip, screenshot, reload) and returns the answer, or null when the service isn't there.</summary>
    public Task<ServiceStatus?> Command(string cmd, int timeoutMs = 20000) => DesktopApp.Used ? DesktopCommand(cmd, timeoutMs) : Task.Run(() =>
    {
        try
        {
            return ServiceClient.Send(_paths, cmd, timeoutMs);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or TimeoutException or System.Text.Json.JsonException)
        {
            return null;
        }
    });

    /// <summary>The settings changed: the service picks them up now rather than at its next look.</summary>
    public async void Reload()
    {
        if (DesktopApp.Used)
        {
            SendSettings();
            return;
        }
        await Command("reload", 2000);
        Poke();
    }

    /// <summary>While a bind is being recorded in Settings, the service ignores the buttons.</summary>
    public void PauseBinds(bool paused)
    {
        if (DesktopApp.Used)
        {
            _ = DesktopCommand(paused ? "hold" : "release", 3000);
            return;
        }
        var file = Path.Combine(_paths.Runtime, "binds-paused");
        try
        {
            if (paused)
            {
                Directory.CreateDirectory(_paths.Runtime);
                File.WriteAllText(file, "");
            }
            else if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("binds pause: " + e.Message);
        }
    }

    /// <summary>The command-line program that is also the service, next to the app (release installs only).</summary>
    public static string? Cli(AppUpdater updater)
    {
        var cli = Path.Combine(updater.InstallDir, Platform.CliBinary);
        return File.Exists(cli) ? cli : null;
    }

    /// <summary>
    /// At start: makes sure the service is installed and is this version. An install that lost its
    /// service (a new login session, a moved folder) heals itself here.
    /// </summary>
    public void EnsureRunning(AppUpdater updater)
    {
        if (DesktopApp.Used)
        {
            EnsureDesktop(updater);
            return;
        }
        if (Cli(updater) is not { } cli)
        {
            return;  // a development build: the service is started by hand
        }
        var mine = updater.CurrentDisplay;
        Task.Run(() =>
        {
            try
            {
                var status = ServiceClient.Send(_paths, "status", 1500);
                var unit = Setup.UnitPath(_paths);
                var stale = !File.Exists(unit) || !File.ReadAllText(unit).Contains(cli, StringComparison.Ordinal);
                if (stale)
                {
                    AppLog.Info("service: installing the unit " + (Setup.InstallService(_paths, cli) ?? "(started)"));
                }
                else if (status == null || status.Version != mine)
                {
                    AppLog.Info($"service: restarting ({(status == null ? "not running" : "version " + status.Version)})");
                    Setup.RestartService();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException or TimeoutException or System.Text.Json.JsonException)
            {
                AppLog.Warn("service check: " + e.Message);
            }
        });
    }

    public void RestartAfterUpdate()
    {
        if (DesktopApp.Used)
        {
            return;  // Savefile is an app of its own, with its own updates
        }
        try
        {
            Setup.RestartService();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            AppLog.Warn("service restart: " + e.Message);
        }
    }

    /// <summary>One short line for the header chip and Settings.</summary>
    public (string Text, Color Color) Summary()
    {
        var s = Status;
        if (!Known)
        {
            return ("", UiTheme.Dim);
        }
        if (s == null)
        {
            return DesktopApp.Used ? DesktopSummary() : ("Clipping is off", UiTheme.Dim);
        }
        return s.State switch
        {
            "recording" => ("Ready to clip", UiTheme.Good),
            "starting" => ("Starting…", UiTheme.Warn),
            "blocked" => ("Switched off in Savefile", UiTheme.Warn),
            "setup" => ("Needs one more step", UiTheme.Warn),
            "missing" => ("Recorder missing", UiTheme.Bad),
            "error" => ("Clipping has a problem", UiTheme.Bad),
            _ => ("Clipping is off", UiTheme.Dim),
        };
    }
}

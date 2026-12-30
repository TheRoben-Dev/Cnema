using System.Runtime.Versioning;
using Godot;
using Pocket.Core;
using Pocket.App.Ui;

namespace Pocket.App;

/// <summary>
/// Windows: the desktop app, Savefile, does the clipping. The capture settings are Savefile's: they are read from
/// it whenever it answers, and a change made here is sent over. The buttons, the rumble and the screenshots folder
/// are Pocket's and are told to Savefile at every start.
/// </summary>
public partial class ServiceLink
{
    private DesktopReply? _reply;
    private int _greetedPid;
    private bool _sending;
    private bool _sendAgain;
    private bool _adopting;
    private ulong _unansweredSinceMs;
    private bool _started;
    private bool _telling;

    /// <summary>How the desktop app is doing. Only means something where <see cref="DesktopApp.Used"/>.</summary>
    public DesktopState Desktop { get; private set; } = DesktopState.Unknown;

    /// <summary>Savefile's own program, when it is on this computer.</summary>
    public string? DesktopExe { get; private set; }

    private static PocketSettings S => Main.Instance.Settings.Current;

    private async void AskDesktop()
    {
        _asking = true;
        var remembered = S.DesktopExe;
        DesktopReply? reply = null;
        var running = false;
        string? exe = null;
        try
        {
            (reply, running, exe) = await Task.Run(() =>
            {
                var r = DesktopApp.Send(new DesktopRequest(), 1500);
                return (r, r != null || DesktopApp.Running(), r != null ? r.Exe : DesktopApp.FindExe(remembered));
            });
        }
        finally
        {
            _asking = false;
        }
        if (!IsInstanceValid(this) || !IsInsideTree())
        {
            return;
        }
        var before = Desktop;
        DesktopExe = exe;
        if (reply != null)
        {
            Desktop = DesktopState.Linked;
            _unansweredSinceMs = 0;
            Heard(reply);
        }
        else
        {
            _reply = null;
            _greetedPid = 0;
            var now = Time.GetTicksMsec();
            if (_unansweredSinceMs == 0)
            {
                _unansweredSinceMs = now;
            }
            // A Savefile that starts needs a moment (its loading screen, an update) before it answers.
            Desktop = running ? now - _unansweredSinceMs < 45_000 ? DesktopState.Starting : DesktopState.TooOld
                : exe != null ? DesktopState.Stopped : DesktopState.Missing;
        }
        if (before != Desktop)
        {
            AppLog.Info($"Savefile: {Desktop}{(reply != null ? $" ({reply.Version}, {reply.Recorder})" : "")}");
        }
        Take(reply == null ? null : DesktopApp.ToStatus(reply), before != Desktop);
    }

    /// <summary>An answer came in: take its settings over, and introduce ourselves to a Savefile that just started.</summary>
    private void Heard(DesktopReply reply)
    {
        if (_greetedPid != reply.Pid)
        {
            _greetedPid = reply.Pid;
            Adopt(reply);
            SendSettings(everything: false);
            SyncMarks(both: true);
            return;
        }
        if (!_sending)
        {
            Adopt(reply);
        }
    }

    private void Adopt(DesktopReply reply)
    {
        _reply = reply;
        var mine = S;
        var theirs = DesktopApp.Adopt(mine, reply);
        if (theirs == mine)
        {
            return;
        }
        _adopting = true;
        try
        {
            Main.Instance.Settings.Save(theirs);
        }
        finally
        {
            _adopting = false;
        }
        if (!PathUtil.Same(theirs.ClipsDir.Length > 0 ? theirs.ClipsDir : ".", mine.ClipsDir.Length > 0 ? mine.ClipsDir : "."))
        {
            Main.Instance.Rescan();
        }
        Changed?.Invoke();
    }

    /// <summary>The settings changed here. False when that was only us taking over Savefile's.</summary>
    public bool WantsReload => !_adopting;

    /// <summary>Sends what differs. Changes made while a message is under way go in the next one.</summary>
    private async void SendSettings(bool everything = true)
    {
        if (_sending)
        {
            _sendAgain = true;
            return;
        }
        if (_reply == null)
        {
            return;  // no Savefile: it hears everything when it turns up
        }
        _sending = true;
        DesktopReply? reply = null;
        try
        {
            do
            {
                _sendAgain = false;
                var request = DesktopApp.Configure(S, Main.Instance.Settings.ShotsDir, everything ? _reply : null);
                everything = true;
                reply = await Task.Run(() => DesktopApp.Send(request, 15000));
                if (!IsInstanceValid(this) || !IsInsideTree())
                {
                    return;
                }
                if (reply == null)
                {
                    break;
                }
                if (reply.Result.Length > 0 && reply.Result != "ok")
                {
                    AppLog.Warn("Savefile: " + reply.Result);
                    Main.Instance.Error(reply.Result);
                }
                _reply = reply;
            }
            while (_sendAgain);
        }
        finally
        {
            _sending = false;
        }
        if (reply != null)
        {
            Adopt(reply);
        }
        Poke();
    }

    /// <summary>Tells Savefile the stars and titles set here, and (at the first contact) takes over its own.</summary>
    public async void SyncMarks(bool both = false)
    {
        if (!DesktopApp.Used || _reply == null || _telling)
        {
            return;
        }
        _telling = true;
        try
        {
            var library = Main.Instance.Library;
            await Task.Run(() =>
            {
                for (var round = 0; round < 3 && library.Untold() is { Count: > 0 } marks; round++)
                {
                    if (DesktopApp.Send(new DesktopRequest { Cmd = "mark", Marks = marks }, 8000)?.Result != "ok")
                    {
                        return;  // they stay marked as untold for next time
                    }
                    library.Told(marks);
                }
                if (both && DesktopApp.Send(new DesktopRequest { Cmd = "library" }, 15000)?.Marks is { } theirs)
                {
                    library.Adopt(theirs);
                }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("stars and titles: " + e.Message);
        }
        finally
        {
            _telling = false;
        }
    }

    private Task<ServiceStatus?> DesktopCommand(string cmd, int timeoutMs) => Task.Run(() =>
        DesktopApp.Send(new DesktopRequest { Cmd = cmd }, timeoutMs) is { } r ? DesktopApp.ToStatus(r) : null);

    /// <summary>At start: Savefile comes along in the tray, unless that is switched off or it runs already.</summary>
    private void EnsureDesktop(Pocket.Core.Updates.AppUpdater updater)
    {
        var start = S.StartDesktop && !_started;
        _started = true;
        var remembered = S.DesktopExe;
        Task.Run(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                NoteVersion(updater.CurrentDisplay);
            }
            if (start && !DesktopApp.Running() && DesktopApp.Send(new DesktopRequest(), 800) == null && DesktopApp.FindExe(remembered) is { } exe)
            {
                AppLog.Info("starting Savefile in the tray: " + exe);
                DesktopApp.Start(exe);
            }
        });
    }

    /// <summary>Starts Savefile now (the Status row).</summary>
    public bool StartDesktop()
    {
        _unansweredSinceMs = 0;
        return DesktopExe is { } exe && DesktopApp.Start(exe);
    }

    /// <summary>Updates happen inside the app, so Windows' list of installed apps is told the version by the app too.</summary>
    [SupportedOSPlatform("windows")]
    private static void NoteVersion(string version)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{3C0F6B52-8A17-4D0E-B7C4-91E5A2D6F038}_is1", writable: true);
            if (key?.GetValue("DisplayVersion") is string old && old != version)
            {
                key.SetValue("DisplayVersion", version);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("installed version: " + e.Message);
        }
    }

    private (string Text, Color Color) DesktopSummary() => Desktop switch
    {
        DesktopState.Unknown => ("", UiTheme.Dim),
        DesktopState.Starting => ("Starting…", UiTheme.Warn),
        DesktopState.TooOld => ("Savefile needs an update", UiTheme.Warn),
        DesktopState.Stopped => ("Savefile isn't running", UiTheme.Dim),
        DesktopState.Missing => ("Gallery only", UiTheme.Dim),
        _ => ("Clipping is off", UiTheme.Dim),
    };
}

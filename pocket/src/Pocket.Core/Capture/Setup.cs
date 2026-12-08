using System.Diagnostics;
using System.Security.Cryptography;

namespace Pocket.Core;

/// <summary>
/// What installing does beyond copying files: the background service (a systemd user unit, so it
/// starts with the handheld in Game Mode and Desktop Mode alike) and the one-time permission step.
/// All of it is per user except that one step, which asks for the password once.
/// </summary>

public static class Setup
{
    public const string UnitName = "savefile-pocket.service";
    public const string UdevRule = "/etc/udev/rules.d/70-savefile-pocket.rules";
    public const string SystemRecorderDir = "/var/lib/savefile-pocket/recorder";

    public static string UnitPath(AppPaths paths) => Path.Combine(Path.GetDirectoryName(paths.Config)!, "systemd", "user", UnitName);

    public static string UnitText(string cli) => $"""
        [Unit]
        Description=Savefile Pocket clipping service
        Documentation=https://github.com/TheRoben-Dev/Cnema

        [Service]
        ExecStart="{cli}" service
        Restart=on-failure
        RestartSec=5
        # Out of the way of games: low CPU and disk priority, and never the last to be squeezed for memory.
        Nice=5
        IOSchedulingClass=idle
        OOMScoreAdjust=200

        [Install]
        WantedBy=default.target

        """.Replace("\r\n", "\n");

    private static (int Code, string Output) Run(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, o.Trim());
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return (127, e.Message);
        }
    }

    /// <summary>Writes the unit and starts it now and at every login. Returns a note when systemd isn't there.</summary>
    public static string? InstallService(AppPaths paths, string cli)
    {
        var unit = UnitPath(paths);
        Directory.CreateDirectory(Path.GetDirectoryName(unit)!);
        File.WriteAllText(unit, UnitText(cli));
        var (reload, _) = Run("systemctl", "--user", "daemon-reload");
        if (reload != 0)
        {
            // No session bus here (an SSH shell, a container): enable it by hand, the way systemctl would.
            try
            {
                var wants = Path.Combine(Path.GetDirectoryName(unit)!, "default.target.wants");
                Directory.CreateDirectory(wants);
                var link = Path.Combine(wants, UnitName);
                if (!File.Exists(link) && new FileInfo(link).LinkTarget == null)
                {
                    File.CreateSymbolicLink(link, unit);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "systemd's user session isn't reachable from here, and the service couldn't be enabled: " + e.Message;
            }
            return "systemd's user session isn't reachable from here, so the service wasn't started. It starts at the next login.";
        }
        var (code, output) = Run("systemctl", "--user", "enable", "--now", UnitName);
        if (code != 0)
        {
            return "The clipping service couldn't be started: " + output;
        }
        Run("systemctl", "--user", "restart", UnitName);
        return null;
    }

    public static void RestartService() => Run("systemctl", "--user", "restart", UnitName);

    public static bool ServiceInstalled(AppPaths paths) => File.Exists(UnitPath(paths));

    public static void RemoveService(AppPaths paths)
    {
        Run("systemctl", "--user", "disable", "--now", UnitName);
        try
        {
            File.Delete(Path.Combine(Path.GetDirectoryName(UnitPath(paths))!, "default.target.wants", UnitName));
            File.Delete(UnitPath(paths));
        }
        catch (IOException)
        {
        }
        Run("systemctl", "--user", "daemon-reload");
    }

    private static string Hash(string file)
    {
        using var f = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    /// <summary>
    /// Copies the bundled recorder into the data folder, where app updates leave it alone. A copy
    /// that's already the same is kept (and so is its permission). Returns the folder, or null
    /// when no recorder is bundled.
    /// </summary>
    public static string? StageRecorder(AppPaths paths)
    {
        if (MediaTools.ToolsDir is not { } tools || !File.Exists(Path.Combine(tools, Recorder.Program)) || !File.Exists(Path.Combine(tools, Recorder.Helper)))
        {
            return null;
        }
        var dest = paths.GrantedRecorderDir;
        Directory.CreateDirectory(dest);
        foreach (var name in new[] { Recorder.Program, Recorder.Helper })
        {
            var from = Path.Combine(tools, name);
            var to = Path.Combine(dest, name);
            if (File.Exists(to) && Hash(from) == Hash(to))
            {
                continue;
            }
            var tmp = to + ".new";
            File.Copy(from, tmp, overwrite: true);
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.Move(tmp, to, overwrite: true);
        }
        return dest;
    }

    /// <summary>What still needs the password: (the recorder's permission, the keyboard rule).</summary>
    public static (bool Recorder, bool Keyboards) Missing(AppPaths paths)
    {
        var helper = Path.Combine(paths.GrantedRecorderDir, Recorder.Helper);
        var systemHelper = Path.Combine(SystemRecorderDir, Recorder.Helper);
        var granted = Recorder.HasCapability(helper) || Recorder.HasCapability(systemHelper)
            || (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => d.Length > 0 && Recorder.HasCapability(Path.Combine(d, Recorder.Helper)));
        return (!granted, !File.Exists(UdevRule));
    }

    /// <summary>
    /// The script that runs as root, once. It does two things and nothing else: lets the
    /// recorder's small helper read the screen (the "sys_admin" file capability), and lets the
    /// logged-in user's programs see keyboard keys (a udev rule), which keyboard binds need.
    /// On a home folder mounted "nosuid", where capabilities are ignored, the recorder is copied
    /// to /var/lib/savefile-pocket instead.
    /// </summary>
    public static string GrantScript(string recorderDir, bool homeIsNoSuid, bool keyboards) => $$"""
        #!/bin/sh
        set -e
        dir='{{recorderDir}}'
        {{(homeIsNoSuid ? $"mkdir -p '{SystemRecorderDir}'\ninstall -m755 \"$dir/{Recorder.Program}\" \"$dir/{Recorder.Helper}\" '{SystemRecorderDir}/'\ndir='{SystemRecorderDir}'" : "")}}
        setcap cap_sys_admin+ep "$dir/{{Recorder.Helper}}"
        {{(keyboards ? $"printf '%s\\n' '# Savefile Pocket: lets the logged-in user see keyboard keys, for clip and screenshot binds.' 'SUBSYSTEM==\"input\", KERNEL==\"event*\", ENV{{ID_INPUT_KEYBOARD}}==\"1\", TAG+=\"uaccess\"' > '{UdevRule}'\nudevadm control --reload || true\nudevadm trigger --subsystem-match=input || true" : "")}}
        echo done

        """.Replace("\r\n", "\n");

    /// <summary>
    /// Runs the one-time permission step: pkexec (a password window in Desktop Mode), or sudo when
    /// started from a terminal. Returns null when it worked, else what went wrong in plain words.
    /// </summary>
    public static string? Grant(AppPaths paths, bool keyboards = true, bool preferSudo = false)
    {
        var dir = StageRecorder(paths);
        if (dir == null)
        {
            return "No recorder is bundled with this copy of Savefile Pocket.";
        }
        var nosuid = false;
        try
        {
            nosuid = Recorder.OnNoSuidMount(Path.Combine(dir, Recorder.Helper), File.ReadAllText("/proc/mounts"));
        }
        catch (IOException)
        {
        }
        var script = Path.Combine(paths.Runtime, "grant.sh");
        Directory.CreateDirectory(paths.Runtime);
        File.WriteAllText(script, GrantScript(dir, nosuid, keyboards));
        try
        {
            var tool = preferSudo && MediaTools.Find("sudo") != null ? "sudo" : MediaTools.Find("pkexec") != null ? "pkexec" : "sudo";
            var (code, output) = Run(tool, "/bin/sh", script);
            if (code == 0)
            {
                return null;
            }
            AppLog.Warn($"permission step failed ({tool}, exit {code}): {output}");
            return code is 126 or 127
                ? "The password window was closed, or this system has no way to ask for it. On a Steam Deck, set a password first: open Konsole in Desktop Mode and type passwd."
                : "The permission step failed: " + (output.Length > 0 ? output.Split('\n')[^1] : $"exit code {code}");
        }
        finally
        {
            try
            {
                File.Delete(script);
            }
            catch (IOException)
            {
            }
        }
    }
}

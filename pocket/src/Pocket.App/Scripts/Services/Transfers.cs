using Godot;
using Pocket.App.Ui;
using Pocket.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Pocket.App;

/// <summary>
/// Getting clips off the handheld: a copy of everything to a folder you choose (an SD card, a
/// mounted share), and a backup to your own server over SFTP. Both live in the gallery, not in
/// the clipping service: they only run while the gallery is open, and they wait whenever a game
/// has the screen.
/// </summary>
public partial class Transfers : Node
{
    private CancellationTokenSource? _cts;

    public bool Busy => _cts != null;

    /// <summary>What is running, for Settings: "Exporting 3 of 12", or the last result.</summary>
    public string Status { get; private set; } = "";

    public event Action? Changed;

    private static Main App => Main.Instance;

    private void Say(string status)
    {
        Status = status;
        Callable.From(() => Changed?.Invoke()).CallDeferred();
    }

    /// <summary>When the gallery opens: whatever the user asked to happen then.</summary>
    public void OnOpen()
    {
        var s = App.Settings.Current;
        if (s.ExportOnOpen && s.ExportDir.Length > 0)
        {
            Export(all: false, quiet: true);
        }
        else if (s.Backup && s.BackupHost.Length > 0)
        {
            Backup(quiet: true);
        }
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>Waits while a game has the screen, so copying never competes with it.</summary>
    private static async Task WhileAsleep(CancellationToken ct)
    {
        while (!Main.Awake)
        {
            await Task.Delay(1000, ct);
        }
    }

    private static string Relative(ClipItem item) =>
        Path.Combine(item.Kind == ClipKind.Clip ? "Clips" : "Screenshots", ClipLibrary.SafeName(item.Game), item.FileName);

    // ---- export to a folder ----

    /// <summary>
    /// Copies clips and screenshots into the export folder as Clips/&lt;Game&gt;/… and
    /// Screenshots/&lt;Game&gt;/…. <paramref name="all"/> = everything again (files already there
    /// with the same size are skipped); otherwise only what hasn't been exported yet.
    /// </summary>
    public async void Export(bool all, bool quiet = false)
    {
        if (Busy)
        {
            return;
        }
        var dir = App.Settings.Current.ExportDir;
        if (dir.Length == 0)
        {
            App.Error("Choose an export folder first.");
            return;
        }
        var cts = _cts = new CancellationTokenSource();
        var items = App.Library.All.Where(i => all || !App.Library.IsExported(i)).ToList();
        var copied = 0;
        var skipped = 0;
        try
        {
            if (items.Count == 0)
            {
                Say(Loc.T("Everything is exported already."));
                if (!quiet)
                {
                    App.Toast("Everything is exported already.");
                }
                return;
            }
            await Task.Run(async () =>
            {
                if (!Directory.Exists(dir))
                {
                    // A folder on a card that isn't in: don't quietly fill the internal drive instead.
                    var parent = Path.GetDirectoryName(PathUtil.TrimEnd(dir));
                    if (parent == null || !Directory.Exists(parent))
                    {
                        throw new DirectoryNotFoundException(Loc.F("The export folder {0} isn't there. Is the card or drive connected?", dir));
                    }
                    Directory.CreateDirectory(dir);
                }
                for (var n = 0; n < items.Count; n++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    await WhileAsleep(cts.Token);
                    var item = items[n];
                    Say(Loc.F("Exporting {0} of {1}", n + 1, items.Count));
                    var dest = Path.Combine(dir, Relative(item));
                    if (File.Exists(dest) && new FileInfo(dest).Length == item.Size)
                    {
                        skipped++;
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        var part = dest + ".part";
                        await using (var from = new FileStream(item.Path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite, 1 << 20, true))
                        await using (var to = new FileStream(part, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 1 << 20, true))
                        {
                            await from.CopyToAsync(to, cts.Token);
                        }
                        File.SetLastWriteTime(part, item.Created);
                        File.Move(part, dest, overwrite: true);
                        copied++;
                    }
                    App.Library.SetExported(item);
                }
            }, cts.Token);
            var done = copied == 0
                ? Loc.T("Everything is exported already.")
                : Loc.F(copied == 1 ? "Exported {0} item to {1}." : "Exported {0} items to {1}.", copied, Fmt.Folder(dir));
            Say(done);
            AppLog.Info($"export: {copied} copied, {skipped} already there, to {dir}");
            if (!quiet || copied > 0)
            {
                App.Success(done);
            }
        }
        catch (OperationCanceledException)
        {
            Say(Loc.F("Export stopped after {0} items.", copied));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("export: " + e.Message);
            Say(Loc.T("Export failed:") + " " + e.Message);
            if (!quiet)
            {
                App.Error(Loc.T("Export failed:") + " " + e.Message);
            }
        }
        finally
        {
            _cts = null;
            cts.Dispose();
            App.Library.Flush();
            Callable.From(() => Changed?.Invoke()).CallDeferred();
        }
    }

    // ---- backup to your own server (SFTP) ----

    private string SecretFile => Path.Combine(App.Paths.Config, "backup-secret");

    /// <summary>The server password (or key passphrase), kept in a file only this user can read.</summary>
    public string Secret
    {
        get
        {
            try
            {
                return File.Exists(SecretFile) ? File.ReadAllText(SecretFile).TrimEnd('\n') : "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "";
            }
        }
        set
        {
            Directory.CreateDirectory(App.Paths.Config);
            if (value.Length == 0)
            {
                File.Delete(SecretFile);
                return;
            }
            File.WriteAllText(SecretFile, value);
            if (!OperatingSystem.IsWindows())  // there it sits in the user's own AppData
            {
                File.SetUnixFileMode(SecretFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
    }

    /// <summary>The user's own SSH key, if there is one (used before the password).</summary>
    public string? KeyFile => new[] { "id_ed25519", "id_ecdsa", "id_rsa" }
        .Select(n => Path.Combine(App.Paths.Home, ".ssh", n)).FirstOrDefault(File.Exists);

    private SftpClient Connect(out string? newHostKey)
    {
        var s = App.Settings.Current;
        var user = s.BackupUser.Trim();
        var secret = Secret;
        var methods = new List<AuthenticationMethod>();
        if (KeyFile is { } keyFile)
        {
            try
            {
                methods.Add(new PrivateKeyAuthenticationMethod(user, secret.Length > 0 ? new PrivateKeyFile(keyFile, secret) : new PrivateKeyFile(keyFile)));
            }
            catch (Exception e) when (e is SshException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
            {
                AppLog.Info($"backup: not using the SSH key {keyFile} ({e.Message})");
            }
        }
        if (secret.Length > 0)
        {
            methods.Add(new PasswordAuthenticationMethod(user, secret));
            var interactive = new KeyboardInteractiveAuthenticationMethod(user);
            interactive.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts)
                {
                    prompt.Response = secret;
                }
            };
            methods.Add(interactive);
        }
        if (methods.Count == 0)
        {
            throw new InvalidOperationException(Loc.T("Type the server's password first (or put an SSH key in ~/.ssh)."));
        }
        var info = new ConnectionInfo(s.BackupHost.Trim(), s.BackupPort is > 0 and < 65536 ? s.BackupPort : 22, user, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        var client = new SftpClient(info) { OperationTimeout = TimeSpan.FromMinutes(5) };
        string? seen = null;
        string? fresh = null;
        var trusted = s.BackupHostKey.Trim();
        client.HostKeyReceived += (_, e) =>
        {
            seen = "SHA256:" + e.FingerPrintSHA256;
            if (trusted.Length == 0)
            {
                // Trust on first use, like ssh does. Settings shows the fingerprint to compare.
                fresh = seen;
                e.CanTrust = true;
            }
            else
            {
                e.CanTrust = trusted == seen;
            }
        };
        try
        {
            client.Connect();
        }
        catch (SshConnectionException) when (seen != null && trusted.Length > 0 && trusted != seen)
        {
            client.Dispose();
            throw new InvalidOperationException(Loc.T("The server's key has changed since the first connection. If you reinstalled the server, choose Forget the server's key and try again."));
        }
        catch
        {
            client.Dispose();
            throw;
        }
        newHostKey = fresh;
        return client;
    }

    private static string Friendly(Exception e) => e switch
    {
        SshAuthenticationException => Loc.T("The server didn't accept the user name or password."),
        System.Net.Sockets.SocketException or SshOperationTimeoutException => Loc.T("The server didn't answer. Check the address, and that this device is on the same network."),
        SftpPermissionDeniedException => Loc.T("That user isn't allowed to write to the backup folder on the server."),
        _ => e.Message,
    };

    private static void MakeFolders(SftpClient client, string dir, HashSet<string> made)
    {
        if (dir.Length == 0 || made.Contains(dir))
        {
            return;
        }
        string? path = dir.StartsWith('/') ? "" : null;
        foreach (var part in dir.Split('/'))
        {
            if (part.Length == 0)
            {
                continue;
            }
            path = path == null ? part : path + "/" + part;
            if (part == "." || made.Contains(path))
            {
                continue;
            }
            if (!client.Exists(path))
            {
                try
                {
                    client.CreateDirectory(path);
                }
                catch (SftpException) when (client.Exists(path))
                {
                }
            }
            made.Add(path);
        }
    }

    private void RememberHostKey(string? key)
    {
        if (key != null)
        {
            Callable.From(() => App.Settings.Save(App.Settings.Current with { BackupHostKey = key })).CallDeferred();
            AppLog.Info("backup: trusting the server's key " + key);
        }
    }

    /// <summary>Connects, writes a tiny file and removes it. Returns null when all is well, else why not.</summary>
    public Task<string?> Test() => Task.Run(() =>
    {
        try
        {
            using var client = Connect(out var key);
            RememberHostKey(key);
            var root = Root();
            var made = new HashSet<string>();
            MakeFolders(client, root, made);
            var probe = root + "/.savefile-test";
            client.WriteAllText(probe, "ok");
            client.DeleteFile(probe);
            return (string?)null;
        }
        catch (Exception e) when (e is SshException or System.Net.Sockets.SocketException or InvalidOperationException or IOException or ArgumentException)
        {
            AppLog.Warn("backup test: " + e.Message);
            return Friendly(e);
        }
    });

    private static string Root()
    {
        var folder = App.Settings.Current.BackupFolder.Trim().Replace('\\', '/').TrimEnd('/');
        return folder.Length == 0 ? "." : folder;
    }

    /// <summary>Uploads what the server doesn't have yet.</summary>
    public async void Backup(bool quiet = false)
    {
        if (Busy)
        {
            return;
        }
        var s = App.Settings.Current;
        if (s.BackupHost.Trim().Length == 0 || s.BackupUser.Trim().Length == 0)
        {
            App.Error("Fill in the server's address and user name first.");
            return;
        }
        var cts = _cts = new CancellationTokenSource();
        var items = App.Library.All.Where(i => !App.Library.IsBackedUp(i)).ToList();
        var sent = 0;
        try
        {
            if (items.Count == 0)
            {
                Say(Loc.T("Everything is backed up."));
                if (!quiet)
                {
                    App.Toast("Everything is backed up.");
                }
                return;
            }
            await Task.Run(async () =>
            {
                await WhileAsleep(cts.Token);
                Say(Loc.T("Connecting to your server…"));
                using var client = Connect(out var key);
                RememberHostKey(key);
                var root = Root();
                var made = new HashSet<string>();
                for (var n = 0; n < items.Count; n++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    await WhileAsleep(cts.Token);
                    var item = items[n];
                    Say(Loc.F("Backing up {0} of {1}", n + 1, items.Count));
                    var target = root + "/" + Relative(item).Replace('\\', '/');
                    var existing = client.Exists(target) ? client.GetAttributes(target).Size : -1;
                    if (existing != item.Size)
                    {
                        MakeFolders(client, target[..target.LastIndexOf('/')], made);
                        var part = target + ".part";
                        await using (var file = new FileStream(item.Path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite, 1 << 16, true))
                        {
                            await client.UploadFileAsync(file, part, cts.Token);
                        }
                        if (client.Exists(target))
                        {
                            client.DeleteFile(target);
                        }
                        client.RenameFile(part, target);
                        sent++;
                    }
                    App.Library.SetBackedUp(item);
                }
            }, cts.Token);
            var done = sent == 0 ? Loc.T("Everything is backed up.") : Loc.F(sent == 1 ? "Backed up {0} item." : "Backed up {0} items.", sent);
            Say(done);
            AppLog.Info($"backup: {sent} uploaded");
            if (!quiet || sent > 0)
            {
                App.Success(done);
            }
        }
        catch (OperationCanceledException)
        {
            Say(Loc.F("Backup stopped after {0} items.", sent));
        }
        catch (Exception e) when (e is SshException or System.Net.Sockets.SocketException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("backup: " + e);
            Say(Loc.T("Backup failed:") + " " + Friendly(e));
            if (!quiet)
            {
                App.Error(Loc.T("Backup failed:") + " " + Friendly(e));
            }
        }
        finally
        {
            _cts = null;
            cts.Dispose();
            App.Library.Flush();
            Callable.From(() => Changed?.Invoke()).CallDeferred();
        }
    }
}

using Tmds.DBus.Protocol;

namespace Cnema.Services;

/// <summary>
/// Linux desktop integration over the session D-Bus (KDE Plasma 6, GNOME and others), nothing leaves the computer:
/// <list type="bullet">
/// <item>Notifications with buttons (org.freedesktop.Notifications): "Clip saved" with Open, Trim and Show in folder.
/// The desktop-entry hint ties them to Savefile's menu entry, so Plasma shows Savefile's name and icon and lists them
/// under Savefile in its notification settings.</item>
/// <item>Show in folder (org.freedesktop.FileManager1.ShowItems): Dolphin opens with the clip selected; without a file
/// manager on the bus, xdg-open opens the folder.</item>
/// </list>
/// In Steam Game Mode (gamescope) there's usually no notification server: <see cref="NotifyAsync"/> then answers false
/// and the in-app message is all there is, as before.
/// </summary>
public static class LinuxDesktop
{
    /// <summary>Savefile's desktop file id (packaging/linux/savefile.desktop), without ".desktop".</summary>
    public const string DesktopId = "savefile";

    public const string ActionOpen = "open";
    public const string ActionTrim = "trim";
    public const string ActionFolder = "folder";
    public const string ActionLightcone = "lightcone";
    public const string ActionShow = "show";
    /// <summary>A click on the notification itself.</summary>
    public const string ActionDefault = "default";

    private const string NotifyBus = "org.freedesktop.Notifications";
    private const string NotifyPath = "/org/freedesktop/Notifications";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Connection? _connection;
    private static IDisposable? _invoked;
    private static bool _noBus;
    private static readonly Dictionary<uint, string?> Shown = new();
    private static readonly Dictionary<uint, string> Tokens = new();
    private static IDisposable? _tokens;

    /// <summary>
    /// Raised on a D-Bus thread when a button on one of Savefile's notifications is pressed: the action
    /// (<see cref="ActionOpen"/>, …), the file the notification was about (null for <see cref="ActionShow"/>),
    /// </summary>
    /// and the desktop's activation token when it sent one (Plasma does, so the next window may come to the front).
    public static event Action<string, string?, string?>? ActionInvoked;

    /// <summary>For diagnostics: "not used yet", "ok", or why notifications don't work here.</summary>
    public static string Status { get; private set; } = "not used yet";

    /// <summary>One button on a notification: the key that comes back, and its label.</summary>
    public readonly record struct Button(string Key, string Label);

    /// <summary>
    /// Shows a notification. <paramref name="file"/> is what the buttons act on. Answers false when there's no
    /// notification server (gamescope) or no session bus, so the caller can do something else.
    /// </summary>
    public static async Task<bool> NotifyAsync(string title, string body, string? file, IReadOnlyList<Button> buttons, bool error = false)
    {
        if (!OperatingSystem.IsLinux() || _noBus) return false;
        try
        {
            var conn = await ConnectAsync();
            if (conn is null) return false;
            var id = await conn.CallMethodAsync(NotifyMessage(conn, title, body, buttons, error), (m, _) => m.GetBodyReader().ReadUInt32()).WaitAsync(TimeSpan.FromSeconds(3));
            lock (Shown)
            {
                // Kept after the notification closes: Plasma's history can still press its buttons. Only the oldest go.
                if (Shown.Count >= 64) Shown.Remove(Shown.Keys.Min());
                Shown[id] = file;
            }
            Status = "ok";
            return true;
        }
        catch (Exception ex)
        {
            // gamescope / no notification daemon: org.freedesktop.DBus.Error.ServiceUnknown, or no answer.
            var why = ex is DBusException d ? d.ErrorName : ex.GetType().Name + ": " + ex.Message;
            if (Status != "unavailable: " + why) Log.Info($"Desktop notifications unavailable: {why}");
            Status = "unavailable: " + why;
            return false;
        }
    }

    /// <summary>
    /// Shows <paramref name="path"/> selected in the file manager (Dolphin, Nautilus and others implement
    /// org.freedesktop.FileManager1); otherwise xdg-open opens its folder.
    /// </summary>
    public static async Task ShowInFolderAsync(string path, string? activationToken = null)
    {
        try
        {
            if (await ConnectAsync() is { } conn)
            {
                await conn.CallMethodAsync(ShowItemsMessage(conn, path, activationToken)).WaitAsync(TimeSpan.FromSeconds(3));
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Info($"FileManager1.ShowItems unavailable ({(ex is DBusException d ? d.ErrorName : ex.Message)}); opening the folder instead");
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open")
            {
                ArgumentList = { Path.GetDirectoryName(path) ?? path },
                UseShellExecute = false,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn($"Show in folder failed: {ex.Message}");
        }
    }

    private static MessageBuffer NotifyMessage(Connection conn, string title, string body, IReadOnlyList<Button> buttons, bool error)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(NotifyBus, NotifyPath, NotifyBus, "Notify", "susssasa{sv}i");
        w.WriteString("Savefile");
        w.WriteUInt32(0);
        w.WriteString(AppIcon());
        w.WriteString(title);
        w.WriteString(body);
        var actions = w.WriteArrayStart(DBusType.String);
        foreach (var b in buttons)
        {
            w.WriteString(b.Key);
            w.WriteString(b.Label);
        }
        w.WriteArrayEnd(actions);
        var hints = new Dictionary<string, VariantValue>
        {
            ["desktop-entry"] = VariantValue.String(DesktopId),
            ["urgency"] = VariantValue.Byte(1), // normal, even for errors: critical ones stick over the game
            ["category"] = VariantValue.String(error ? "device.error" : "transfer.complete"),
        };
        w.WriteDictionary(hints);
        w.WriteInt32(-1); // the desktop decides how long it stays
        return w.CreateMessage();
    }

    private static MessageBuffer ShowItemsMessage(Connection conn, string path, string? activationToken)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader("org.freedesktop.FileManager1", "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1", "ShowItems", "ass");
        var uris = w.WriteArrayStart(DBusType.String);
        w.WriteString(new Uri(path).AbsoluteUri);
        w.WriteArrayEnd(uris);
        w.WriteString(activationToken ?? ""); // lets Wayland bring the file manager to the front
        return w.CreateMessage();
    }

    /// <summary>
    /// The icon: Savefile's themed icon name when it's installed (a distribution package or the tarball's share/
    /// folder copied in place), otherwise the PNG that ships next to the program.
    /// </summary>
    internal static string AppIcon()
    {
        var home = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } h
            ? h : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        var dirs = new[] { home }.Concat((Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share")
            .Split(':', StringSplitOptions.RemoveEmptyEntries));
        foreach (var dir in dirs)
            if (File.Exists(Path.Combine(dir, "icons", "hicolor", "scalable", "apps", DesktopId + ".svg"))) return DesktopId;
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "share", "icons", "hicolor", "scalable", "apps", DesktopId + ".svg"),
                                          Path.Combine(AppContext.BaseDirectory, "cnema.png") })
            if (File.Exists(candidate)) return candidate;
        return DesktopId;
    }

    /// <summary>The shared session-bus connection, with the button signal hooked up. Null without a session bus.</summary>
    private static async Task<Connection?> ConnectAsync()
    {
        if (_connection is { } ready) return ready;
        // Off the window's thread: the library remembers the caller's SynchronizationContext and would later report
        // to it, and at quit (with the window's dispatcher gone) that crashed the app.
        return await Task.Run(ConnectCoreAsync);
    }

    private static async Task<Connection?> ConnectCoreAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_connection is { } again) return again;
            if (Address.Session is not { Length: > 0 } address)
            {
                _noBus = true;
                Status = "unavailable: no session bus";
                return null;
            }
            var conn = new Connection(address);
            await conn.ConnectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            _invoked = await conn.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Interface = NotifyBus, Member = "ActionInvoked", Path = NotifyPath },
                (m, _) =>
                {
                    var r = m.GetBodyReader();
                    return (Id: r.ReadUInt32(), Key: r.ReadString());
                },
                (ex, v, _, _) =>
                {
                    if (ex is not null) return;
                    string? file;
                    lock (Shown)
                        if (!Shown.TryGetValue(v.Id, out file)) return; // another app's notification
                    string? token;
                    lock (Tokens) Tokens.Remove(v.Id, out token);
                    try { ActionInvoked?.Invoke(v.Key, file, token); }
                    catch (Exception e) { Log.Error("Notification button", e); }
                },
                ObserverFlags.None, null, null, false);
            // xdg-activation: sent just before ActionInvoked (notification spec 1.2, Plasma 6).
            _tokens = await conn.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Interface = NotifyBus, Member = "ActivationToken", Path = NotifyPath },
                (m, _) =>
                {
                    var r = m.GetBodyReader();
                    return (Id: r.ReadUInt32(), Token: r.ReadString());
                },
                (ex, v, _, _) =>
                {
                    if (ex is not null) return;
                    lock (Tokens)
                    {
                        if (Tokens.Count > 16) Tokens.Clear();
                        Tokens[v.Id] = v.Token;
                    }
                },
                ObserverFlags.None, null, null, false);
            _connection = conn;
            return conn;
        }
        catch (Exception ex)
        {
            Status = "unavailable: " + ex.Message;
            Log.Info($"Session bus: {ex.Message}");
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void Close()
    {
        try
        {
            _invoked?.Dispose();
            _tokens?.Dispose();
            _connection?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Info($"Session bus close: {ex.Message}");
        }
        _connection = null;
    }
}

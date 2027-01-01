using Tmds.DBus.Protocol;

namespace Cnema.Services;

/// <summary>
/// Global shortcuts on Wayland through the desktop portal (org.freedesktop.portal.GlobalShortcuts): apps can't grab
/// keys there, so Savefile asks the desktop to bind them and is told when one is pressed. KDE Plasma 6 supports it
/// (it asks the user to confirm once); where it's missing, Settings shows the commands to bind by hand instead
/// (savefile --save-clip and friends, see <see cref="SingleInstance"/>). Session D-Bus only, nothing leaves the computer.
/// </summary>
public static class GlobalShortcutsPortal
{
    public const string AppId = "dev.theroben.Savefile";
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string DesktopPath = "/org/freedesktop/portal/desktop";
    private const string Iface = "org.freedesktop.portal.GlobalShortcuts";

    public const string SaveClip = "save-clip";
    public const string Bookmark = "bookmark";
    public const string ToggleSession = "toggle-session";
    public const string ToggleClipping = "toggle-clipping";
    public const string Screenshot = "screenshot";

    private static Connection? _connection;
    private static string? _session;
    private static IDisposable? _activated;
    private static Task? _binding;

    /// <summary>True once the desktop accepted the shortcuts.</summary>
    public static bool Bound { get; private set; }
    /// <summary>For diagnostics: "bound", "unavailable: …", "not tried".</summary>
    public static string Status { get; private set; } = "not tried";

    /// <summary>Raised (on a D-Bus thread) with the shortcut id when the desktop reports a press.</summary>
    public static event Action<string>? Activated;

    /// <summary>
    /// The xdg shortcut trigger for a Savefile hotkey ("CTRL+ALT+s", "SHIFT+F9"): modifiers in capitals, the key
    /// as its xkb keysym name. Only a suggestion; the desktop has the final say.
    /// </summary>
    public static string Trigger(bool ctrl, bool alt, bool shift, bool meta, string key)
    {
        var parts = new List<string>();
        if (ctrl) parts.Add("CTRL");
        if (alt) parts.Add("ALT");
        if (shift) parts.Add("SHIFT");
        if (meta) parts.Add("LOGO");
        key = key.Trim();
        parts.Add(key.Length == 1 ? key.ToLowerInvariant() : key.ToUpperInvariant());
        return string.Join("+", parts);
    }

    /// <summary>Binds the shortcuts once per run; later calls return the first attempt.</summary>
    public static Task BindOnceAsync(string saveClipTrigger, string screenshotTrigger) =>
        _binding ??= Task.Run(() => BindAsync(saveClipTrigger, screenshotTrigger));

    private static async Task BindAsync(string saveClipTrigger, string screenshotTrigger)
    {
        try
        {
            if (!OperatingSystem.IsLinux() || Address.Session is not { Length: > 0 } address)
            {
                Status = "unavailable: no session bus";
                return;
            }
            var conn = new Connection(address);
            await conn.ConnectAsync();
            _connection = conn;
            await RegisterAppAsync(conn);

            var token = "savefile" + Random.Shared.Next(100000, 999999);
            var (code, results) = await RequestAsync(conn, token, TimeSpan.FromSeconds(20), () =>
            {
                using var w = conn.GetMessageWriter();
                w.WriteMethodCallHeader(Bus, DesktopPath, Iface, "CreateSession", "a{sv}");
                w.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["handle_token"] = VariantValue.String(token),
                    ["session_handle_token"] = VariantValue.String(token + "s"),
                });
                return w.CreateMessage();
            });
            if (code != 0 || !results.TryGetValue("session_handle", out var handle))
            {
                Status = $"unavailable: CreateSession answered {code}";
                return;
            }
            _session = handle.GetString();

            _activated = await conn.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Interface = Iface, Member = "Activated", Path = DesktopPath },
                (m, _) =>
                {
                    var r = m.GetBodyReader();
                    var session = r.ReadObjectPathAsString();
                    return (session, Id: r.ReadString());
                },
                (ex, v, _, _) =>
                {
                    if (ex is null && v.session == _session) Activated?.Invoke(v.Id);
                },
                ObserverFlags.None, null, null, false);

            var bindToken = token + "b";
            (code, _) = await RequestAsync(conn, bindToken, TimeSpan.FromMinutes(3), () =>
            {
                using var w = conn.GetMessageWriter();
                w.WriteMethodCallHeader(Bus, DesktopPath, Iface, "BindShortcuts", "oa(sa{sv})sa{sv}");
                w.WriteObjectPath(_session);
                var list = w.WriteArrayStart(DBusType.Struct);
                foreach (var (id, description, trigger) in new[]
                         {
                             (SaveClip, T("Save a clip (or a bookmark during a session)"), saveClipTrigger),
                             (Screenshot, T("Take a screenshot"), screenshotTrigger),
                             (Bookmark, T("Add a bookmark to the session"), ""),
                             (ToggleSession, T("Start or stop a session recording"), ""),
                             (ToggleClipping, T("Switch clipping on or off"), ""),
                         })
                {
                    w.WriteStructureStart();
                    w.WriteString(id);
                    var props = new Dictionary<string, VariantValue> { ["description"] = VariantValue.String(description) };
                    if (trigger.Length > 0) props["preferred_trigger"] = VariantValue.String(trigger);
                    w.WriteDictionary(props);
                }
                w.WriteArrayEnd(list);
                w.WriteString(""); // no parent window: Savefile may be in the tray
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = VariantValue.String(bindToken) });
                return w.CreateMessage();
            });
            Bound = code == 0;
            Status = Bound ? "bound" : $"unavailable: BindShortcuts answered {code}";
            Log.Info($"Global shortcuts portal: {Status}");
        }
        catch (Exception ex)
        {
            // No portal, or one without GlobalShortcuts (GNOME before 48, gamescope): the commands still work.
            Status = "unavailable: " + (ex is DBusException d ? d.ErrorName : ex.Message);
            Log.Info($"Global shortcuts portal: {Status}");
        }
    }

    /// <summary>
    /// Tells the portal which app this is (xdg-desktop-portal 1.19+, for apps that aren't sandboxed), so the desktop
    /// shows the shortcuts under Savefile. Older portals don't have it, which is fine.
    /// </summary>
    private static async Task RegisterAppAsync(Connection conn)
    {
        try { await conn.CallMethodAsync(RegisterMessage(conn)); }
        catch { /* not supported here */ }
    }

    private static MessageBuffer RegisterMessage(Connection conn)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(Bus, DesktopPath, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}");
        w.WriteString(AppId);
        w.WriteDictionary(new Dictionary<string, VariantValue>());
        return w.CreateMessage();
    }

    /// <summary>A portal request: subscribe to its Response first, then call, then wait for the answer.</summary>
    private static async Task<(uint Code, Dictionary<string, VariantValue> Results)> RequestAsync(
        Connection conn, string token, TimeSpan limit, Func<MessageBuffer> call)
    {
        var sender = (conn.UniqueName ?? "").TrimStart(':').Replace('.', '_');
        var path = $"{DesktopPath}/request/{sender}/{token}";
        var answer = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = await conn.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.portal.Request", Member = "Response", Path = path },
            (m, _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue());
            },
            (ex, v, _, _) =>
            {
                if (ex is not null) answer.TrySetException(ex);
                else answer.TrySetResult(v);
            },
            ObserverFlags.None, null, null, false);
        await conn.CallMethodAsync(call());
        return await answer.Task.WaitAsync(limit);
    }

    public static void Close()
    {
        _activated?.Dispose();
        _connection?.Dispose();
        _connection = null;
    }
}

using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Pocket.Core;

/// <summary>What a second launch hands the running app: items to play and how.</summary>
/// <param name="Activation">The launcher's XDG_ACTIVATION_TOKEN / DESKTOP_STARTUP_ID, if any (lets Wayland raise the window).</param>
public sealed record InstanceMessage(List<string> Items, bool Enqueue = false, string? Activation = null);

/// <summary>
/// One running SavefilePocket per user: the app listens on a Unix socket in its runtime folder
/// ($XDG_RUNTIME_DIR/savefile-pocket/savefile-pocket.sock), and a later `savefile-pocket file.mkv` sends its items
/// there and exits instead of starting a second app. One JSON line in, "ok" back. Linux and macOS
/// only (Windows behaves as before). No service: the socket exists only while the app runs.
/// </summary>
public sealed class AppInstance : IDisposable
{
    public const string SocketName = "savefile-pocket.sock";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Socket _listener;
    private readonly string _path;
    private readonly Action<InstanceMessage> _onMessage;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;

    /// <summary>Windows 10 and later have Unix sockets too.</summary>
    public static bool Supported => Socket.OSSupportsUnixDomainSockets;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    public static string SocketPath(AppPaths paths) => Path.Combine(paths.Runtime, SocketName);

    private AppInstance(Socket listener, string path, Action<InstanceMessage> onMessage)
    {
        _listener = listener;
        _path = path;
        _onMessage = onMessage;
        _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "savefile-pocket-instance" };
        _thread.Start();
    }

    /// <summary>
    /// Sends <paramref name="message"/> to a running app. True when one took it; false when none is
    /// running (no socket, or a stale one nobody listens on).
    /// </summary>
    public static bool TryForward(string socketPath, InstanceMessage message, TimeSpan? timeout = null)
    {
        if (!Supported || !File.Exists(socketPath))
        {
            return false;
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                AllowSetForegroundWindow(-1);  // only the program just started may hand the foreground on
            }
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(socketPath));
            var wait = (int)(timeout ?? TimeSpan.FromSeconds(5)).TotalMilliseconds;
            s.SendTimeout = wait;
            s.ReceiveTimeout = wait;
            s.Send(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, Json) + "\n"));
            var buf = new byte[16];
            var n = s.Receive(buf);
            return Encoding.ASCII.GetString(buf, 0, n).StartsWith("ok", StringComparison.Ordinal);
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts listening (removing a stale socket left by a crash). Null when another live app owns
    /// the socket, or sockets can't be used here. <paramref name="onMessage"/> runs on a background thread.
    /// </summary>
    public static AppInstance? Listen(string socketPath, Action<InstanceMessage> onMessage)
    {
        if (!Supported)
        {
            return null;
        }
        var dir = Path.GetDirectoryName(socketPath)!;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(dir);  // in the user's own AppData, which other users can't open
            }
            else if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            if (File.Exists(socketPath))
            {
                if (Alive(socketPath))
                {
                    return null;
                }
                File.Delete(socketPath);
            }
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                s.Bind(new UnixDomainSocketEndPoint(socketPath));
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                s.Listen(8);
            }
            catch
            {
                s.Dispose();
                throw;
            }
            return new AppInstance(s, socketPath, onMessage);
        }
        catch (Exception e) when (e is SocketException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Alive(string socketPath)
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(socketPath));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private void AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket client;
            try
            {
                // Poll, never block in accept(): on macOS closing a socket doesn't wake a thread
                // blocked in accept(), so Dispose would hang waiting for it.
                if (!_listener.Poll(200_000, SelectMode.SelectRead))
                {
                    continue;
                }
                client = _listener.Accept();
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                return;
            }
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    var line = ReadLine(client, 1 << 20);
                    var msg = line == null ? null : JsonSerializer.Deserialize<InstanceMessage>(line, Json);
                    client.Send(Encoding.ASCII.GetBytes(msg != null ? "ok\n" : "bad\n"));
                    if (msg != null)
                    {
                        _onMessage(msg with { Items = msg.Items ?? [] });
                    }
                }
                catch (Exception e) when (e is SocketException or JsonException or IOException)
                {
                }
            }
        }
    }

    private static string? ReadLine(Socket s, int max)
    {
        var buf = new List<byte>();
        var one = new byte[4096];
        while (buf.Count < max)
        {
            var n = s.Receive(one);
            if (n == 0)
            {
                break;
            }
            var nl = Array.IndexOf(one, (byte)'\n', 0, n);
            buf.AddRange(one.Take(nl >= 0 ? nl : n));
            if (nl >= 0)
            {
                break;
            }
        }
        return buf.Count > 0 ? Encoding.UTF8.GetString(buf.ToArray()) : null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
        _listener.Dispose();
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
    }
}

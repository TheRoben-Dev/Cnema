using System.IO.Pipes;

namespace Cnema.Services;

/// <summary>What another launch asks the running copy to do (one byte over the pipe).</summary>
/// <remarks>
/// Linux only, two-way: <see cref="Status"/> is answered with a length-prefixed UTF-8 JSON reply; <see cref="Open"/>
/// and <see cref="Edit"/> are followed by a length-prefixed UTF-8 path.
/// </remarks>
public enum RemoteAction : byte { Show = 1, SaveClip = 2, Bookmark = 3, ToggleSession = 4, ToggleClipping = 5, Status = 6, Open = 7, Edit = 8, Screenshot = 9 }

/// <summary>
/// Cnema keeps running in the tray, so opening it again must bring back the running copy instead
/// of starting a second one (which would also fight over the capture). Named pipes work the same
/// on all three platforms.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static string PipeName => "cnema-" + Environment.UserName;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _name;

    /// <param name="pipeForTests">Tests listen on their own pipe, so a Savefile running on the same machine isn't disturbed.</param>
    public SingleInstance(string? pipeForTests = null) => _name = pipeForTests ?? PipeName;

    /// <summary>Raised on a background thread when another launch asked this one to show itself.</summary>
    public event Action? ShowRequested;
    /// <summary>
    /// Raised on a background thread for "savefile --save-clip" and friends: on Wayland these commands are what the
    /// desktop's own keyboard shortcuts run, since apps can't grab keys there. Works with the app in the tray.
    /// </summary>
    public event Action<RemoteAction>? ActionRequested;
    /// <summary>Raised on a background thread for "savefile &lt;path&gt;" (false) and "savefile --edit &lt;path&gt;" (true).</summary>
    public event Action<string, bool>? OpenRequested;
    /// <summary>Answers "savefile status --json"; called on the pipe's thread, so it must not wait for the window.</summary>
    public Func<string>? StatusProvider { get; set; }

    /// <summary>The new two-way messages are Linux only; elsewhere the pipe stays exactly as it was.</summary>
    private static bool TwoWay => OperatingSystem.IsLinux();
    private const int MaxPayload = 64 * 1024;

    /// <summary>The command-line switches that are forwarded to the running copy.</summary>
    public static readonly IReadOnlyDictionary<string, RemoteAction> CommandLine = new Dictionary<string, RemoteAction>
    {
        ["--save-clip"] = RemoteAction.SaveClip,
        ["--bookmark"] = RemoteAction.Bookmark,
        ["--toggle-session"] = RemoteAction.ToggleSession,
        ["--toggle-clipping"] = RemoteAction.ToggleClipping,
        ["--screenshot"] = RemoteAction.Screenshot,
    };

    /// <summary>The action asked for on the command line, if any.</summary>
    public static RemoteAction? ParseAction(IEnumerable<string> args)
    {
        foreach (var a in args)
            if (CommandLine.TryGetValue(a.Trim().ToLowerInvariant(), out var action)) return action;
        return null;
    }

    /// <summary>Hands <paramref name="action"/> to the running copy. False when no copy is running.</summary>
    public static bool Send(RemoteAction action) => TrySignal(action);

    /// <summary>
    /// The running copy's status as JSON, or null when no copy is running. Never waits more than about a second:
    /// 250 ms to find the copy, then <paramref name="answerWithin"/> for its answer. A copy too old to answer
    /// (it reads the request and hangs up) gives <c>{"running":true}</c>.
    /// </summary>
    public static string? QueryStatus(TimeSpan answerWithin, string? pipeForTests = null)
    {
        NamedPipeClientStream client;
        try
        {
            client = new NamedPipeClientStream(".", pipeForTests ?? PipeName, PipeDirection.InOut);
            client.Connect(250);
        }
        catch
        {
            return null;
        }
        using (client)
        {
            try
            {
                using var cts = new CancellationTokenSource(answerWithin);
                client.WriteByte((byte)RemoteAction.Status);
                client.Flush();
                var reply = ReadPayloadAsync(client, cts.Token).GetAwaiter().GetResult();
                return reply ?? "{\"running\":true}";
            }
            catch
            {
                return "{\"running\":true}";
            }
        }
    }

    /// <summary>Asks the running copy to play (or edit) <paramref name="path"/>. False when no copy is running.</summary>
    public static bool SendOpen(string path, bool edit, string? pipeForTests = null)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeForTests ?? PipeName, PipeDirection.InOut);
            client.Connect(250);
            client.WriteByte((byte)(edit ? RemoteAction.Edit : RemoteAction.Open));
            WritePayload(client, path);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WritePayload(Stream s, string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        s.Write(BitConverter.GetBytes(bytes.Length)); // little-endian on every platform .NET runs Savefile on
        s.Write(bytes);
    }

    /// <summary>A length-prefixed UTF-8 string, or null when the other side hung up first.</summary>
    private static async Task<string?> ReadPayloadAsync(Stream s, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await ReadExactlyAsync(s, head, ct)) return null;
        var length = BitConverter.ToInt32(head);
        if (length < 0 || length > MaxPayload) return null;
        var body = new byte[length];
        if (!await ReadExactlyAsync(s, body, ct)) return null;
        return System.Text.Encoding.UTF8.GetString(body);
    }

    private static async Task<bool> ReadExactlyAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    private static Mutex? _mutex;

    /// <summary>True if an already-running Cnema was found and told to show its window.</summary>
    public static bool SignalExisting()
    {
        if (TrySignal()) return true;
        if (!OperatingSystem.IsWindows()) return false;
        // The pipe can miss a running copy (between two connections, or its listener broke), and on Windows
        // that left two copies running side by side (an installed one next to an older unzipped one), both
        // fighting over the capture. The mutex can't miss: it lives exactly as long as the copy holding it.
        try
        {
            _mutex = new Mutex(true, "cnema-" + Environment.UserName, out var created);
            if (created) return false;
            // An update relaunch can start before the old copy has quite quit: give it a moment.
            try { if (_mutex.WaitOne(TimeSpan.FromSeconds(10))) return false; }
            catch (AbandonedMutexException) { return false; } // the old copy died: it's ours now
            Log.Info("Another Savefile copy is already running; asked it to show itself");
            TrySignal();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Single-instance check failed: {ex.Message}");
            return false;
        }
    }

    private static bool TrySignal(RemoteAction action = RemoteAction.Show)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(250);
            client.WriteByte((byte)action);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private NamedPipeServerStream NewServer() => new(_name, TwoWay ? PipeDirection.InOut : PipeDirection.In,
        OperatingSystem.IsWindows() ? 1 : 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public void Listen() => _ = Task.Run(async () =>
    {
        // On macOS and Linux the pipe is a socket that closes with its last server, and a launch that connected while
        // the message before it was being handled went down with it: sent, never heard. This one never takes a
        // connection; it keeps the socket open from one message to the next. (Windows pipes don't queue like that.)
        NamedPipeServerStream? keepOpen = null;
        try { if (!OperatingSystem.IsWindows()) keepOpen = NewServer(); }
        catch (Exception ex) { Log.Warn($"Keeping the pipe open: {ex.Message}"); }
        using var _ = keepOpen;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = NewServer();
                await server.WaitForConnectionAsync(_cts.Token);
                var b = server.ReadByte();
                if (b == (int)RemoteAction.Show) ShowRequested?.Invoke();
                else if (b is >= 2 and <= 5 or (int)RemoteAction.Screenshot) ActionRequested?.Invoke((RemoteAction)b);
                else if (TwoWay && b == (int)RemoteAction.Status)
                {
                    string json;
                    try { json = StatusProvider?.Invoke() ?? "{\"running\":true}"; }
                    catch (Exception ex) { Log.Warn($"Status for the desktop: {ex.Message}"); json = "{\"running\":true}"; }
                    WritePayload(server, json);
                    server.Flush();
                }
                else if (TwoWay && b is (int)RemoteAction.Open or (int)RemoteAction.Edit)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(2));
                    if (await ReadPayloadAsync(server, limit.Token) is { Length: > 0 } path)
                        OpenRequested?.Invoke(path, b == (int)RemoteAction.Edit);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                await Task.Delay(1000);
            }
        }
    });

    public void Dispose() => _cts.Cancel();
}

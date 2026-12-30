using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Pocket.Core;

/// <summary>One line of JSON to the clipping service's socket; it answers with one <see cref="ServiceStatus"/> line.</summary>
public sealed class ServiceRequest
{
    /// <summary>"status", "clip", "screenshot", "reload" or "quit".</summary>
    public string Cmd { get; set; } = "status";
}

public sealed class ServiceStatus
{
    /// <summary>"off", "starting", "recording", "setup" (needs the one-time permission), "missing" (no recorder) or "error".</summary>
    public string State { get; set; } = "off";
    public string Error { get; set; } = "";
    /// <summary>The recorder's own last lines, for the log page.</summary>
    public string Detail { get; set; } = "";
    public string Version { get; set; } = "";
    public string Recorder { get; set; } = "";
    public string Game { get; set; } = "";
    public string LastFile { get; set; } = "";
    /// <summary>What the request did: "saved", "failed", or "" for a plain status.</summary>
    public string Result { get; set; } = "";
    public int Pads { get; set; }
    public int Keyboards { get; set; }
    /// <summary>Keyboards exist but none could be opened (keyboard binds need the one-time permission).</summary>
    public bool KeyboardsBlocked { get; set; }
    public int ClipsSaved { get; set; }
    public int Pid { get; set; }
    /// <summary>Windows: shortcuts that another program already has.</summary>
    public List<string> RefusedKeys { get; set; } = [];
}

public static class ServiceClient
{
    /// <summary>Asks the running service; null when it isn't running (or didn't answer in time).</summary>
    public static ServiceStatus? Send(AppPaths paths, string cmd, int timeoutMs = 4000)
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { SendTimeout = 1000, ReceiveTimeout = timeoutMs };
            s.Connect(new UnixDomainSocketEndPoint(paths.ServiceSocket));
            var line = JsonSerializer.Serialize(new ServiceRequest { Cmd = cmd }, PocketJson.Default.ServiceRequest).ReplaceLineEndings("") + "\n";
            s.Send(Encoding.UTF8.GetBytes(line));
            var buf = new byte[16384];
            var sb = new StringBuilder();
            while (!sb.ToString().Contains('\n'))
            {
                var n = s.Receive(buf);
                if (n <= 0)
                {
                    break;
                }
                sb.Append(Encoding.UTF8.GetString(buf, 0, n));
            }
            return sb.Length == 0 ? null : JsonSerializer.Deserialize(sb.ToString(), PocketJson.Default.ServiceStatus);
        }
        catch (Exception e) when (e is SocketException or IOException or JsonException)
        {
            return null;
        }
    }
}

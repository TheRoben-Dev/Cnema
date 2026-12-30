using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pocket.Core.Share;

// The open LocalSend protocol (v2, https://github.com/localsend/protocol), the sending half only:
// find devices on the local network that run LocalSend, and hand them files. Nothing leaves the
// network, no account, no server. Savefile Pocket never receives files and keeps no port open
// except while its "Send to a device" page is on screen.

/// <summary>A device on the local network that runs LocalSend.</summary>
public sealed record LocalSendDevice(string Alias, string Address, int Port, bool Https, string Fingerprint, string DeviceType, string DeviceModel)
{
    public string BaseUrl => $"{(Https ? "https" : "http")}://{Address}:{Port}";
}

/// <summary>The device information LocalSend members exchange (announcement, register, prepare-upload).</summary>
public sealed class LocalSendInfo
{
    [JsonPropertyName("alias")] public string Alias { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "2.0";
    [JsonPropertyName("deviceModel")] public string? DeviceModel { get; set; }
    [JsonPropertyName("deviceType")] public string? DeviceType { get; set; }
    [JsonPropertyName("fingerprint")] public string Fingerprint { get; set; } = "";
    [JsonPropertyName("port")] public int Port { get; set; }
    [JsonPropertyName("protocol")] public string? Protocol { get; set; }
    [JsonPropertyName("download")] public bool Download { get; set; }
    [JsonPropertyName("announce")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Announce { get; set; }
}

public sealed class LocalSendFile
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("fileName")] public string FileName { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("fileType")] public string FileType { get; set; } = "";
    [JsonPropertyName("metadata")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public LocalSendFileDates? Metadata { get; set; }
}

public sealed class LocalSendFileDates
{
    [JsonPropertyName("modified")] public string? Modified { get; set; }
}

public sealed class LocalSendPrepare
{
    [JsonPropertyName("info")] public LocalSendInfo Info { get; set; } = new();
    [JsonPropertyName("files")] public Dictionary<string, LocalSendFile> Files { get; set; } = new();
}

public sealed class LocalSendSession
{
    [JsonPropertyName("sessionId")] public string SessionId { get; set; } = "";
    [JsonPropertyName("files")] public Dictionary<string, string> Files { get; set; } = new();
}

/// <summary>Why a transfer didn't happen, in words for the user.</summary>
public sealed class LocalSendException : IOException
{
    public LocalSendException(string message, bool pinNeeded = false) : base(message) => PinNeeded = pinNeeded;

    /// <summary>The other device wants its PIN (ask for it and send again).</summary>
    public bool PinNeeded { get; }
}

/// <summary>
/// Finds LocalSend devices while it is alive: announces itself on the multicast group, and collects
/// the answers (devices answer over HTTP to a small listener here, or over multicast).
/// </summary>
public sealed class LocalSendDiscovery : IDisposable
{
    public const int DefaultPort = 53317;
    public static readonly IPAddress Group = IPAddress.Parse("224.0.0.167");

    private readonly int _port;
    private readonly Dictionary<string, LocalSendDevice> _devices = new();
    private readonly CancellationTokenSource _stop = new();
    private UdpClient? _udp;
    private TcpListener? _tcp;

    public LocalSendDiscovery(string alias, int port = DefaultPort)
    {
        _port = port;
        Info = new LocalSendInfo
        {
            Alias = alias,
            DeviceModel = "Savefile Pocket",
            DeviceType = "desktop",
            Fingerprint = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
            Protocol = "http",
        };
    }

    /// <summary>Who we say we are.</summary>
    public LocalSendInfo Info { get; }

    /// <summary>Raised (on a worker thread) when a device appears.</summary>
    public event Action? Changed;

    /// <summary>Why multicast couldn't be used, or null. Devices can still answer nothing then.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyList<LocalSendDevice> Devices
    {
        get
        {
            lock (_devices)
            {
                return _devices.Values.OrderBy(d => d.Alias, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }
    }

    /// <summary>"Savefile Pocket (steamdeck)".</summary>
    public static string DefaultAlias()
    {
        var host = "";
        try
        {
            host = Dns.GetHostName();
        }
        catch (SocketException)
        {
        }
        return host.Length > 0 && host != "localhost" ? $"Savefile Pocket ({host})" : "Savefile Pocket";
    }

    public void Start()
    {
        try
        {
            _tcp = new TcpListener(IPAddress.Any, 0);
            _tcp.Start();
            Info.Port = ((IPEndPoint)_tcp.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }
        catch (SocketException e)
        {
            AppLog.Warn("localsend: no listener: " + e.Message);
            _tcp = null;
        }
        try
        {
            _udp = new UdpClient(AddressFamily.InterNetwork);
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
            var joined = 0;
            foreach (var local in LocalAddresses())
            {
                try
                {
                    _udp.JoinMulticastGroup(Group, local);
                    joined++;
                }
                catch (SocketException)
                {
                }
            }
            if (joined == 0)
            {
                _udp.JoinMulticastGroup(Group);
            }
            _ = Task.Run(ReceiveLoop);
        }
        catch (SocketException e)
        {
            Problem = e.Message;
            AppLog.Warn("localsend: multicast: " + e.Message);
            _udp?.Dispose();
            _udp = null;
        }
        AddKnown();
        Announce();
    }

    /// <summary>
    /// SAVEFILE_POCKET_LOCALSEND_PEER=address:port[,address:port] lists devices to offer without looking for
    /// them (plain HTTP): for tests, and for networks that block devices from finding each other.
    /// </summary>
    private void AddKnown()
    {
        foreach (var peer in (Environment.GetEnvironmentVariable("SAVEFILE_POCKET_LOCALSEND_PEER") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = peer.LastIndexOf(':');
            if (at > 0 && int.TryParse(peer[(at + 1)..], out var port) && IPAddress.TryParse(peer[..at], out var address))
            {
                Add(new LocalSendInfo { Alias = peer, Fingerprint = "peer-" + peer, Port = port, Protocol = "http", DeviceType = "desktop" }, address);
            }
        }
    }

    /// <summary>Asks everyone on the network to say hello again.</summary>
    public void Announce()
    {
        if (_udp == null)
        {
            return;
        }
        Info.Announce = true;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Info, PocketJson.Default.LocalSendInfo);
        Info.Announce = null;
        var to = new IPEndPoint(Group, _port);
        var sent = 0;
        foreach (var local in LocalAddresses())
        {
            try
            {
                _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                _udp.Send(bytes, bytes.Length, to);
                sent++;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
            }
        }
        if (sent == 0)
        {
            try
            {
                _udp.Send(bytes, bytes.Length, to);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                Problem = e.Message;
            }
        }
    }

    /// <summary>
    /// The protocol's fallback for networks (and firewalls on this device) that swallow multicast or the
    /// answers to it: say hello to every address of the local /24 on LocalSend's port. Only outgoing connections.
    /// </summary>
    public Task ScanAsync(int port = DefaultPort)
    {
        var targets = new HashSet<IPAddress>();
        foreach (var local in LocalAddresses())
        {
            var b = local.GetAddressBytes();
            if (b[0] == 169 && b[1] == 254)
            {
                continue;
            }
            for (var host = 1; host < 255; host++)
            {
                if (host != b[3])
                {
                    targets.Add(new IPAddress([b[0], b[1], b[2], (byte)host]));
                }
            }
        }
        var gate = new SemaphoreSlim(48);
        var body = JsonSerializer.SerializeToUtf8Bytes(Info, PocketJson.Default.LocalSendInfo);
        return Task.WhenAll(targets.Take(1024).Select(async address =>
        {
            try
            {
                await gate.WaitAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                // Is anything listening at all? Most addresses answer nothing, so this is the cheap test.
                using (var probe = new TcpClient(AddressFamily.InterNetwork))
                {
                    using var t = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    t.CancelAfter(900);
                    await probe.ConnectAsync(address, port, t.Token);
                }
                foreach (var scheme in new[] { "https", "http" })
                {
                    try
                    {
                        using var http = LocalSendSender.Client();
                        using var t = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                        t.CancelAfter(3000);
                        using var content = new ByteArrayContent(body);
                        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                        using var r = await http.PostAsync($"{scheme}://{address}:{port}/api/localsend/v2/register", content, t.Token);
                        if (!r.IsSuccessStatusCode)
                        {
                            continue;
                        }
                        var info = Parse(await r.Content.ReadAsByteArrayAsync(t.Token));
                        if (info != null)
                        {
                            info.Port = port;
                            info.Protocol = scheme;
                            Add(info, address);
                            return;
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
                    {
                    }
                }
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    public void Forget()
    {
        lock (_devices)
        {
            _devices.Clear();
        }
        AddKnown();
    }

    private static IEnumerable<IPAddress> LocalAddresses()
    {
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            yield break;
        }
        foreach (var nic in all)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    yield return a.Address;
                }
            }
        }
    }

    private async Task ReceiveLoop()
    {
        while (!_stop.IsCancellationRequested && _udp is { } udp)
        {
            try
            {
                var got = await udp.ReceiveAsync(_stop.Token);
                Add(Parse(got.Buffer), got.RemoteEndPoint.Address);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
            }
        }
    }

    public static LocalSendInfo? Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, PocketJson.Default.LocalSendInfo);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Add(LocalSendInfo? info, IPAddress from)
    {
        if (info == null || info.Fingerprint == Info.Fingerprint || info.Port is <= 0 or > 65535 || info.Alias.Length == 0)
        {
            return;
        }
        var device = new LocalSendDevice(info.Alias.Length > 60 ? info.Alias[..60] : info.Alias, from.MapToIPv4().ToString(), info.Port,
            !string.Equals(info.Protocol, "http", StringComparison.OrdinalIgnoreCase), info.Fingerprint, info.DeviceType ?? "desktop", info.DeviceModel ?? "");
        bool isNew;
        lock (_devices)
        {
            var key = device.Address + ":" + device.Port;
            isNew = !_devices.TryGetValue(key, out var old) || old != device;
            _devices[key] = device;
        }
        if (isNew)
        {
            AppLog.Info($"localsend: found {device.Alias} at {device.BaseUrl}");
            Changed?.Invoke();
        }
    }

    /// <summary>Devices that hear our announcement say hello with POST /api/localsend/v2/register.</summary>
    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested && _tcp is { } tcp)
        {
            TcpClient client;
            try
            {
                client = await tcp.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }
            _ = Task.Run(() => Serve(client));
        }
    }

    private async Task Serve(TcpClient client)
    {
        using var c = client;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(5000);
            var stream = c.GetStream();
            var buf = new byte[16 * 1024];
            var have = 0;
            var headEnd = -1;
            while (headEnd < 0 && have < buf.Length)
            {
                var n = await stream.ReadAsync(buf.AsMemory(have), timeout.Token);
                if (n <= 0)
                {
                    return;
                }
                have += n;
                headEnd = buf.AsSpan(0, have).IndexOf("\r\n\r\n"u8);
            }
            if (headEnd < 0)
            {
                return;
            }
            var head = Encoding.ASCII.GetString(buf, 0, headEnd).Split("\r\n");
            var request = head[0].Split(' ');
            var length = 0;
            foreach (var line in head.Skip(1))
            {
                if (line.StartsWith("content-length:", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(line[15..].Trim(), out length);
                }
            }
            var bodyStart = headEnd + 4;
            length = Math.Clamp(length, 0, buf.Length - bodyStart);
            while (have - bodyStart < length)
            {
                var n = await stream.ReadAsync(buf.AsMemory(have, bodyStart + length - have), timeout.Token);
                if (n <= 0)
                {
                    break;
                }
                have += n;
            }
            byte[] reply;
            if (request.Length >= 2 && request[0] == "POST" && request[1].Split('?')[0].EndsWith("/register", StringComparison.Ordinal))
            {
                if (c.Client.RemoteEndPoint is IPEndPoint remote)
                {
                    Add(Parse(buf.AsSpan(bodyStart, Math.Max(0, Math.Min(length, have - bodyStart)))), remote.Address);
                }
                var body = JsonSerializer.SerializeToUtf8Bytes(Info, PocketJson.Default.LocalSendInfo);
                reply = [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), .. body];
            }
            else
            {
                // Savefile Pocket only sends: anything else (an upload towards us, say) is turned away.
                reply = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            }
            await stream.WriteAsync(reply, timeout.Token);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _udp?.Dispose();
            _tcp?.Stop();
        }
        catch (SocketException)
        {
        }
        _udp = null;
        _tcp = null;
    }
}

/// <summary>Hands files to a LocalSend device: it asks its user, then takes the files one by one.</summary>
public static class LocalSendSender
{
    public static string MimeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "application/octet-stream",
    };

    internal static HttpClient Client() => new(new SocketsHttpHandler
    {
        // LocalSend devices use certificates they sign themselves; that is how the protocol works on a local network.
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        ConnectTimeout = TimeSpan.FromSeconds(6),
        UseProxy = false,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Sends <paramref name="files"/>. Waits (up to two minutes) for the other device's user to accept.
    /// Progress runs from 0 to 1 over all the bytes; below zero means "waiting for an answer".
    /// </summary>
    public static async Task<int> SendAsync(LocalSendDevice device, IReadOnlyList<string> files, LocalSendInfo me,
        IProgress<double>? progress, CancellationToken ct, string? pin = null)
    {
        using var http = Client();
        var prepare = new LocalSendPrepare { Info = me };
        var paths = new Dictionary<string, string>();
        long total = 0;
        foreach (var path in files)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                continue;
            }
            var id = Guid.NewGuid().ToString("N");
            paths[id] = path;
            total += info.Length;
            prepare.Files[id] = new LocalSendFile
            {
                Id = id,
                FileName = info.Name,
                Size = info.Length,
                FileType = MimeFor(path),
                Metadata = new LocalSendFileDates { Modified = info.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) },
            };
        }
        if (paths.Count == 0)
        {
            throw new LocalSendException("The file isn't there any more.");
        }
        progress?.Report(-1);
        LocalSendSession? session;
        try
        {
            using var ask = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ask.CancelAfter(TimeSpan.FromMinutes(2));
            var url = $"{device.BaseUrl}/api/localsend/v2/prepare-upload" + (string.IsNullOrEmpty(pin) ? "" : "?pin=" + Uri.EscapeDataString(pin));
            using var body = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(prepare, PocketJson.Default.LocalSendPrepare));
            body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await http.PostAsync(url, body, ask.Token);
            switch ((int)response.StatusCode)
            {
                case 204:
                    return 0;  // it has these already
                case 401:
                    throw new LocalSendException(string.IsNullOrEmpty(pin) ? "That device asks for its PIN." : "That PIN wasn't right.", pinNeeded: true);
                case 403:
                    throw new LocalSendException("The other device said no thanks.");
                case 409:
                    throw new LocalSendException("The other device is busy with another transfer. Try again in a moment.");
                case 429:
                    throw new LocalSendException("The other device wants a short break. Try again in a moment.");
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new LocalSendException($"The other device couldn't take the file (error {(int)response.StatusCode}).");
            }
            session = JsonSerializer.Deserialize(await response.Content.ReadAsByteArrayAsync(ct), PocketJson.Default.LocalSendSession);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LocalSendException("Nobody answered on the other device.");
        }
        catch (HttpRequestException e)
        {
            throw new LocalSendException("That device couldn't be reached. Is LocalSend still open on it? (" + e.Message + ")");
        }
        catch (JsonException)
        {
            throw new LocalSendException("The other device answered in a way Savefile Pocket doesn't understand.");
        }
        if (session == null || session.SessionId.Length == 0)
        {
            throw new LocalSendException("The other device answered in a way Savefile Pocket doesn't understand.");
        }
        long done = 0;
        var sent = 0;
        try
        {
            foreach (var (id, path) in paths)
            {
                if (!session.Files.TryGetValue(id, out var token))
                {
                    done += prepare.Files[id].Size;  // the user there didn't want this one
                    continue;
                }
                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                var start = done;
                using var content = new StreamContent(new CountingStream(file, n => progress?.Report(total > 0 ? (start + n) / (double)total : 1)), 1 << 16);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(prepare.Files[id].FileType);
                content.Headers.ContentLength = file.Length;
                var url = $"{device.BaseUrl}/api/localsend/v2/upload?sessionId={Uri.EscapeDataString(session.SessionId)}&fileId={Uri.EscapeDataString(id)}&token={Uri.EscapeDataString(token)}";
                using var response = await http.PostAsync(url, content, ct);
                if (!response.IsSuccessStatusCode)
                {
                    throw new LocalSendException($"The transfer stopped on the other device (error {(int)response.StatusCode}).");
                }
                done += file.Length;
                sent++;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException)
        {
            // Tell the other device it can stop waiting.
            try
            {
                using var bye = new CancellationTokenSource(2000);
                using var r = await http.PostAsync($"{device.BaseUrl}/api/localsend/v2/cancel?sessionId={Uri.EscapeDataString(session.SessionId)}", null, bye.Token);
            }
            catch (Exception e2) when (e2 is OperationCanceledException or HttpRequestException or IOException)
            {
            }
            if (e is HttpRequestException)
            {
                throw new LocalSendException("The connection to the other device was lost. (" + e.GetBaseException().Message + ")");
            }
            throw;
        }
        progress?.Report(1);
        return sent;
    }

    private sealed class CountingStream(Stream inner, Action<long> onRead) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => Count(await inner.ReadAsync(buffer, ct));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int n)
        {
            _read += n;
            onRead(_read);
            return n;
        }
    }
}

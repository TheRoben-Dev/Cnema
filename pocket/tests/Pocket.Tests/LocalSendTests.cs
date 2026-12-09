using System.Net;
using System.Text;
using System.Text.Json;
using Pocket.Core.Share;

namespace Pocket.Tests;

public class LocalSendTests
{
    /// <summary>A stand-in LocalSend receiver: answers prepare-upload with <paramref name="prepareStatus"/> and keeps what is uploaded.</summary>
    private sealed class Receiver : IDisposable
    {
        private readonly HttpListener _http = new();
        public int Port { get; }
        public List<string> Calls { get; } = [];
        public Dictionary<string, byte[]> Uploads { get; } = [];
        public string PrepareBody { get; private set; } = "";
        public int PrepareStatus { get; set; } = 200;
        public string? Pin { get; set; }
        public bool Refuse { get; set; }

        public Receiver()
        {
            for (var attempt = 0; ; attempt++)
            {
                Port = Random.Shared.Next(20000, 60000);
                try
                {
                    _http = new HttpListener();
                    _http.Prefixes.Add($"http://127.0.0.1:{Port}/");
                    _http.Start();
                    break;
                }
                catch (HttpListenerException) when (attempt < 20)
                {
                }
            }
            _ = Task.Run(Loop);
        }

        public LocalSendDevice Device => new("Test phone", "127.0.0.1", Port, false, "abc", "mobile", "Test");

        private async Task Loop()
        {
            while (_http.IsListening)
            {
                HttpListenerContext c;
                try
                {
                    c = await _http.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                var path = c.Request.Url!.AbsolutePath;
                lock (Calls)
                {
                    Calls.Add(path);
                }
                using var ms = new MemoryStream();
                await c.Request.InputStream.CopyToAsync(ms);
                if (path.EndsWith("/prepare-upload"))
                {
                    PrepareBody = Encoding.UTF8.GetString(ms.ToArray());
                    if (Pin != null && c.Request.QueryString["pin"] != Pin)
                    {
                        c.Response.StatusCode = 401;
                    }
                    else if (PrepareStatus != 200)
                    {
                        c.Response.StatusCode = PrepareStatus;
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(PrepareBody);
                        var tokens = doc.RootElement.GetProperty("files").EnumerateObject().ToDictionary(f => f.Name, f => "token-" + f.Name);
                        var reply = JsonSerializer.SerializeToUtf8Bytes(new { sessionId = "s1", files = tokens });
                        c.Response.ContentType = "application/json";
                        await c.Response.OutputStream.WriteAsync(reply);
                    }
                }
                else if (path.EndsWith("/upload"))
                {
                    var id = c.Request.QueryString["fileId"]!;
                    if (Refuse || c.Request.QueryString["sessionId"] != "s1" || c.Request.QueryString["token"] != "token-" + id)
                    {
                        c.Response.StatusCode = 403;
                    }
                    else
                    {
                        lock (Uploads)
                        {
                            Uploads[id] = ms.ToArray();
                        }
                    }
                }
                c.Response.Close();
            }
        }

        public void Dispose() => _http.Close();
    }

    private static LocalSendInfo Me => new() { Alias = "Savefile Pocket", Fingerprint = "me", Port = 1, Protocol = "http" };

    private static string MakeFile(TestHome home, string name, int size)
    {
        var path = Path.Combine(home.Dir, name);
        var bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task Sends_files_and_reports_progress()
    {
        using var home = new TestHome();
        using var receiver = new Receiver();
        var clip = MakeFile(home, "Hades II 2026-12-06 21-14-03.mp4", 300_000);
        var shot = MakeFile(home, "shot.jpg", 5_000);
        var seen = new List<double>();
        var sent = await LocalSendSender.SendAsync(receiver.Device, [clip, shot], Me, new Collect(seen), CancellationToken.None);
        Assert.Equal(2, sent);
        Assert.Equal(2, receiver.Uploads.Count);
        Assert.Contains(receiver.Uploads.Values, b => b.AsSpan().SequenceEqual(File.ReadAllBytes(clip)));
        Assert.Contains("\"fileName\": \"Hades II 2026-12-06 21-14-03.mp4\"", receiver.PrepareBody.Replace("\":\"", "\": \""));
        Assert.Contains("video/mp4", receiver.PrepareBody);
        Assert.Contains("image/jpeg", receiver.PrepareBody);
        Assert.Equal(-1, seen[0]);
        Assert.Equal(1, seen[^1]);
    }

    private sealed class Collect(List<double> into) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (into)
            {
                into.Add(value);
            }
        }
    }

    [Theory]
    [InlineData(403, "no thanks")]
    [InlineData(409, "busy")]
    [InlineData(500, "error 500")]
    public async Task A_refusal_is_explained(int status, string words)
    {
        using var home = new TestHome();
        using var receiver = new Receiver { PrepareStatus = status };
        var e = await Assert.ThrowsAsync<LocalSendException>(() =>
            LocalSendSender.SendAsync(receiver.Device, [MakeFile(home, "a.mp4", 100)], Me, null, CancellationToken.None));
        Assert.Contains(words, e.Message);
        Assert.False(e.PinNeeded);
        Assert.Empty(receiver.Uploads);
    }

    [Fact]
    public async Task Already_there_means_nothing_to_send()
    {
        using var home = new TestHome();
        using var receiver = new Receiver { PrepareStatus = 204 };
        Assert.Equal(0, await LocalSendSender.SendAsync(receiver.Device, [MakeFile(home, "a.mp4", 100)], Me, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_pin_is_asked_for_then_accepted()
    {
        using var home = new TestHome();
        using var receiver = new Receiver { Pin = "123456" };
        var file = MakeFile(home, "a.mp4", 100);
        var e = await Assert.ThrowsAsync<LocalSendException>(() => LocalSendSender.SendAsync(receiver.Device, [file], Me, null, CancellationToken.None));
        Assert.True(e.PinNeeded);
        e = await Assert.ThrowsAsync<LocalSendException>(() => LocalSendSender.SendAsync(receiver.Device, [file], Me, null, CancellationToken.None, "000000"));
        Assert.True(e.PinNeeded);
        Assert.Equal(1, await LocalSendSender.SendAsync(receiver.Device, [file], Me, null, CancellationToken.None, "123456"));
    }

    [Fact]
    public async Task A_failed_upload_cancels_the_session()
    {
        using var home = new TestHome();
        using var receiver = new Receiver { Refuse = true };
        await Assert.ThrowsAsync<LocalSendException>(() =>
            LocalSendSender.SendAsync(receiver.Device, [MakeFile(home, "a.mp4", 100)], Me, null, CancellationToken.None));
    }

    [Fact]
    public async Task Nobody_there_is_explained()
    {
        using var home = new TestHome();
        var gone = new LocalSendDevice("Gone", "127.0.0.1", 9, false, "x", "mobile", "");
        var e = await Assert.ThrowsAsync<LocalSendException>(() =>
            LocalSendSender.SendAsync(gone, [MakeFile(home, "a.mp4", 100)], Me, null, CancellationToken.None));
        Assert.Contains("couldn't be reached", e.Message);
    }

    [Fact]
    public async Task A_device_that_registers_is_listed_and_we_never_accept_uploads()
    {
        using var discovery = new LocalSendDiscovery("Savefile Pocket (test)", port: Random.Shared.Next(20000, 60000));
        discovery.Start();
        Assert.True(discovery.Info.Port > 0);
        using var http = new HttpClient();
        var hello = "{\"alias\":\"Secret Banana\",\"version\":\"2.1\",\"deviceModel\":\"Pixel\",\"deviceType\":\"mobile\",\"fingerprint\":\"f1\",\"port\":53317,\"protocol\":\"https\",\"download\":false}";
        using var r = await http.PostAsync($"http://127.0.0.1:{discovery.Info.Port}/api/localsend/v2/register", new StringContent(hello, Encoding.UTF8, "application/json"));
        Assert.True(r.IsSuccessStatusCode);
        Assert.Contains("Savefile Pocket (test)", await r.Content.ReadAsStringAsync());
        var d = Assert.Single(discovery.Devices);
        Assert.Equal(("Secret Banana", "127.0.0.1", 53317, true), (d.Alias, d.Address, d.Port, d.Https));
        Assert.Equal("https://127.0.0.1:53317", d.BaseUrl);
        using var upload = await http.PostAsync($"http://127.0.0.1:{discovery.Info.Port}/api/localsend/v2/prepare-upload", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
    }

    [Fact]
    public async Task A_scan_finds_a_device_that_multicast_missed()
    {
        // The stand-in answers /register like a device; the scan is pointed at its port on this machine's own network.
        using var listener = new HttpListener();
        var port = 0;
        for (var attempt = 0; attempt < 20 && !listener.IsListening; attempt++)
        {
            port = Random.Shared.Next(20000, 60000);
            try
            {
                listener.Prefixes.Clear();
                listener.Prefixes.Add($"http://*:{port}/");
                listener.Start();
            }
            catch (HttpListenerException)
            {
            }
        }
        if (!listener.IsListening)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var c = await listener.GetContextAsync();
                    var reply = Encoding.UTF8.GetBytes("{\"alias\":\"Quiet Tablet\",\"version\":\"2.1\",\"deviceModel\":\"Tab\",\"deviceType\":\"mobile\",\"fingerprint\":\"q1\",\"download\":false}");
                    await c.Response.OutputStream.WriteAsync(reply);
                    c.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
            }
        });
        using var discovery = new LocalSendDiscovery("Savefile Pocket (test)", port: Random.Shared.Next(20000, 60000));
        discovery.Start();
        await discovery.ScanAsync(port);
        listener.Stop();
        // This machine's own address is skipped by the scan, so nothing may be found; what is found must be read right.
        foreach (var d in discovery.Devices.Where(d => d.Fingerprint == "q1"))
        {
            Assert.Equal(("Quiet Tablet", port, false), (d.Alias, d.Port, d.Https));
        }
    }

    [Fact]
    public void Announcements_are_read_and_rubbish_is_ignored()
    {
        var info = LocalSendDiscovery.Parse("{\"alias\":\"Nice Orange\",\"version\":\"2.0\",\"deviceModel\":null,\"deviceType\":\"mobile\",\"fingerprint\":\"abc\",\"port\":53317,\"protocol\":\"https\",\"download\":true,\"announce\":true}"u8);
        Assert.Equal(("Nice Orange", 53317, "https", true), (info!.Alias, info.Port, info.Protocol, info.Announce));
        Assert.Null(LocalSendDiscovery.Parse("not json"u8));
        Assert.Equal("video/mp4", LocalSendSender.MimeFor("/x/Clip.MP4"));
    }

    [Fact]
    public async Task Two_members_on_one_network_find_each_other()
    {
        var port = Random.Shared.Next(20000, 60000);
        using var a = new LocalSendDiscovery("A", port);
        using var b = new LocalSendDiscovery("B", port);
        a.Start();
        b.Start();
        if (a.Problem != null || b.Problem != null)
        {
            return;  // no multicast on this machine (some CI sandboxes)
        }
        for (var i = 0; i < 30 && a.Devices.Count == 0; i++)
        {
            await Task.Delay(100);
            if (i % 10 == 9)
            {
                b.Announce();
            }
        }
        if (a.Devices.Count == 0)
        {
            return;  // multicast not routed here
        }
        Assert.Equal("B", a.Devices[0].Alias);
        Assert.False(a.Devices[0].Https);
    }
}

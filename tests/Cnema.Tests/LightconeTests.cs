using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cnema.Models;
using Cnema.Services;
using Cnema.ViewModels;
using Xunit;

namespace Cnema.Tests;

/// <summary>A small Lightcone that follows the clip API's description, with switches to make it misbehave.</summary>
internal sealed class StandInLightcone : IDisposable
{
    public sealed class Upload { public string Id = "", ClientId = "", FileName = ""; public long Size; public MemoryStream Bytes = new(); public JsonElement Start; public bool Private; public string Description = ""; }
    public sealed class Clip(string id, string clientId, byte[] bytes, JsonElement start, string fileName)
    {
        public string Id => id; public string ClientId => clientId; public byte[] Bytes => bytes; public JsonElement Start => start; public string FileName => fileName;
        public bool Private, Deleted;
        public string Description = "";
        public string Kind => LightconeService.IsPicture(fileName) ? "screenshot" : "clip";
        public string Url => Kind == "clip" ? "/clips/" + id : "/social/shot/" + id;
    }

    private HttpListener _http = null!;
    public int Port { get; }
    public string Address => $"http://127.0.0.1:{Port}";
    public string Key = "lcc_first-key";
    public string AccountId = "a1";
    public string? Code = "123456";
    /// <summary>What the server can do. 1.0.1 knows Private and no screenshots; older ones know neither.</summary>
    public bool KnowsPrivate = true, TakesShots = true;
    /// <summary>Says it can do Private and then doesn't.</summary>
    public bool Lies;
    public bool TooManyTries, ClipsOn = true;
    public int ChunkBytes = 1000;
    public readonly ConcurrentDictionary<string, Upload> Uploads = new();
    public readonly ConcurrentDictionary<string, Clip> Clips = new(); // by clientId
    public readonly ConcurrentQueue<string> Calls = new();
    /// <summary>(method, path) to a status and error to answer with instead; null for a normal answer.</summary>
    public Func<string, string, (int, string)?>? Trouble;
    /// <summary>Called after each piece with the total received.</summary>
    public Func<long, Task>? AfterPiece;
    /// <summary>Answers with nothing when this many bytes are in. Once.</summary>
    public long EmptyAt = -1;
    public string? RedirectTo;
    public string State = "ready";
    /// <summary>What's left after the server converted the clip; null when it kept it as it was.</summary>
    public long? KeptSize;

    public StandInLightcone()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Up();
    }

    public void Up()
    {
        _http = new HttpListener();
        _http.Prefixes.Add(Address + "/");
        _http.Start();
        var http = _http;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                _ = Task.Run(async () => { try { await AnswerAsync(c); } catch { try { c.Response.Abort(); } catch { } } });
            }
        });
    }

    public void Down() => _http.Abort();
    public void Dispose() => _http.Abort();

    private async Task AnswerAsync(HttpListenerContext c)
    {
        var (method, path) = (c.Request.HttpMethod, c.Request.Url!.AbsolutePath);
        Calls.Enqueue(method + " " + path);
        var body = new MemoryStream();
        await c.Request.InputStream.CopyToAsync(body);
        if (RedirectTo is { } to) { c.Response.Headers["Location"] = to; await Say(302, new { }); return; }

        async Task Say(int status, object o)
        {
            c.Response.StatusCode = status;
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(o, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            c.Response.Close();
        }
        object ClipOf(Clip k) => KnowsPrivate && !Lies ? new { id = k.Id, url = k.Url, kind = k.Kind, @private = k.Private, description = k.Description, state = State, size = KeptSize ?? k.Bytes.Length }
            : new { id = k.Id, url = k.Url };

        if (path == "/api/clips/connect")
        {
            if (TooManyTries) { await Say(429, new { error = "Too many tries. Wait a minute." }); return; }
            var asked = JsonDocument.Parse(body.ToArray()).RootElement;
            if (Code is null || asked.GetProperty("code").GetString() != Code) { await Say(400, new { error = "That code is wrong or has expired." }); return; }
            Code = null;
            await Say(200, new { key = Key, server = "Test Lightcone", account = new { id = AccountId, name = "Tester" } });
            return;
        }
        if (c.Request.Headers["Authorization"] != "Bearer " + Key) { await Say(401, new { error = "That key was revoked." }); return; }
        if (Trouble?.Invoke(method, path) is { } t) { await Say(t.Item1, new { error = t.Item2 }); return; }
        if (path == "/api/clips/connection")
        {
            var about = new Dictionary<string, object> { ["enabled"] = ClipsOn, ["account"] = new { id = AccountId, name = "Tester" }, ["maxBytes"] = 8589934592, ["freeBytes"] = 412000000000, ["extensions"] = new[] { ".mp4" } };
            if (KnowsPrivate) about["privateClips"] = true;
            if (TakesShots) about["screenshots"] = true;
            await Say(200, about);
            return;
        }
        if (path == "/api/clips/uploads" && method == "POST")
        {
            var s = JsonDocument.Parse(body.ToArray()).RootElement;
            var clientId = s.GetProperty("clientId").GetString()!;
            if (!TakesShots && LightconeService.IsPicture(s.GetProperty("fileName").GetString()!)) { await Say(400, new { error = "That file type can't be sent." }); return; }
            if (Clips.TryGetValue(clientId, out var had) && had.Deleted) { had.Deleted = false; Apply(had, s); }
            if (had is not null) { await Say(200, new { clip = ClipOf(had) }); return; }
            var u = Uploads.Values.FirstOrDefault(x => x.ClientId == clientId && x.Size == s.GetProperty("size").GetInt64());
            if (u is null)
            {
                u = new Upload { Id = Guid.NewGuid().ToString("N"), ClientId = clientId, Size = s.GetProperty("size").GetInt64(), FileName = s.GetProperty("fileName").GetString()!, Start = s };
                Uploads[u.Id] = u;
            }
            // An unfinished upload takes the values sent now; a caption left out keeps the one from before.
            if (s.TryGetProperty("private", out var pv)) u.Private = pv.GetBoolean();
            if (s.TryGetProperty("description", out var dv)) u.Description = dv.GetString()!;
            await Say(200, new { id = u.Id, offset = u.Bytes.Length, chunkBytes = ChunkBytes });
            return;
        }
        if (!path.StartsWith("/api/clips/uploads/"))
        {
            if (Clips.Values.FirstOrDefault(x => path == "/api/clips/" + x.Id && !x.Deleted) is not { } k) { await Say(404, new { error = "No such clip." }); return; }
            if (method == "DELETE") { k.Deleted = true; c.Response.StatusCode = 204; c.Response.Close(); return; }
            if (method != "PATCH") { await Say(405, new { error = "No." }); return; }
            Apply(k, JsonDocument.Parse(body.ToArray()).RootElement);
            await Say(200, ClipOf(k));
            return;
        }
        var id = path["/api/clips/uploads/".Length..];
        if (!Uploads.TryGetValue(id, out var up)) { await Say(404, new { error = "No such upload." }); return; }
        if (method == "DELETE") { Uploads.TryRemove(id, out _); c.Response.StatusCode = 204; c.Response.Close(); return; }
        if (method == "GET") { await Say(200, new { offset = up.Bytes.Length, clip = (object?)null }); return; }
        if (long.Parse(c.Request.QueryString["offset"]!) == up.Bytes.Length) up.Bytes.Write(body.ToArray());
        var have = up.Bytes.Length;
        if (EmptyAt >= 0 && have >= EmptyAt) { EmptyAt = -1; c.Response.Close(); return; }
        if (AfterPiece is { } after) await after(have);
        if (have < up.Size) { await Say(200, new { offset = have, clip = (object?)null }); return; }
        var clip = Clips[up.ClientId] = new Clip("clip" + (Clips.Count + 1), up.ClientId, up.Bytes.ToArray(), up.Start, up.FileName)
        {
            Private = KnowsPrivate && !Lies && up.Private, Description = up.Description,
        };
        Uploads.TryRemove(id, out _);
        await Say(200, new { offset = have, clip = ClipOf(clip) });
    }

    private void Apply(Clip k, JsonElement s)
    {
        if (KnowsPrivate && !Lies && s.TryGetProperty("private", out var p)) k.Private = p.GetBoolean();
        if (s.TryGetProperty("description", out var d)) k.Description = d.GetString()!;
    }
}

/// <summary>The network between Savefile and the server: it can be cut and restored.</summary>
internal sealed class Wire : IDisposable
{
    private readonly int _to;
    private readonly ConcurrentBag<TcpClient> _open = new();
    private TcpListener _in;
    public int Port { get; }
    public string Address => $"http://127.0.0.1:{Port}";

    public Wire(int to)
    {
        _to = to;
        _in = new TcpListener(IPAddress.Loopback, 0);
        _in.Start();
        Port = ((IPEndPoint)_in.LocalEndpoint).Port;
        Accept(_in);
    }

    private void Accept(TcpListener l) => _ = Task.Run(async () =>
    {
        try
        {
            while (true)
            {
                var a = await l.AcceptTcpClientAsync();
                var b = new TcpClient();
                await b.ConnectAsync(IPAddress.Loopback, _to);
                _open.Add(a);
                _open.Add(b);
                _ = PipeAsync(a, b);
                _ = PipeAsync(b, a);
            }
        }
        catch { /* cut */ }
    });

    private static async Task PipeAsync(TcpClient from, TcpClient to)
    {
        try { await from.GetStream().CopyToAsync(to.GetStream()); } catch { /* cut */ }
        from.Close();
        to.Close();
    }

    /// <summary>Drops every connection; new ones work.</summary>
    public void Drop() { while (_open.TryTake(out var c)) c.Close(); }
    public void Cut() { _in.Stop(); Drop(); }
    public void Restore() { _in = new TcpListener(IPAddress.Loopback, Port); _in.Start(); Accept(_in); }
    public void Dispose() => Cut();
}

public sealed class LightconeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("lightcone").FullName;
    private readonly StandInLightcone _server = new();
    private string? _stored;

    public void Dispose()
    {
        _server.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private LightconeService Savefile(bool on = true) => new(_dir, () => _stored, k => { _stored = k; return true; })
    {
        FirstPause = TimeSpan.FromMilliseconds(40), LongestPause = TimeSpan.FromMilliseconds(200), MissingLimit = TimeSpan.FromMilliseconds(900),
        StallLimit = TimeSpan.FromMilliseconds(800), Enabled = on,
    };

    private async Task<LightconeService> ConnectedAsync()
    {
        var s = Savefile();
        Assert.Null(await s.ConnectAsync(_server.Address, "123456"));
        return s;
    }

    private VideoEntry Video(string name = "Clip 2026-12-28 21-14-03.mp4", int size = 10_500)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(size));
        return Entry(path);
    }

    private static VideoEntry Entry(string path)
    {
        var f = new FileInfo(path);
        return new VideoEntry { Path = path, Size = f.Length, ModifiedUtc = f.LastWriteTimeUtc };
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 1000; i++) { if (done()) return; await Task.Delay(10); }
        Assert.Fail("Timed out: " + what);
    }

    // ---------- connecting ----------

    [Fact]
    public async Task GoodCodeConnectsAndTheKeyStaysOutOfTheFile()
    {
        var s = Savefile();
        Assert.Null(await s.ConnectAsync("  " + _server.Address + "/ ", " 123 456 "));
        Assert.True(s.IsConnected);
        Assert.Equal(("Test Lightcone", "Tester", _server.Address), (s.Connection!.Server, s.Connection.AccountName, s.Connection.Address));
        Assert.Equal(_server.Key, _stored);
        Assert.True((await s.TestAsync()).Ok);
        Assert.DoesNotContain("lcc_", File.ReadAllText(Path.Combine(_dir, "lightcone.json")));
        Assert.True(Savefile().IsConnected); // after a restart
    }

    [Fact]
    public async Task WrongExpiredAndTooManyAreSaidInTheServersWords()
    {
        var s = Savefile();
        Assert.Equal("That code is wrong or has expired.", await s.ConnectAsync(_server.Address, "000000"));
        _server.Code = null; // used or expired
        Assert.Equal("That code is wrong or has expired.", await s.ConnectAsync(_server.Address, "123456"));
        _server.TooManyTries = true;
        Assert.Equal("Too many tries. Wait a minute.", await s.ConnectAsync(_server.Address, "123456"));
        Assert.False(s.IsConnected);
        Assert.Null(_stored);
    }

    [Theory]
    [InlineData("http://lumen:8650", "http://lumen:8650")]
    [InlineData("lumen:8650/", "http://lumen:8650")]
    [InlineData("https://clips.example.org/lightcone/", "https://clips.example.org/lightcone")]
    [InlineData("HTTP://192.168.1.20:8650?x=1#y", "http://192.168.1.20:8650")]
    [InlineData("ftp://lumen", null)]
    [InlineData("", null)]
    [InlineData("not an address", null)]
    public void AddressKeepsSchemeAndPort(string typed, string? expected) => Assert.Equal(expected, LightconeService.CleanAddress(typed));

    [Fact]
    public async Task RedirectsAreNotFollowed()
    {
        using var other = new StandInLightcone();
        var s = await ConnectedAsync();
        _server.RedirectTo = other.Address + "/api/clips/connection";
        var (ok, text) = await s.TestAsync();
        Assert.False(ok);
        Assert.Contains(other.Address, text);
        Assert.Empty(other.Calls);
    }

    // ---------- sending ----------

    [Fact]
    public async Task SendsTheOriginalFileInPiecesWithItsDetails()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.DetailsFor = (_, _) => Task.FromResult(new LightconeDetails("Triple kill", "Destiny 2", 1085660, new DateTime(2026, 12, 28, 21, 14, 3, DateTimeKind.Utc), new[] { "raid" }));
        Assert.False(s.IsSent(v));
        var send = s.Send(v, "Triple kill", "Triple kill")!;
        await Until(() => s.IsSent(v), "sent");
        var clip = Assert.Single(_server.Clips.Values);
        Assert.Equal(File.ReadAllBytes(v.Path), clip.Bytes);
        Assert.Equal(11, _server.Calls.Count(c => c.StartsWith("PATCH")));
        Assert.Equal("Triple kill", clip.Start.GetProperty("title").GetString());
        Assert.Equal("Destiny 2", clip.Start.GetProperty("game").GetProperty("name").GetString());
        Assert.Equal(1085660, clip.Start.GetProperty("game").GetProperty("steamAppId").GetInt32());
        Assert.Equal("2026-12-28T21:14:03Z", clip.Start.GetProperty("capturedAt").GetString());
        Assert.Equal("raid", Assert.Single(clip.Start.GetProperty("tags").EnumerateArray().ToList()).GetString());
        Assert.Equal(_server.Address + "/clips/clip1", s.LinkFor(v));
        Assert.Equal(s.LinkFor(v), s.LinkFor(send));
    }

    [Fact]
    public async Task UnknownFieldsAreLeftOut()
    {
        var s = await ConnectedAsync();
        s.Send(Video(), "x", null);
        await Until(() => _server.Clips.Count == 1, "sent");
        var start = _server.Clips.Values.Single().Start;
        Assert.False(start.TryGetProperty("title", out _));
        Assert.False(start.TryGetProperty("game", out _));
    }

    [Fact]
    public async Task SendingAgainIsStillOneClip()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        var pieces = _server.Calls.Count(c => c.StartsWith("PATCH"));
        var again = s.Send(v, "x", null)!;
        await Until(() => again.State == LightconeSendState.Sent, "sent again");
        Assert.Single(_server.Clips);
        Assert.Equal(pieces, _server.Calls.Count(c => c.StartsWith("PATCH")));
    }

    [Theory]
    [InlineData("processing")]
    [InlineData("ready")]
    public async Task AClipTheServerConvertsIsStillThatClip(string state)
    {
        (_server.State, _server.KeptSize) = (state, 777);
        var s = await ConnectedAsync();
        var v = Video();
        var send = s.Send(v, "x", null)!;
        await Until(() => send.State == LightconeSendState.Sent, "sent");
        Assert.Equal(v.Size, send.Size);
        await s.StopAsync();

        s = Savefile(); // after a restart too
        Assert.True(s.IsSent(v));
        Assert.NotNull(s.LinkFor(v));
        var pieces = _server.Calls.Count(c => c.StartsWith("PATCH"));
        var again = s.Send(v, "x", null)!;
        await Until(() => again.State == LightconeSendState.Sent, "sent again");
        Assert.True(s.IsSent(v));
        Assert.Single(_server.Clips);
        Assert.Equal(v.Size, _server.Clips.Values.Single().Start.GetProperty("size").GetInt64());
        Assert.Equal(pieces, _server.Calls.Count(c => c.StartsWith("PATCH")));
        Assert.Equal(v.Size, new FileInfo(v.Path).Length);
    }

    [Fact]
    public async Task TheSameVideoIsNotQueuedTwice()
    {
        var s = Savefile();
        var v = Video();
        Assert.NotNull(s.Send(v, "x", null));
        Assert.Null(s.Send(v, "x", null));
        Assert.Single(s.Sends);
        await s.StopAsync();
    }

    [Fact]
    public async Task AChangedFileIsANewClip()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        var v2 = Video(size: 4000);
        Assert.False(s.IsSent(v2));
        s.Send(v2, "x", null);
        await Until(() => s.IsSent(v2), "sent changed");
        Assert.Equal(2, _server.Clips.Count);
    }

    [Fact]
    public async Task ADroppedConnectionContinuesWhereItWas()
    {
        using var wire = new Wire(_server.Port);
        var s = Savefile();
        Assert.Null(await s.ConnectAsync(wire.Address, "123456"));
        var v = Video();
        _server.AfterPiece = have => { if (have == 5000) wire.Drop(); return Task.CompletedTask; }; // the bytes got there, the answer didn't
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        Assert.Equal(File.ReadAllBytes(v.Path), Assert.Single(_server.Clips.Values).Bytes);
        Assert.Equal(11, _server.Calls.Count(c => c.StartsWith("PATCH"))); // nothing twice
        Assert.Single(_server.Calls, c => c == "POST /api/clips/uploads");
    }

    [Fact]
    public async Task AnEmptyAnswerIsTriedAgain()
    {
        var s = await ConnectedAsync();
        var v = Video();
        _server.EmptyAt = 5000;
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        Assert.Equal(File.ReadAllBytes(v.Path), Assert.Single(_server.Clips.Values).Bytes);
    }

    [Fact]
    public async Task ServerAwayForAWhileContinuesWhenItsBack()
    {
        using var wire = new Wire(_server.Port);
        var s = Savefile();
        Assert.Null(await s.ConnectAsync(wire.Address, "123456"));
        var v = Video();
        _server.AfterPiece = have => { if (have == 5000) wire.Cut(); return Task.CompletedTask; };
        var send = s.Send(v, "x", null)!;
        await Until(() => send.State == LightconeSendState.Waiting && send.Note is not null, "waiting");
        await Task.Delay(150);
        Assert.False(s.IsSent(v));
        wire.Restore();
        await Until(() => s.IsSent(v), "sent");
        Assert.Equal(File.ReadAllBytes(v.Path), Assert.Single(_server.Clips.Values).Bytes);
        Assert.Equal(11, _server.Calls.Count(c => c.StartsWith("PATCH")));
    }

    [Fact]
    public async Task ARestartHalfwayContinues()
    {
        var first = await ConnectedAsync();
        var v = Video();
        var half = new TaskCompletionSource();
        _server.AfterPiece = async have => { if (have == 5000) { half.TrySetResult(); await Task.Delay(200); } };
        first.Send(v, "x", null);
        await half.Task;
        await first.StopAsync();
        _server.AfterPiece = null;
        Assert.False(first.IsSent(v));

        var second = Savefile();
        await Until(() => second.IsSent(v), "sent after restart");
        Assert.Equal(File.ReadAllBytes(v.Path), Assert.Single(_server.Clips.Values).Bytes);
        Assert.Equal(11, _server.Calls.Count(c => c.StartsWith("PATCH")));
    }

    [Fact]
    public async Task AForgottenUploadStartsOver()
    {
        var s = await ConnectedAsync();
        var v = Video();
        var once = true;
        _server.AfterPiece = have => { if (have == 5000 && once) { once = false; _server.Uploads.Clear(); } return Task.CompletedTask; };
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        Assert.Equal(File.ReadAllBytes(v.Path), Assert.Single(_server.Clips.Values).Bytes);
    }

    [Fact]
    public async Task RenamingKeepsTheMarkAndASendUnderWay()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        var to = Path.Combine(_dir, "Better name.mp4");
        File.Move(v.Path, to);
        s.Moved(v.Path, to);
        Assert.True(s.IsSent(Entry(to)));
        Assert.True(Savefile(false).IsSent(Entry(to)));

        var w = Video("two.mp4");
        var wTo = Path.Combine(_dir, "two renamed.mp4");
        _server.AfterPiece = have =>
        {
            if (have == 5000) { File.Move(w.Path, wTo); _ = Task.Delay(100).ContinueWith(_ => s.Moved(w.Path, wTo)); }
            return Task.CompletedTask;
        };
        s.Send(w, "two", null);
        await Until(() => File.Exists(wTo) && s.IsSent(Entry(wTo)), "sent under its new name");
        Assert.Equal(2, _server.Clips.Count);
    }

    [Fact]
    public async Task AnEditedVersionIsItsOwnClipAndItsFileGoesAfterwards()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        var file = s.NewEditFile("What: a \"clip\"?", ".mp4");
        File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(3000));
        var edit = s.SendEdit(v, file, "x", null);
        await Until(() => edit.State == LightconeSendState.Sent, "edit sent");
        Assert.Equal(2, _server.Clips.Count);
        await Until(() => !File.Exists(file), "edit deleted");
        Assert.True(File.Exists(v.Path));
        Assert.Equal(new DateTimeOffset(v.ModifiedUtc).ToUnixTimeSeconds(), _server.Clips[edit.ClientId].Start.GetProperty("capturedAt").GetDateTimeOffset().ToUnixTimeSeconds());
    }

    [Fact]
    public async Task AnEditedVersionSurvivesARestartUntilItsSent()
    {
        var s = await ConnectedAsync();
        _server.Down();
        var file = s.NewEditFile("Edit", ".mp4");
        File.WriteAllBytes(file, new byte[3000]);
        var orphan = s.NewEditFile("Never finished", ".mp4");
        File.WriteAllBytes(orphan, new byte[10]);
        s.SendEdit(Video(), file, "Edit", null);
        await s.StopAsync();
        _server.Up();
        var again = Savefile();
        Assert.False(File.Exists(orphan));
        await Until(() => _server.Clips.Count == 1, "sent");
        await Until(() => !File.Exists(file), "deleted");
        await again.StopAsync();
    }

    [Fact]
    public async Task ARevokedKeyStopsTheQueueUntilConnectedAgain()
    {
        var s = await ConnectedAsync();
        var (a, b) = (Video("a.mp4"), Video("b.mp4"));
        _server.AfterPiece = have => { if (have == 5000) _server.Key = "lcc_second-key"; return Task.CompletedTask; };
        s.Send(a, "a", null);
        s.Send(b, "b", null);
        await Until(() => !s.IsConnected, "noticed");
        var calls = _server.Calls.Count;
        await Task.Delay(250);
        Assert.Equal(calls, _server.Calls.Count);
        Assert.All(s.Sends, x => Assert.Equal(LightconeSendState.Waiting, x.State));
        Assert.False(Savefile().IsConnected); // still so after a restart

        _server.AfterPiece = null;
        _server.Code = "777777";
        Assert.Null(await s.ConnectAsync(_server.Address, "777777"));
        await Until(() => s.IsSent(a) && s.IsSent(b), "sent with the new key");
        Assert.Equal(2, _server.Clips.Count);
    }

    [Fact]
    public async Task RefusedClipsFailWithTheServersWordsAndTheRestGoOn()
    {
        var s = await ConnectedAsync();
        var first = true;
        _server.Trouble = (m, p) => m == "POST" && first ? ((int, string)?)(first = false, (413, "That clip is too big.")).Item2 : null;
        var (a, b) = (Video("a.mp4"), Video("b.mp4"));
        var bad = s.Send(a, "a", null)!;
        s.Send(b, "b", null);
        await Until(() => s.IsSent(b), "second sent");
        Assert.Equal((LightconeSendState.Failed, "That clip is too big."), (bad.State, bad.Note));
        s.Retry(bad);
        await Until(() => s.IsSent(a), "retried");
    }

    [Fact]
    public async Task ADriveThatIsAwayIsTriedAgain()
    {
        var s = await ConnectedAsync();
        var left = 3;
        _server.Trouble = (m, _) => m == "POST" && left-- > 0 ? (503, "The clips drive isn't connected.") : null;
        var v = Video();
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
    }

    [Fact]
    public async Task AClipTheServerBreaksOnDoesNotHoldUpTheRest()
    {
        var s = await ConnectedAsync();
        string? badId = null;
        _server.Trouble = (m, _) => m == "POST" && badId is null ? (500, "Oops.") : null;
        var bad = s.Send(Video("a.mp4"), "a", null)!;
        var b = Video("b.mp4");
        s.Send(b, "b", null);
        s.Changed += x => { if (x == bad && x.State == LightconeSendState.Failed) badId = x.ClientId; };
        await Until(() => s.IsSent(b), "second sent");
        Assert.Equal(LightconeSendState.Failed, bad.State);
    }

    [Fact]
    public async Task ClipsTurnedOffIsSaid()
    {
        var s = await ConnectedAsync();
        _server.ClipsOn = false;
        Assert.False((await s.TestAsync()).Ok);
        var send = s.Send(Video(), "x", null)!;
        await Until(() => send.State == LightconeSendState.Failed, "failed");
        Assert.Empty(_server.Uploads);
    }

    [Fact]
    public async Task TakingItOffTheListCancelsTheUpload()
    {
        var s = await ConnectedAsync();
        var half = new TaskCompletionSource();
        _server.AfterPiece = async have => { if (have == 5000) { half.TrySetResult(); await Task.Delay(100); } };
        var send = s.Send(Video(), "x", null)!;
        await half.Task;
        s.Remove(send);
        await Until(() => _server.Uploads.IsEmpty, "cancelled there");
        Assert.Empty(s.Sends);
        Assert.Empty(_server.Clips);
    }

    [Fact]
    public async Task DisconnectForgetsTheKeyAndLeavesClipsAlone()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        await s.DisconnectAsync();
        Assert.Null(_stored);
        Assert.False(s.IsConnected);
        Assert.Single(_server.Clips);
        Assert.DoesNotContain(_server.Calls, c => c.StartsWith("DELETE"));

        // The same account again: still marked. Another account: not.
        _server.Code = "1";
        Assert.Null(await s.ConnectAsync(_server.Address, "1"));
        Assert.True(s.IsSent(v));
        (_server.Code, _server.AccountId) = ("2", "someone else");
        Assert.Null(await s.ConnectAsync(_server.Address, "2"));
        Assert.False(s.IsSent(v));
    }

    [Fact]
    public async Task SwitchedOffNothingIsSent()
    {
        var s = await ConnectedAsync();
        s.Enabled = false;
        await s.StopAsync();
        var calls = _server.Calls.Count;
        var v = Video();
        s.Send(v, "x", null);
        await Task.Delay(150);
        Assert.Equal(calls, _server.Calls.Count);
        s.Enabled = true;
        await Until(() => s.IsSent(v), "sent once on");
    }

    // ---------- captions, Private and screenshots ----------

    private const string Written = "Första rundan 🎉\nvi klarade det, på håret!";

    private VideoEntry Shot(string name = "Screenshot 2027-01-01 21-14-03.png", int size = 2500) => Video(name, size);
    private static LightconeSend SendShot(LightconeService s, VideoEntry e, string? caption = null, bool isPrivate = false) =>
        s.SendFile(e.Path, e.Size, e.ModifiedUtc, "shot", "Destiny 2", caption, isPrivate)!;

    [Fact]
    public async Task CaptionsArriveAsWritten()
    {
        var s = await ConnectedAsync();
        var (clip, shot) = (Video(), Shot());
        s.Send(clip, "x", "Triple kill", caption: "  " + Written.Replace("\n", "\r\n") + "\n ");
        SendShot(s, shot, Written);
        await Until(() => s.IsSent(clip) && s.IsSent(shot), "sent");
        Assert.All(_server.Clips.Values, c => Assert.Equal(Written, c.Description));
        Assert.All(_server.Clips.Values, c => Assert.False(c.Private));
        Assert.Equal("Triple kill", _server.Clips.Values.Single(c => c.Kind == "clip").Start.GetProperty("title").GetString());
    }

    [Fact]
    public async Task WithoutACaptionNothingExtraIsSent()
    {
        var s = await ConnectedAsync();
        var (v, shot) = (Video(), Shot());
        s.Send(v, "x", null, caption: " \n ");
        SendShot(s, shot);
        await Until(() => s.IsSent(v) && s.IsSent(shot), "sent");
        Assert.All(_server.Clips.Values, c => Assert.False(c.Start.TryGetProperty("description", out _)));
        Assert.DoesNotContain(_server.Calls, c => c.StartsWith("PATCH /api/clips/clip"));
    }

    [Fact]
    public async Task AScreenshotGoesWithItsGameAndTimeAndNoTitle()
    {
        var s = await ConnectedAsync();
        s.DetailsFor = (_, _) => throw new InvalidOperationException("not a library video");
        var shot = Shot();
        var send = SendShot(s, shot);
        await Until(() => s.IsSent(shot), "sent");
        var got = Assert.Single(_server.Clips.Values);
        Assert.Equal(File.ReadAllBytes(shot.Path), got.Bytes);
        Assert.Equal("Screenshot 2027-01-01 21-14-03.png", got.FileName);
        Assert.False(got.Start.TryGetProperty("title", out _));
        Assert.Equal("Destiny 2", got.Start.GetProperty("game").GetProperty("name").GetString());
        Assert.Equal(shot.ModifiedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), got.Start.GetProperty("capturedAt").GetString());
        Assert.Equal(_server.Address + "/social/shot/clip1", s.LinkFor(shot));
        Assert.Equal(s.LinkFor(shot), s.LinkFor(send));
        var to = Path.Combine(_dir, "moved.png");
        File.Move(shot.Path, to);
        s.Moved(shot.Path, to);
        Assert.True(s.IsSent(Entry(to)));
    }

    [Fact]
    public async Task CaptionAndPrivateSurviveARestart()
    {
        var first = await ConnectedAsync();
        var v = Video();
        var half = new TaskCompletionSource();
        _server.AfterPiece = async have => { if (have == 5000) { half.TrySetResult(); await Task.Delay(200); } };
        first.Send(v, "x", null, caption: Written, isPrivate: true);
        await half.Task;
        await first.StopAsync();
        _server.AfterPiece = null;
        _server.Uploads.Clear(); // even when the server has to be told from the start
        var second = Savefile();
        await Until(() => second.IsSent(v), "sent after restart");
        var clip = Assert.Single(_server.Clips.Values);
        Assert.Equal((Written, true), (clip.Description, clip.Private));
        Assert.True(second.SentAs(v)!.Private);
    }

    [Theory]
    [InlineData(5000)]
    [InlineData(10_500)] // with the last piece: it's there before the server hears about it
    public async Task ChangedOnTheWay(int at)
    {
        var s = await ConnectedAsync();
        var v = Video();
        LightconeSend? send = null;
        _server.AfterPiece = have => { if (have == at) Assert.True(s.ChangePending(send!, null, true)); return Task.CompletedTask; };
        send = s.Send(v, "x", null, caption: "first");
        await Until(() => s.IsSent(v), "sent");
        var clip = Assert.Single(_server.Clips.Values);
        Assert.Equal(("", true), (clip.Description, clip.Private));
        Assert.Equal(11, _server.Calls.Count(c => c.StartsWith("PATCH /api/clips/uploads/"))); // nothing twice
        Assert.False(s.ChangePending(send!, "late", false));
    }

    [Fact]
    public async Task AServerWithoutPrivateNeverGetsAPrivatePost()
    {
        _server.KnowsPrivate = false;
        var s = await ConnectedAsync();
        var v = Video();
        var send = s.Send(v, "x", null, isPrivate: true)!;
        await Until(() => send.State == LightconeSendState.Failed, "refused");
        Assert.Empty(_server.Uploads);
        Assert.Empty(_server.Clips);
        Assert.False(s.Connection!.PrivateClips);
    }

    [Fact]
    public async Task APostThatCameOutPublicIsTakenBack()
    {
        _server.Lies = true;
        var s = await ConnectedAsync();
        var v = Video();
        var send = s.Send(v, "x", null, isPrivate: true)!;
        await Until(() => send.State == LightconeSendState.Failed, "refused");
        Assert.True(Assert.Single(_server.Clips.Values).Deleted);
        Assert.False(s.IsSent(v));
        // Public after all: the same clip comes back.
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        Assert.False(Assert.Single(_server.Clips.Values).Deleted);
    }

    [Fact]
    public async Task ScreenshotsNeedAServerThatTakesThem()
    {
        _server.TakesShots = false;
        var s = await ConnectedAsync();
        var (shot, v) = (Shot(), Video());
        var send = SendShot(s, shot);
        s.Send(v, "x", null, caption: Written);
        await Until(() => s.IsSent(v), "the clip still goes");
        Assert.Equal(LightconeSendState.Failed, send.State);
        Assert.Contains("1.1.0", send.Note);
        Assert.False(s.Connection!.Screenshots);
        Assert.Equal(Written, Assert.Single(_server.Clips.Values).Description);
        _server.TakesShots = true;
        Assert.True((await s.CheckAsync()).Screenshots);
        Assert.True(s.Connection.Screenshots);
    }

    [Fact]
    public async Task SwitchingAndEditingAfterwards()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null, caption: "one");
        await Until(() => s.IsSent(v), "sent");
        var clip = Assert.Single(_server.Clips.Values);
        var id = s.SentAs(v)!.ClipId!;
        Assert.True((await s.ChangeAsync(id, null, true)).Private);
        Assert.Equal((true, "one"), (clip.Private, clip.Description));
        Assert.True(s.SentAs(v)!.Private);
        clip.Description = "changed in Lightcone";
        Assert.Equal("changed in Lightcone", (await s.LookAsync(id)).Caption);
        await s.ChangeAsync(id, "", null);
        Assert.Equal((true, ""), (clip.Private, clip.Description));
        await s.ChangeAsync(id, null, false);
        Assert.False(clip.Private);
    }

    [Fact]
    public async Task PostingAgainNeverOpensAPrivatePostByItself()
    {
        var s = await ConnectedAsync();
        var v = Video();
        s.Send(v, "x", null, caption: "one");
        await Until(() => s.IsSent(v), "sent");
        var clip = Assert.Single(_server.Clips.Values);
        clip.Private = true; // made private in Lightcone; Savefile doesn't know
        var again = s.Send(v, "x", null)!;
        await Until(() => again.State == LightconeSendState.Sent, "again");
        Assert.Equal((true, "one"), (clip.Private, clip.Description));
        Assert.True(s.SentAs(v)!.Private);
        // Now it's known to be private, so Public is a choice.
        again = s.Send(v, "x", null, caption: "two")!;
        await Until(() => again.State == LightconeSendState.Sent, "public");
        Assert.Equal((false, "two"), (clip.Private, clip.Description));
        again = s.Send(v, "x", null, isPrivate: true)!;
        await Until(() => again.State == LightconeSendState.Sent, "private");
        Assert.True(clip.Private);
    }

    [Fact]
    public async Task AnUploadTakenUpAgainGetsTheNewCaption()
    {
        var s = await ConnectedAsync();
        var v = Video();
        _server.Trouble = (m, p) => m == "PATCH" ? (413, "Too big.") : null;
        var send = s.Send(v, "x", null, caption: "first", isPrivate: true)!;
        await Until(() => send.State == LightconeSendState.Failed, "failed");
        _server.Trouble = null;
        s.Send(v, "x", null);
        await Until(() => s.IsSent(v), "sent");
        var clip = Assert.Single(_server.Clips.Values);
        Assert.Equal(("", false), (clip.Description, clip.Private));
    }

    [Fact]
    public void LongCaptionsAreCutWithoutBreakingAnEmoji()
    {
        Assert.Equal(1999, LightconeService.CleanCaption(new string('a', 1999) + "🎉")!.Length);
        Assert.Equal(2000, LightconeService.CleanCaption(new string('a', 1998) + "🎉b")!.Length);
        Assert.Null(LightconeService.CleanCaption("\r\n "));
    }

    // ---------- what's told ----------

    private static readonly Func<string, bool> Games = t => t is "warframe" or "destiny 2";

    [Fact]
    public void FriendsNeverGoAlong()
    {
        var e = new VideoEntry { Path = "/v/Clip 2026-12-28 21-14-03.mp4", ModifiedUtc = DateTime.UtcNow, Note = "secret note" };
        e.Tags.AddRange(new[] { "boss", "warframe", "Alex", "sam", "funny" });
        e.People.Add("Sam");
        var d = MainViewModel.DetailsOf(e, null, Games, new[] { "alex" }, 230410);
        Assert.Equal(new[] { "boss", "funny" }, d.Tags);
        Assert.Equal("warframe", d.Game, ignoreCase: true);
        Assert.Equal(230410, d.SteamAppId);
        Assert.Null(d.Title);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(d));
    }

    [Fact]
    public void AMadeUpTitleGoesOnlyAsItWasShown()
    {
        var e = new VideoEntry { Path = "/v/a.mp4", Title = "Sam's last-second revive", TitleAuto = true };
        Assert.Null(MainViewModel.DetailsOf(e, null, Games, Array.Empty<string>(), null).Title);
        Assert.Equal("Shown", MainViewModel.DetailsOf(e, "Shown", Games, Array.Empty<string>(), null).Title);
        e.TitleAuto = false;
        Assert.Equal("Sam's last-second revive", MainViewModel.DetailsOf(e, null, Games, Array.Empty<string>(), null).Title);
    }

    [Theory]
    [InlineData("Clip 2026-12-28 21-14-03", true)]
    [InlineData("Warframe 2026-12-28 21-14-03", true)]
    [InlineData("Destiny 2 2026-12-28 21-14-03 (2)", true)]
    [InlineData("Triple kill on the bridge", false)]
    public void AutomaticNamesAreNoTitle(string stem, bool automatic) => Assert.Equal(automatic, MainViewModel.IsAutomaticName(stem));

    [Theory]
    [InlineData("Sam's clutch", "Sam", true)]
    [InlineData("clutch with sam", "Sam", true)]
    [InlineData("Same again", "Sam", false)]
    [InlineData("Alex skratt", "Alex", true)]
    [InlineData("Åsas räddning", "Åsa", true)]
    public void TitlesThatNameAFriendAreFound(string title, string friend, bool names) => Assert.Equal(names, MainViewModel.Names(title, friend));

    [Fact]
    public void SteamAppIdOnlyWhenCertain()
    {
        var done = new[] { "clip_1085660_20261228_211403", "clip_230410_20261228_220000", "clip_570_20261228_220000" };
        Assert.Equal(1085660, RecorderService.SteamAppId(done, "/v/Destiny 2 2026-12-28 21-14-03.mp4"));
        Assert.Null(RecorderService.SteamAppId(done, "/v/Warframe 2026-12-28 22-00-00.mp4")); // two games that second
        Assert.Null(RecorderService.SteamAppId(done, "/v/My clip.mp4"));
    }
}

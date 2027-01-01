using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cnema.Models;

namespace Cnema.Services;

/// <summary>The Lightcone server Savefile is connected to. The key is not here: it's in <see cref="SecretStore"/>.</summary>
public sealed class LightconeConnection
{
    /// <summary>As typed, scheme and port included: "http://lumen:8650".</summary>
    public string Address { get; set; } = "";
    public string Server { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string AccountName { get; set; } = "";
    /// <summary>The server refused the key (it was taken away in Lightcone): connect again before anything is sent.</summary>
    public bool Revoked { get; set; }
    /// <summary>Disconnected on purpose. The rest is kept so the same place is recognised when it's connected again.</summary>
    public bool SignedOut { get; set; }
    /// <summary>What the server said it can do, last time it was asked; null when it hasn't been asked yet.</summary>
    public bool? PrivateClips { get; set; }
    public bool? Screenshots { get; set; }
}

/// <summary>
/// What one library video looked like when it was sent (or queued), and where it is on the server. The server may convert
/// it and throw the sent file away, so a sent mark never means there's a copy: nothing may be deleted here because of it.
/// </summary>
public sealed class LightconeClip
{
    /// <summary>Savefile's own id for the clip: sending it again can never make a second copy.</summary>
    public string ClientId { get; set; } = "";
    /// <summary>The file here, as it was sent. Never the size in the server's answer: that's of what it keeps.</summary>
    public long Size { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public string? UploadId { get; set; }
    public string? ClipId { get; set; }
    /// <summary>A path on the server, such as /clips/…; joined to the address when it's opened.</summary>
    public string? ClipUrl { get; set; }
    public DateTime? SentUtc { get; set; }
    /// <summary>Only the sender sees it. A hint: it can be changed in Lightcone too.</summary>
    public bool Private { get; set; }
}

public enum LightconeSendState { Waiting, Sending, Sent, Failed }

/// <summary>One clip or screenshot on its way to Lightcone. Kept in lightcone.json, so it carries on after a restart.</summary>
public sealed class LightconeSend
{
    public string ClientId { get; set; } = "";
    /// <summary>The library video: where the title, game and tags come from.</summary>
    public string SourcePath { get; set; } = "";
    /// <summary>The file that's sent: the video itself, or the edited version made for it.</summary>
    public string FilePath { get; set; } = "";
    public bool IsEdit { get; set; }
    /// <summary>Sent by "Send new clips automatically": nobody has seen its title.</summary>
    public bool Automatic { get; set; }
    /// <summary>What the list calls it.</summary>
    public string Name { get; set; } = "";
    /// <summary>The title the person saw when they sent it.</summary>
    public string? ShownTitle { get; set; }
    /// <summary>What the person wrote with it; null for nothing.</summary>
    public string? Caption { get; set; }
    /// <summary>Only the person who sends it will see it.</summary>
    public bool Private { get; set; }
    /// <summary>It was there as private and the person picked Public this time.</summary>
    public bool Publish { get; set; }
    /// <summary>An upload of it may have begun before, with another caption.</summary>
    public bool Again { get; set; }
    /// <summary>How often the caption or Private was changed after Send, and how many of those the server knows.</summary>
    public int Edits { get; set; }
    public int Told { get; set; }
    /// <summary>The game a screenshot was taken in. A clip's is looked up when its upload starts.</summary>
    public string? Game { get; set; }
    public DateTime CapturedUtc { get; set; }
    public DateTime AddedUtc { get; set; }
    public long Size { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public string? UploadId { get; set; }
    public int ChunkBytes { get; set; }
    public long Offset { get; set; }
    public LightconeSendState State { get; set; }
    /// <summary>Why it failed, or why it's waiting; null when there's nothing to say.</summary>
    public string? Note { get; set; }
    public string? ClipId { get; set; }
    public string? ClipUrl { get; set; }

    [JsonIgnore] public bool IsPicture => LightconeService.IsPicture(FilePath);
    [JsonIgnore] internal CancellationTokenSource? Cts;
    [JsonIgnore] internal bool Removed;
    /// <summary>Internal errors in a row for this very clip.</summary>
    [JsonIgnore] internal int Faults;
    [JsonIgnore] public bool IsPending => State is LightconeSendState.Waiting or LightconeSendState.Sending;
}

public sealed class LightconeStateFile
{
    public LightconeConnection? Connection { get; set; }
    public Dictionary<string, LightconeClip> Clips { get; set; } = new();
    public List<LightconeSend> Queue { get; set; } = new();
}

/// <summary>What Lightcone is told about a clip. Friends, notes, transcripts, voices and screen text never are.</summary>
public sealed record LightconeDetails(string? Title, string? Game, int? SteamAppId, DateTime? CapturedUtc, IReadOnlyList<string> Tags);

public sealed record LightconeStatus(bool Enabled, string Account, long MaxBytes, long FreeBytes, bool PrivateClips, bool Screenshots);

/// <summary>A post as it is in Lightcone now.</summary>
public sealed record LightconePosted(string Caption, bool Private);

/// <summary>
/// Sends clips and screenshots to the person's own Lightcone server, one at a time in the background. Uploads go in
/// pieces and continue where they were after a dropped connection or a restart. The only address used is the one typed
/// in, and nothing is ever deleted there except an unfinished upload that was cancelled here, and a clip meant to be
/// private that the server just made public.
/// </summary>
public sealed class LightconeService
{
    public const string SecretName = "lightcone-key";
    /// <summary>The longest caption, counted like the server does (string.Length).</summary>
    public const int MaxCaption = 2000;
    private const int DefaultChunk = 16 * 1024 * 1024;
    private const int MostFaults = 6;
    private const int MaxChunk = 64 * 1024 * 1024;

    /// <summary>The server refused what was asked; trying again as it is won't help.</summary>
    public class RefusedException(string message, int status = 0) : Exception(message) { public int Status { get; } = status; }
    /// <summary>The key no longer works.</summary>
    public sealed class KeyException(string message) : RefusedException(message, 401);
    /// <summary>The server can't be reached or is busy: worth another try in a while.</summary>
    public sealed class RetryException(string message, int status = 0) : Exception(message) { public int Status { get; } = status; }
    private sealed class FileChangedException : Exception;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _file;
    private readonly string _editsDir;
    private readonly Func<string?> _readKey;
    private readonly Func<string?, bool> _writeKey;
    private readonly HttpClient _http;
    private readonly object _lock = new();
    private readonly LightconeStateFile _state;
    /// <summary>The key while Savefile runs, also when the system keychain wouldn't take it.</summary>
    private string? _key;
    private bool _keyMissing;

    /// <summary>The longest pause between tries, and the first one (doubled each time).</summary>
    internal TimeSpan FirstPause { get; set; } = TimeSpan.FromSeconds(2);
    internal TimeSpan LongestPause { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>No byte moved for this long: the connection is dead.</summary>
    internal TimeSpan StallLimit { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>How long a missing file may take to turn up again (a rename under way).</summary>
    internal TimeSpan MissingLimit { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Looks up a clip's title, game and tags when its upload starts.</summary>
    public Func<LightconeSend, CancellationToken, Task<LightconeDetails>>? DetailsFor { get; set; }

    /// <summary>One send moved on or changed state. Raised on any thread.</summary>
    public event Action<LightconeSend>? Changed;
    /// <summary>The list or the connection changed. Raised on any thread.</summary>
    public event Action? ListChanged;

    public LightconeService() : this(AppPaths.DataDir, () => SecretStore.Get(SecretName), k => SecretStore.Set(SecretName, k)) { }

    internal LightconeService(string dataDir, Func<string?> readKey, Func<string?, bool> writeKey, HttpMessageHandler? handler = null)
    {
        _file = Path.Combine(dataDir, "lightcone.json");
        _editsDir = Path.Combine(dataDir, "lightcone-edits");
        _readKey = readKey;
        _writeKey = writeKey;
        // No redirects: the key must only ever go to the address the person typed.
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan, // each call has its own limit
            MaxResponseContentBufferSize = 1024 * 1024,
        };
        _state = JsonStore.Load<LightconeStateFile>(_file);
        var clips = new Dictionary<string, LightconeClip>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in _state.Clips) clips.TryAdd(k, v);
        _state.Clips = clips;
        _state.Queue.RemoveAll(s => s.State == LightconeSendState.Sent);
        foreach (var s in _state.Queue.Where(s => s.State == LightconeSendState.Sending)) s.State = LightconeSendState.Waiting;
        DropOldEdits();
    }

    // ---------- what's known ----------

    public LightconeConnection? Connection { get { lock (_lock) return _state.Connection; } }
    /// <summary>Connected, and as far as we know the key works.</summary>
    public bool IsConnected { get { lock (_lock) return _state.Connection is { Revoked: false } && !_keyMissing; } }
    public IReadOnlyList<LightconeSend> Sends { get { lock (_lock) return _state.Queue.ToList(); } }

    public static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".avif" or ".bmp";

    /// <summary>A caption as it's sent: trimmed, with plain line breaks, never too long. Null when there's nothing in it.</summary>
    public static string? CleanCaption(string? typed)
    {
        var text = (typed ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length > MaxCaption) text = text[..(char.IsHighSurrogate(text[MaxCaption - 1]) ? MaxCaption - 1 : MaxCaption)].TrimEnd();
        return text.Length == 0 ? null : text;
    }

    private LightconeClip? Known(string path, long size, DateTime modifiedUtc) =>
        _state.Clips.TryGetValue(path, out var c) && c.Size == size && c.ModifiedUtc == modifiedUtc ? c : null;
    private LightconeClip? Known(VideoEntry e) => Known(e.Path, e.Size, e.ModifiedUtc);

    /// <summary>True when this exact file (same size and date) is in Lightcone.</summary>
    public bool IsSent(VideoEntry e) => SentAs(e) is not null;

    /// <summary>What's known about this exact file in Lightcone; null when it isn't there.</summary>
    public LightconeClip? SentAs(VideoEntry e) { lock (_lock) return Known(e) is { SentUtc: not null } c ? c : null; }

    /// <summary>The sent clip's page, or null.</summary>
    public string? LinkFor(VideoEntry e) { lock (_lock) return Known(e) is { SentUtc: not null } c ? Link(c.ClipUrl) : null; }
    public string? LinkFor(LightconeSend s) { lock (_lock) return s.State == LightconeSendState.Sent ? Link(s.ClipUrl) : null; }

    /// <summary>The clip's path on the server joined to the address, so it can only lead to that server.</summary>
    private string? Link(string? url) => _state.Connection is { } c && url is { Length: > 0 } ? c.Address + "/" + url.TrimStart('/') : null;

    /// <summary>The unfinished or failed send of this very video (not of an edited version), or null.</summary>
    public LightconeSend? SendOf(string path)
    {
        lock (_lock) return _state.Queue.LastOrDefault(s => !s.IsEdit && s.State != LightconeSendState.Sent && Same(s.FilePath, path));
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A video renamed or moved in Savefile keeps its sent mark, and a send under way carries on.</summary>
    public void Moved(string from, string to)
    {
        lock (_lock)
        {
            var any = false;
            if (_state.Clips.Remove(from, out var c)) { _state.Clips[to] = c; any = true; }
            foreach (var s in _state.Queue)
            {
                if (Same(s.SourcePath, from)) { s.SourcePath = to; any = true; }
                if (Same(s.FilePath, from)) { s.FilePath = to; any = true; }
            }
            if (!any) return;
            Save();
        }
    }

    private void Save()
    {
        lock (_lock)
        {
            try { JsonStore.Save(_file, _state); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Lightcone: couldn't save the list: {ex.Message}"); }
        }
    }

    // ---------- connection ----------

    /// <summary>
    /// The address as it's used: what was typed, without a slash at the end. Only a missing "http://" is filled in.
    /// Null when it isn't an address.
    /// </summary>
    public static string? CleanAddress(string typed)
    {
        var text = typed.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) return null;
        return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}".TrimEnd('/');
    }

    /// <summary>What's missing before Savefile can connect, in words; null when nothing is.</summary>
    public static string? Problem(string address, string code)
    {
        if (CleanAddress(address) is null) return T("Type your Lightcone server's address, such as http://192.168.1.20:8650.");
        if (code.Trim().Length == 0) return T("Type the code from Lightcone.");
        return null;
    }

    private sealed record ConnectAnswer(string? Key, string? Server, AccountAnswer? Account);
    private sealed record AccountAnswer(string? Id, string? Name);
    private sealed record StatusAnswer(bool? Enabled, AccountAnswer? Account, long MaxBytes, long FreeBytes, bool? PrivateClips, bool? Screenshots);
    private sealed record UploadAnswer(string? Id, long Offset, int ChunkBytes, ClipAnswer? Clip);
    private sealed record ClipAnswer(string? Id, string? Url, bool? Private, string? Description, string? State);

    /// <summary>
    /// Trades the one-time code for a key. Null when it worked; otherwise what went wrong. <paramref name="keyKept"/>
    /// is told whether the key could be stored for next time.
    /// </summary>
    public async Task<string?> ConnectAsync(string typedAddress, string code, Action<bool>? keyKept = null, CancellationToken ct = default)
    {
        if (Problem(typedAddress, code) is { } problem) return problem;
        var address = CleanAddress(typedAddress)!;
        ConnectAnswer answer;
        try
        {
            answer = await CallAsync<ConnectAnswer>(address, null, HttpMethod.Post, "/api/clips/connect",
                new { code = new string(code.Where(c => !char.IsWhiteSpace(c)).ToArray()), app = "Savefile", deviceName = Environment.MachineName }, ct);
        }
        catch (RefusedException ex) when (ex.Status == 404)
        {
            return T("There's no Lightcone server that takes clips at that address. It needs Lightcone Server 0.1.0-test.10 or newer.");
        }
        catch (Exception ex) when (ex is RefusedException or RetryException) { return ex.Message; }
        if (answer.Key is not { Length: > 0 } key || key.Any(c => c is < '!' or > '~')) return NotLightcone;

        var account = answer.Account?.Id ?? "";
        lock (_lock)
        {
            var before = _state.Connection;
            // Another account or server: the sent marks were for the old one.
            var same = before is not null && (account.Length > 0 ? before.AccountId == account : before.Address == address);
            if (before is not null && !same) _state.Clips.Clear();
            _state.Connection = new LightconeConnection
            {
                Address = address, Server = answer.Server ?? "Lightcone", AccountId = account, AccountName = answer.Account?.Name ?? "",
            };
            // An upload begun with the old key belongs to that key; the clip's own id finds it again if it can be continued.
            foreach (var s in _state.Queue) { s.UploadId = null; s.Offset = 0; if (s.State == LightconeSendState.Waiting) s.Note = null; }
            _key = key;
            _keyMissing = false;
            Save();
        }
        var kept = await Task.Run(() => _writeKey(key), CancellationToken.None);
        if (!kept) Log.Warn("Lightcone: the key couldn't be stored");
        keyKept?.Invoke(kept);
        Log.Info("Lightcone: connected");
        ListChanged?.Invoke();
        Start();
        return null;
    }

    /// <summary>Asks the server whether the key works and clips are on. Throws <see cref="RefusedException"/> or <see cref="RetryException"/>.</summary>
    public async Task<LightconeStatus> CheckAsync(CancellationToken ct = default)
    {
        var a = await CallAsync<StatusAnswer>(HttpMethod.Get, "/api/clips/connection", null, ct);
        if (a.Enabled is not { } enabled) throw new RefusedException(NotLightcone);
        var news = false;
        var status = new LightconeStatus(enabled, a.Account?.Name ?? "", a.MaxBytes, a.FreeBytes, a.PrivateClips == true, a.Screenshots == true);
        lock (_lock)
            if (_state.Connection is { } c && (c.PrivateClips != status.PrivateClips || c.Screenshots != status.Screenshots))
            {
                (c.PrivateClips, c.Screenshots) = (status.PrivateClips, status.Screenshots);
                news = true;
                Save();
            }
        if (news) ListChanged?.Invoke();
        return status;
    }

    /// <summary>Checks the connection and says how it went, with the space left on the clips drive.</summary>
    public async Task<(bool Ok, string Text)> TestAsync(CancellationToken ct = default)
    {
        try
        {
            var s = await CheckAsync(ct);
            return s.Enabled
                ? (true, F("Connected. {0} free for clips.", ViewModels.VideoItemViewModel.FormatSize(s.FreeBytes)))
                : (false, ClipsOff);
        }
        catch (Exception ex) when (ex is RefusedException or RetryException) { return (false, ex.Message); }
    }

    /// <summary>Forgets the server and the key, and drops what was still waiting. Clips in Lightcone stay there.</summary>
    public async Task DisconnectAsync()
    {
        await StopAsync();
        // Unfinished uploads are cancelled on the server too, but a server that's away doesn't hold this up.
        await Task.WhenAny(Task.WhenAll(Sends.Select(RemoveCoreAsync).ToList()), Task.Delay(TimeSpan.FromSeconds(5)));
        lock (_lock)
        {
            // Address and account stay, so connecting to the same place again finds its sent marks.
            if (_state.Connection is { } c) c.Revoked = c.SignedOut = true;
            _key = null;
            Save();
        }
        await Task.Run(() => _writeKey(null));
        Log.Info("Lightcone: disconnected");
        ListChanged?.Invoke();
    }

    // ---------- the queue ----------

    /// <summary>Queues a library video. One that's already on its way isn't queued twice (null).</summary>
    public LightconeSend? Send(VideoEntry e, string name, string? shownTitle, bool automatic = false, string? caption = null, bool isPrivate = false) =>
        Queue(e.Path, e.Size, e.ModifiedUtc, new LightconeSend { Name = name, ShownTitle = shownTitle, Automatic = automatic, Caption = CleanCaption(caption), Private = isPrivate });

    /// <summary>Queues a screenshot, or any other file that isn't in the library.</summary>
    public LightconeSend? SendFile(string path, long size, DateTime modifiedUtc, string name, string? game, string? caption = null, bool isPrivate = false) =>
        Queue(path, size, modifiedUtc, new LightconeSend { Name = name, Game = string.IsNullOrWhiteSpace(game) ? null : game, Caption = CleanCaption(caption), Private = isPrivate });

    private LightconeSend? Queue(string path, long size, DateTime modifiedUtc, LightconeSend send)
    {
        lock (_lock)
        {
            if (_state.Queue.Any(s => !s.IsEdit && s.IsPending && Same(s.FilePath, path))) return null;
            _state.Queue.RemoveAll(s => !s.IsEdit && Same(s.FilePath, path)); // an earlier try, or an earlier send
            if (Known(path, size, modifiedUtc) is not { } clip)
                _state.Clips[path] = clip = new LightconeClip { ClientId = NewId(), Size = size, ModifiedUtc = modifiedUtc };
            send.ClientId = clip.ClientId;
            send.SourcePath = send.FilePath = path;
            send.CapturedUtc = send.ModifiedUtc = modifiedUtc;
            send.AddedUtc = DateTime.UtcNow;
            send.Size = size;
            // An upload begun earlier isn't picked up by its id: asking to start with the same clip id finds it too,
            // and tells the server this time's caption and Private.
            send.Again = clip.UploadId is not null;
            send.Publish = !send.Private && clip is { SentUtc: not null, Private: true };
            _state.Queue.Add(send);
            Save();
        }
        ListChanged?.Invoke();
        Start();
        return send;
    }

    /// <summary>Queues an edited version (made with <see cref="NewEditFile"/>) as a clip of its own.</summary>
    public LightconeSend SendEdit(VideoEntry source, string file, string name, string? shownTitle, string? caption = null, bool isPrivate = false)
    {
        var info = new FileInfo(file);
        var send = new LightconeSend
        {
            ClientId = NewId(), SourcePath = source.Path, FilePath = file, IsEdit = true, Name = name, ShownTitle = shownTitle,
            CapturedUtc = source.ModifiedUtc, AddedUtc = DateTime.UtcNow, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc,
            Caption = CleanCaption(caption), Private = isPrivate,
        };
        lock (_lock) { _state.Queue.Add(send); Save(); }
        ListChanged?.Invoke();
        Start();
        return send;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    /// <summary>Where to make an edited version: Savefile's own folder, since it has to survive a restart until it's sent.</summary>
    public string NewEditFile(string name, string extension)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { ':', '*', '?', '"', '<', '>', '|', '/', '\\' }).ToHashSet();
        var clean = new string(name.Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        if (clean.Length > 80) clean = clean[..80].Trim();
        if (clean.Length > 0 && char.IsHighSurrogate(clean[^1])) clean = clean[..^1];
        var dir = Path.Combine(_editsDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, (clean.Length == 0 ? "Clip" : clean) + extension);
    }

    /// <summary>Deletes an edited version that's been sent or isn't wanted. Only ever inside Savefile's own folder.</summary>
    public void DropEditFile(string file)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(file));
            if (dir is not null && Same(Path.GetDirectoryName(dir) ?? "", Path.GetFullPath(_editsDir)) && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Lightcone: an edited version couldn't be deleted yet: {ex.Message}"); }
    }

    /// <summary>At start: edited versions nothing is waiting for (Savefile closed while one was being made).</summary>
    private void DropOldEdits()
    {
        try
        {
            if (!Directory.Exists(_editsDir)) return;
            var wanted = _state.Queue.Where(s => s.IsEdit).Select(s => Path.GetDirectoryName(s.FilePath) ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.EnumerateDirectories(_editsDir).Where(d => !wanted.Contains(d)).ToList()) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Lightcone: tidying up edited versions: {ex.Message}"); }
    }

    /// <summary>
    /// Another caption or visibility for something that's still on its way; the server hears it with the next piece.
    /// False when it got there meanwhile: <see cref="ChangeAsync"/> is the way then.
    /// </summary>
    public bool ChangePending(LightconeSend send, string? caption, bool isPrivate)
    {
        lock (_lock)
        {
            if (send.Removed || send.State == LightconeSendState.Sent) return false;
            send.Caption = CleanCaption(caption);
            send.Private = isPrivate;
            send.Edits++;
            Save();
        }
        Changed?.Invoke(send);
        return true;
    }

    // ---------- afterwards ----------

    /// <summary>The post as it is now; it may have been changed in Lightcone.</summary>
    public Task<LightconePosted> LookAsync(string clipId, CancellationToken ct = default) => ChangeAsync(clipId, null, null, ct);

    /// <summary>Changes a sent post: the caption ("" removes it), who sees it, or both. Null leaves a field as it is.</summary>
    public async Task<LightconePosted> ChangeAsync(string clipId, string? caption, bool? isPrivate, CancellationToken ct = default)
    {
        var now = await ChangeClipAsync(clipId, caption is null ? null : CleanCaption(caption) ?? "", isPrivate, ct);
        if (isPrivate == true && now.Private != true) throw new RefusedException(NoPrivate);
        var post = new LightconePosted(now.Description ?? "", now.Private == true);
        lock (_lock)
        {
            foreach (var c in _state.Clips.Values.Where(c => c.ClipId == clipId)) c.Private = post.Private;
            foreach (var s in _state.Queue.Where(s => s.State == LightconeSendState.Sent && s.ClipId == clipId)) (s.Caption, s.Private) = (now.Description, post.Private);
            Save();
        }
        ListChanged?.Invoke();
        return post;
    }

    private Task<ClipAnswer> ChangeClipAsync(string clipId, string? caption, bool? isPrivate, CancellationToken ct) =>
        CallAsync<ClipAnswer>(HttpMethod.Patch, ClipPath(clipId), new { description = caption, @private = isPrivate }, ct);

    private static string ClipPath(string id) => "/api/clips/" + Uri.EscapeDataString(id);

    /// <summary>Tries a failed send again, or one that's waiting for its next try right away.</summary>
    public void Retry(LightconeSend send)
    {
        lock (_lock)
        {
            if (send.State == LightconeSendState.Failed) { send.State = LightconeSendState.Waiting; send.Note = null; Save(); }
            _wake?.TrySetResult();
        }
        Changed?.Invoke(send);
        ListChanged?.Invoke();
        Start();
    }

    /// <summary>Takes a send off the list: stops it when it's under way, and tells the server to drop the unfinished upload.</summary>
    public void Remove(LightconeSend send) => _ = RemoveCoreAsync(send);

    private async Task RemoveCoreAsync(LightconeSend send)
    {
        string? upload;
        lock (_lock)
        {
            if (!_state.Queue.Remove(send)) return;
            send.Removed = true;
            send.Cts?.Cancel();
            upload = send.State == LightconeSendState.Sent ? null : send.UploadId;
            if (!send.IsEdit && _state.Clips.TryGetValue(send.FilePath, out var c) && c.ClientId == send.ClientId) c.UploadId = null;
            Save();
        }
        ListChanged?.Invoke();
        Changed?.Invoke(send);
        if (send.IsEdit) DropEditFile(send.FilePath);
        if (upload is not null) await CancelUploadAsync(upload);
    }

    private async Task CancelUploadAsync(string upload)
    {
        try { await CallAsync<JsonElement?>(HttpMethod.Delete, UploadPath(upload), null, CancellationToken.None); }
        catch (Exception ex) when (ex is RefusedException or RetryException) { Log.Info($"Lightcone: the unfinished upload stays for the server to clear: {ex.Message}"); }
    }

    public void ClearFinished()
    {
        lock (_lock) { _state.Queue.RemoveAll(s => s.State == LightconeSendState.Sent); Save(); }
        ListChanged?.Invoke();
    }

    private Task _run = Task.CompletedTask;
    private CancellationTokenSource? _runCts;
    private bool _busy;
    private TaskCompletionSource? _wake;

    /// <summary>Sends what's waiting, when there's a connection. Does nothing when it's already at it.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (!_enabled || _busy || !IsConnected || !_state.Queue.Any(s => s.State == LightconeSendState.Waiting)) return;
            _busy = true;
            var cts = _runCts = new CancellationTokenSource();
            var before = _run; // one being stopped finishes first
            _run = Task.Run(async () => { await before; await RunAsync(cts); });
        }
    }

    private bool _enabled;
    /// <summary>The Settings switch. Off: what's waiting stays waiting.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            if (value) Start(); else _ = StopAsync();
        }
    }

    /// <summary>Stops sending; what isn't finished carries on at the next start.</summary>
    public Task StopAsync()
    {
        lock (_lock)
        {
            _runCts?.Cancel();
            _runCts = null;
            _busy = false;
            return _run;
        }
    }

    private async Task RunAsync(CancellationTokenSource run)
    {
        var ct = run.Token;
        var pause = FirstPause;
        LightconeStatus? status = null;
        using var awake = PlatformShell.StayAwake("Sending to Lightcone");
        while (true)
        {
            LightconeSend? send;
            CancellationTokenSource? own;
            lock (_lock)
            {
                send = ct.IsCancellationRequested ? null : _state.Queue.FirstOrDefault(s => s.State == LightconeSendState.Waiting);
                if (send is null)
                {
                    if (ReferenceEquals(_runCts, run)) { _busy = false; _runCts = null; }
                    return;
                }
                own = send.Cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                send.State = LightconeSendState.Sending;
                send.Note = null;
            }
            Raise(send);
            var from = send.Offset;
            string? waitFor = null;
            var stop = false;
            try
            {
                if (status is not { Enabled: true })
                {
                    status = await CheckAsync(own.Token);
                    if (!status.Enabled) throw new RefusedException(ClipsOff);
                }
                if (send.IsPicture && !status.Screenshots) throw new RefusedException(NoScreenshots);
                if (send.Private && !status.PrivateClips) throw new RefusedException(NoPrivate);
                await SendOneAsync(send, own.Token);
                pause = FirstPause;
            }
            catch (OperationCanceledException)
            {
                // Stopped (carries on next time) or taken off the list.
                lock (_lock) if (send.State == LightconeSendState.Sending) send.State = LightconeSendState.Waiting;
            }
            catch (KeyException ex)
            {
                lock (_lock)
                {
                    if (_state.Connection is { } c && !_keyMissing) c.Revoked = true;
                    send.State = LightconeSendState.Waiting;
                    send.Note = ex.Message;
                    Save();
                }
                Log.Warn("Lightcone: the key was refused; waiting to be connected again");
                stop = true;
            }
            catch (RetryException ex) when (ex.Status == 500 && send.Offset <= from && ++send.Faults >= MostFaults)
            {
                Fail(send, ex.Message); // the server keeps breaking on this one: don't hold up the others
                send.Faults = 0;
            }
            catch (RetryException ex)
            {
                if (send.Offset > from) pause = FirstPause; // it got somewhere: start counting afresh
                waitFor = ex.Message;
                lock (_lock) { send.State = LightconeSendState.Waiting; send.Note = $"{ex.Message} {NextTry(pause)}"; }
            }
            catch (RefusedException ex) { Fail(send, ex.Message); }
            catch (Exception ex)
            {
                Log.Warn($"Lightcone: {ex.GetType().Name}: {ex.Message}");
                Fail(send, ex.Message);
            }
            finally
            {
                lock (_lock) send.Cts = null;
                own.Dispose();
            }
            Raise(send);
            if (stop)
            {
                lock (_lock) if (ReferenceEquals(_runCts, run)) { _busy = false; _runCts = null; }
                ListChanged?.Invoke();
                return;
            }
            if (waitFor is null) continue;
            Log.Info($"Lightcone: {waitFor} Next try in {pause.TotalSeconds:0} s");
            TaskCompletionSource wake;
            lock (_lock) wake = _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await Task.WhenAny(Task.Delay(pause, ct), wake.Task);
            pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, LongestPause.Ticks));
            status = null;
        }
    }

    private static string NextTry(TimeSpan pause) => pause.TotalSeconds < 60
        ? F("Trying again in {0} s.", Math.Max(1, (int)pause.TotalSeconds))
        : F("Trying again in {0} min.", (int)Math.Round(pause.TotalMinutes));

    private void Fail(LightconeSend send, string why)
    {
        lock (_lock) { send.State = LightconeSendState.Failed; send.Note = why; Save(); }
    }

    private void Raise(LightconeSend send) { if (!send.Removed) Changed?.Invoke(send); }

    private static string UploadPath(string id) => "/api/clips/uploads/" + Uri.EscapeDataString(id);

    private async Task SendOneAsync(LightconeSend send, CancellationToken ct)
    {
        for (var round = 0; round < 4; round++)
        {
            var info = await FileOfAsync(send, ct);
            if (info.Length != send.Size || info.LastWriteTimeUtc != send.ModifiedUtc) await NewFileAsync(send, info);
            if (info.Length == 0) throw new RefusedException(T("The file is empty."));
            try
            {
                if (await UploadAsync(send, ct)) return;
            }
            catch (FileChangedException) { /* saved again meanwhile: from the start, as a new clip */ }
        }
        throw new RetryException(T("The upload keeps starting over."));
    }

    /// <summary>The file to send. A rename or move takes a moment to be told to us, so a missing file gets a few seconds.</summary>
    private async Task<FileInfo> FileOfAsync(LightconeSend send, CancellationToken ct)
    {
        var until = DateTime.UtcNow + MissingLimit;
        while (true)
        {
            string path;
            lock (_lock) path = send.FilePath;
            var info = new FileInfo(path);
            if (info.Exists) return info;
            if (DateTime.UtcNow >= until)
                throw new RefusedException(BinService.DriveMissing(path) ? 
                    send.IsPicture ? T("The drive the screenshot is on isn't connected.") : T("The drive the video is on isn't connected.")
                    : send.IsPicture ? T("The screenshot isn't there any more.") : T("The video isn't there any more."));
            await Task.Delay(250, ct);
        }
    }

    /// <summary>The file isn't the one that was queued any more: it's a new clip, with a new id.</summary>
    private async Task NewFileAsync(LightconeSend send, FileInfo info)
    {
        string? old;
        lock (_lock)
        {
            old = send.UploadId;
            send.ClientId = NewId();
            send.Size = info.Length;
            send.ModifiedUtc = info.LastWriteTimeUtc;
            send.UploadId = null;
            send.Offset = 0;
            if (!send.IsEdit) _state.Clips[send.FilePath] = new LightconeClip { ClientId = send.ClientId, Size = send.Size, ModifiedUtc = send.ModifiedUtc };
            Save();
        }
        if (old is not null) await CancelUploadAsync(old);
    }

    /// <summary>One go at the whole upload, from wherever the server is. False: the server forgot it, start over.</summary>
    private async Task<bool> UploadAsync(LightconeSend send, CancellationToken ct)
    {
        UploadAnswer at;
        var already = false; // it was there before this upload
        if (send.UploadId is { } known && send.Edits == send.Told)
        {
            try { at = await CallAsync<UploadAnswer>(HttpMethod.Get, UploadPath(known), null, ct); }
            catch (RefusedException ex) when (ex.Status == 404) { Forget(send); return false; }
        }
        else
        {
            at = await StartAsync(send, ct);
            already = at.Clip is not null;
            if (at.Clip is null)
            {
                if (at.Id is not { Length: > 0 }) throw new RefusedException(NotLightcone);
                lock (_lock)
                {
                    send.UploadId = at.Id;
                    send.ChunkBytes = at.ChunkBytes;
                    if (!send.IsEdit && _state.Clips.TryGetValue(send.FilePath, out var c) && c.ClientId == send.ClientId) c.UploadId = at.Id;
                    Save();
                }
            }
        }
        var id = send.UploadId;
        var stuck = 0;
        while (at.Clip is null)
        {
            ct.ThrowIfCancellationRequested();
            // The server's number counts, whatever we expected; one that can't be right means starting over.
            var offset = at.Offset;
            if (offset < 0 || offset > send.Size) { Forget(send); await CancelUploadAsync(id!); return false; }
            Progress(send, offset);
            if (offset == send.Size)
            {
                // Everything is there but it hasn't said so: asking to start again answers with the clip.
                Forget(send);
                return false;
            }
            if (send.Edits != send.Told)
            {
                // Another caption or visibility meanwhile: starting again with the same id tells the server and carries on.
                at = await StartAsync(send, ct);
                if (at.Clip is not null) { already = true; break; }
                if (at.Id != id) { Forget(send); return false; }
                continue;
            }
            var info = await FileOfAsync(send, ct);
            if (info.Length != send.Size || info.LastWriteTimeUtc != send.ModifiedUtc) throw new FileChangedException();
            var chunk = send.ChunkBytes is > 0 and <= MaxChunk ? send.ChunkBytes : DefaultChunk;
            var piece = await ReadPieceAsync(info.FullName, offset, (int)Math.Min(chunk, send.Size - offset), ct);
            try
            {
                at = await PatchAsync($"{UploadPath(id!)}?offset={offset}", piece, sent => Progress(send, offset + sent), offset + piece.Length >= send.Size, ct);
            }
            catch (RefusedException ex) when (ex.Status == 404) { Forget(send); return false; }
            catch (RefusedException ex) when (ex.Status is >= 200 and < 300) { throw new RetryException(ex.Message); } // cut short, or a sign-in page in between
            catch (RefusedException ex) when (ex.Status is 409 or 416 && stuck < 3)
            {
                at = await CallAsync<UploadAnswer>(HttpMethod.Get, UploadPath(id!), null, ct);
            }
            stuck = at.Offset > offset ? 0 : stuck + 1;
            if (at.Clip is null && stuck > 3) throw new RetryException(T("Lightcone isn't taking the next piece."));
        }
        var clip = at.Clip;
        do clip = await SettleAsync(send, clip, already, ct); while (!Done(send, clip));
        return true;
    }

    /// <summary>Starts the upload, or finds the one with the same clip id, and tells the server about the post.</summary>
    private async Task<UploadAnswer> StartAsync(LightconeSend send, CancellationToken ct)
    {
        var d = send.IsPicture || DetailsFor is null
            ? new LightconeDetails(send.ShownTitle, send.Game, null, send.CapturedUtc, Array.Empty<string>()) : await DetailsFor(send, ct);
        string name;
        string? caption;
        bool isPrivate;
        int edits;
        lock (_lock) (name, caption, isPrivate, edits) = (Path.GetFileName(send.FilePath), send.Caption, send.Private, send.Edits);
        var at = await CallAsync<UploadAnswer>(HttpMethod.Post, "/api/clips/uploads", new
        {
            clientId = send.ClientId,
            fileName = name,
            size = send.Size,
            title = d.Title,
            description = caption ?? (send.Again || edits > 0 ? "" : null), // "" takes away one sent earlier
            game = d.Game is null ? null : new { name = d.Game, steamAppId = d.SteamAppId },
            capturedAt = d.CapturedUtc?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            tags = d.Tags,
            @private = isPrivate,
        }, ct);
        // A clip that's there already keeps its own; SettleAsync sees to that.
        if (at.Clip is null) lock (_lock) { send.Told = edits; Save(); }
        return at;
    }

    /// <summary>Makes the clip that's there what the person asked for: the caption and, above all, Private.</summary>
    private async Task<ClipAnswer> SettleAsync(LightconeSend send, ClipAnswer clip, bool already, CancellationToken ct)
    {
        if (clip.State == "failed") throw new RefusedException(send.IsPicture ? T("Lightcone couldn't read the picture.") : T("Lightcone couldn't read the video."));
        string? caption;
        bool isPrivate, changed, sentBefore;
        int edits;
        lock (_lock)
        {
            (caption, isPrivate, edits, changed) = (send.Caption, send.Private, send.Edits, send.Edits != send.Told);
            sentBefore = !send.IsEdit && _state.Clips.TryGetValue(send.FilePath, out var c) && c.ClientId == send.ClientId && c.SentUtc is not null;
        }
        if (clip.Id is { Length: > 0 } id)
        {
            if (isPrivate && clip.Private != true)
            {
                if (already || changed) clip = await ChangeClipAsync(id, null, true, ct);
                if (clip.Private != true)
                {
                    // The server doesn't know Private and shows it to everyone. One that was public before stays as it was.
                    if (!sentBefore) await CallAsync<JsonElement?>(HttpMethod.Delete, ClipPath(id), null, ct);
                    throw new RefusedException(NoPrivate);
                }
            }
            else if (!isPrivate && clip.Private == true && (changed || send.Publish)) clip = await ChangeClipAsync(id, null, false, ct);
            if ((already || changed) && (caption ?? "") != (clip.Description ?? "") && (caption is not null || changed))
                clip = await ChangeClipAsync(id, caption ?? "", null, ct);
        }
        lock (_lock) send.Told = edits;
        return clip;
    }

    private void Forget(LightconeSend send)
    {
        lock (_lock)
        {
            send.UploadId = null;
            send.Offset = 0;
            if (!send.IsEdit && _state.Clips.TryGetValue(send.FilePath, out var c) && c.ClientId == send.ClientId) c.UploadId = null;
            Save();
        }
    }

    private void Progress(LightconeSend send, long offset)
    {
        send.Offset = Math.Min(offset, send.Size);
        Raise(send);
    }

    /// <summary>False when the caption or visibility was changed at the last moment: the server has to hear that first.</summary>
    private bool Done(LightconeSend send, ClipAnswer clip)
    {
        lock (_lock)
        {
            if (send.Edits != send.Told) return false;
            send.Offset = send.Size;
            send.State = LightconeSendState.Sent;
            send.Note = null;
            send.ClipId = clip.Id;
            send.ClipUrl = clip.Url;
            send.Private = clip.Private == true;
            send.UploadId = null;
            if (!send.IsEdit)
                _state.Clips[send.FilePath] = new LightconeClip
                {
                    ClientId = send.ClientId, Size = send.Size, ModifiedUtc = send.ModifiedUtc, ClipId = clip.Id, ClipUrl = clip.Url, SentUtc = DateTime.UtcNow,
                    Private = send.Private,
                };
            Save();
        }
        if (send.IsEdit) DropEditFile(send.FilePath);
        Log.Info($"Lightcone: a {(send.IsPicture ? "screenshot" : "clip")} of {send.Size / 1_000_000} MB is there");
        return true;
    }

    private static async Task<byte[]> ReadPieceAsync(string path, long offset, int count, CancellationToken ct)
    {
        try
        {
            // Opened per piece and shared, so the video can be renamed, moved or deleted while it's being sent.
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous);
            fs.Seek(offset, SeekOrigin.Begin);
            var piece = new byte[count];
            await fs.ReadExactlyAsync(piece, ct);
            return piece;
        }
        catch (EndOfStreamException) { throw new FileChangedException(); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { throw new FileChangedException(); } // moved just now: look again
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new RefusedException(F(IsPicture(path) ? "The screenshot can't be read: {0}" : "The video can't be read: {0}", ex.Message)); }
    }

    // ---------- talking to the server ----------

    private static string NotLightcone => T("That address answered, but not like a Lightcone server.");
    private static string ClipsOff => T("Clips are turned off on that Lightcone server.");
    internal static string NoScreenshots => T("Update Lightcone Server to 1.1.0 to send screenshots.");
    internal static string NoPrivate => T("This Lightcone server can't keep posts private. Update Lightcone Server to 1.0.1 or newer, or post it as public.");
    private static string ConnectAgain => T("Lightcone no longer accepts Savefile's key. Connect again in Settings.");

    private async Task<(string Address, string Key)> SignInAsync()
    {
        string? key, address;
        lock (_lock) { key = _key; address = _state.Connection is { Revoked: false } c ? c.Address : null; }
        if (address is null) throw new KeyException(ConnectAgain);
        if (key is null && (key = await Task.Run(_readKey)) is null)
        {
            lock (_lock) _keyMissing = true; // not revoked: the keychain may just be locked today
            throw new KeyException(T("Savefile's Lightcone key isn't in the system keychain. Connect again in Settings."));
        }
        lock (_lock) _key ??= key;
        return (address, key);
    }

    private async Task<TAnswer> CallAsync<TAnswer>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var (address, key) = await SignInAsync();
        return await CallAsync<TAnswer>(address, key, method, path, body, ct);
    }

    private Task<TAnswer> CallAsync<TAnswer>(string address, string? key, HttpMethod method, string path, object? body, CancellationToken ct) =>
        RequestAsync<TAnswer>(address, key, method, path,
            body is null ? null : new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"), TimeSpan.FromSeconds(30), null, ct);

    private async Task<UploadAnswer> PatchAsync(string path, byte[] piece, Action<long> sent, bool last, CancellationToken ct)
    {
        var (address, key) = await SignInAsync();
        using var limit = new CancellationTokenSource(StallLimit);
        var content = new PieceContent(piece, n =>
        {
            // After the very last byte the server may need a while to put a big file in place.
            limit.CancelAfter(last && n == piece.Length ? StallLimit * 5 : StallLimit);
            sent(n);
        });
        return await RequestAsync<UploadAnswer>(address, key, HttpMethod.Patch, path, content, null, limit, ct);
    }

    private async Task<TAnswer> RequestAsync<TAnswer>(string address, string? key, HttpMethod method, string path, HttpContent? content,
        TimeSpan? timeout, CancellationTokenSource? limit, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, limit?.Token ?? CancellationToken.None);
        if (timeout is { } t) cts.CancelAfter(t);
        using var request = new HttpRequestMessage(method, address + path) { Content = content };
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        int status;
        string text;
        string? moved;
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token);
            status = (int)response.StatusCode;
            moved = response.Headers.Location?.ToString();
            text = await response.Content.ReadAsStringAsync(cts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            for (var inner = ex; inner is not null; inner = inner.InnerException)
                if (inner is AuthenticationException)
                    throw new RetryException(T("The server's security certificate isn't trusted on this computer."));
            Log.Info($"Lightcone: {ex.GetType().Name}: {ex.Message}");
            throw new RetryException(T("Can't reach the Lightcone server."));
        }

        if (status is >= 200 and < 300)
        {
            if (string.IsNullOrWhiteSpace(text) && default(TAnswer) is null && typeof(TAnswer) == typeof(JsonElement?)) return default!;
            try { return JsonSerializer.Deserialize<TAnswer>(text, Json) ?? throw new JsonException("empty"); }
            catch (JsonException) { throw new RefusedException(NotLightcone, status); }
        }
        if (status is >= 300 and < 400)
            throw new RefusedException(moved is null ? NotLightcone : F("The server points to another address: {0}. Connect to that one instead.", moved), status);
        var said = ErrorIn(text) ?? F("Lightcone answered with an error ({0}).", status);
        throw status switch
        {
            401 when key is not null => new KeyException(ConnectAgain),
            408 or 429 or 500 or 502 or 503 or 504 => new RetryException(said, status),
            _ => new RefusedException(said, status),
        };
    }

    /// <summary>The server's own words for the person, or null when it sent something else (a proxy's page).</summary>
    private static string? ErrorIn(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) &&
                e.ValueKind == JsonValueKind.String && e.GetString()?.Trim() is { Length: > 0 } said)
                return said.Length > 400 ? said[..400] + "…" : said;
        }
        catch (JsonException) { /* not JSON */ }
        return null;
    }

    /// <summary>A piece of the file as a request body that tells how far it got.</summary>
    private sealed class PieceContent : HttpContent
    {
        private readonly byte[] _piece;
        private readonly Action<long> _sent;

        public PieceContent(byte[] piece, Action<long> sent)
        {
            _piece = piece;
            _sent = sent;
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            const int slice = 256 * 1024;
            for (var at = 0; at < _piece.Length; at += slice)
            {
                var n = Math.Min(slice, _piece.Length - at);
                await stream.WriteAsync(_piece.AsMemory(at, n), ct);
                _sent(at + n);
            }
        }

        protected override bool TryComputeLength(out long length) { length = _piece.Length; return true; }
    }
}

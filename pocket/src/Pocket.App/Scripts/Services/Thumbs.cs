using Godot;
using Pocket.Core;

namespace Pocket.App;

/// <summary>
/// Card pictures: one frame per clip (made once by the bundled ffmpeg, kept in the cache folder)
/// and a small copy of each screenshot. Work happens in the background, two at a time, and only
/// while the gallery is in front.
/// </summary>
public partial class Thumbs : Node
{
    private const int Keep = 160;
    private readonly Dictionary<string, ImageTexture> _cache = new();
    private readonly LinkedList<string> _order = new();
    private readonly Dictionary<string, List<Action<Texture2D?>>> _waiting = new();
    private readonly SemaphoreSlim _gate = new(2);

    public static Thumbs Instance { get; private set; } = null!;

    public override void _EnterTree() => Instance = this;

    private static string Key(ClipItem item)
    {
        try
        {
            return MediaTools.CacheKey(item.Path, item.Size, File.GetLastWriteTimeUtc(item.Path));
        }
        catch (IOException)
        {
            return MediaTools.CacheKey(item.Path, item.Size, DateTime.MinValue);
        }
    }

    /// <summary>The picture if it is in memory already.</summary>
    public Texture2D? Cached(ClipItem item) => _cache.GetValueOrDefault(item.Path + "|" + item.Size);

    /// <summary>Calls back (on the main thread) with the card picture, or null when there is none.</summary>
    public void Request(ClipItem item, Action<Texture2D?> done)
    {
        var id = item.Path + "|" + item.Size;
        if (_cache.TryGetValue(id, out var hit))
        {
            Touch(id);
            done(hit);
            return;
        }
        if (_waiting.TryGetValue(id, out var list))
        {
            list.Add(done);
            return;
        }
        _waiting[id] = [done];
        _ = Load(item, id);
    }

    private void Touch(string id)
    {
        _order.Remove(id);
        _order.AddFirst(id);
    }

    private async Task Load(ClipItem item, string id)
    {
        Image? image = null;
        double? duration = null;
        await _gate.WaitAsync();
        try
        {
            while (!Main.Awake)
            {
                await Task.Delay(500);
            }
            (image, duration) = await Task.Run(() => Make(item));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn($"thumbnail for {item.FileName}: {e.Message}");
        }
        finally
        {
            _gate.Release();
        }
        Callable.From(() =>
        {
            if (!IsInstanceValid(this))
            {
                return;
            }
            ImageTexture? tex = null;
            if (image != null)
            {
                tex = ImageTexture.CreateFromImage(image);
                _cache[id] = tex;
                Touch(id);
                while (_order.Count > Keep)
                {
                    _cache.Remove(_order.Last!.Value);
                    _order.RemoveLast();
                }
            }
            if (duration is { } d && d > 0 && item.Duration <= 0)
            {
                Main.Instance.Library.SetDuration(item, d);
            }
            if (_waiting.Remove(id, out var list))
            {
                foreach (var cb in list)
                {
                    cb(tex);
                }
            }
        }).CallDeferred();
    }

    private static async Task<(Image?, double?)> Make(ClipItem item)
    {
        var dir = Main.Instance.Paths.ThumbsDir;
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Key(item) + ".jpg");
        double? duration = null;
        if (item.Kind == ClipKind.Screenshot)
        {
            if (!File.Exists(file))
            {
                var full = Image.LoadFromFile(item.Path);
                if (full == null || full.IsEmpty())
                {
                    return (null, null);
                }
                var w = Math.Min(480, full.GetWidth());
                full.Resize(w, Math.Max(1, full.GetHeight() * w / full.GetWidth()), Image.Interpolation.Lanczos);
                full.SaveJpg(file, 0.86f);
                return (full, null);
            }
        }
        else
        {
            if (item.Duration <= 0)
            {
                duration = (await MediaTools.ProbeAsync(item.Path))?.Seconds;
            }
            if (!File.Exists(file))
            {
                var length = duration ?? item.Duration;
                // Near the end: that's where the moment you clipped for usually is.
                var at = length > 4 ? Math.Max(0, length - Math.Min(6, length * 0.3)) : 0;
                if (!await MediaTools.ThumbnailAsync(item.Path, file, at))
                {
                    return (null, duration);
                }
            }
        }
        var image = Image.LoadFromFile(file);
        return (image == null || image.IsEmpty() ? null : image, duration);
    }

    /// <summary>Forgets a file's picture (it was trimmed in place or deleted).</summary>
    public void Forget(string path)
    {
        foreach (var id in _cache.Keys.Where(k => k.StartsWith(path + "|", StringComparison.Ordinal)).ToList())
        {
            _cache.Remove(id);
            _order.Remove(id);
        }
    }
}

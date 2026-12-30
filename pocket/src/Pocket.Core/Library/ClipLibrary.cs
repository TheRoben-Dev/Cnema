using System.Text.Json;

namespace Pocket.Core;

public enum ClipKind
{
    Clip,
    Screenshot,
}

/// <summary>One clip or screenshot on disk, with what the gallery knows about it.</summary>
public sealed record ClipItem(string Path, ClipKind Kind, string Game, DateTime Created, long Size)
{
    public double Duration { get; set; }
    public bool Favourite { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Not opened in the gallery yet.</summary>
    public bool IsNew { get; set; }
    public string FileName => System.IO.Path.GetFileName(Path);
    /// <summary>The title, or the game and the time when it has none.</summary>
    public string Display => Title.Length > 0 ? Title : Game;
}

/// <summary>What's remembered per file (library.json). Keyed by path.</summary>
public sealed class LibraryIndex
{
    public Dictionary<string, ClipMeta> Clips { get; set; } = new();
}

public sealed class ClipMeta
{
    public bool Favourite { get; set; }
    public string Title { get; set; } = "";
    public double Duration { get; set; }
    public bool Seen { get; set; }
    /// <summary>File size when the duration was read: a changed file is read again.</summary>
    public long Size { get; set; }
    public bool Exported { get; set; }
    public bool BackedUp { get; set; }
    /// <summary>Windows: the star or title was changed while Savefile wasn't there to hear it.</summary>
    public bool Untold { get; set; }
}

/// <summary>
/// The gallery's view of the clips and screenshots folders. Files are the truth: a clip is any
/// video in the clips folder (a subfolder is its game), a screenshot any picture in the
/// screenshots folder. Favourites, titles and durations live beside in library.json and follow a
/// file when it's renamed through the app. Nothing here runs unless the gallery is open.
/// </summary>
public sealed class ClipLibrary
{
    public const string Other = "Other";
    public const string BinFolder = ".savefile-bin";
    private static readonly string[] VideoExt = [".mp4", ".mkv", ".mov", ".webm"];
    private static readonly string[] ImageExt = [".png", ".jpg", ".jpeg", ".webp"];

    private readonly SettingsStore _settings;
    private readonly string _indexFile;
    private LibraryIndex _index = new();
    private List<ClipItem> _items = [];
    private readonly object _gate = new();

    public ClipLibrary(SettingsStore settings)
    {
        _settings = settings;
        _indexFile = settings.Paths.LibraryFile;
        LoadIndex();
    }

    public event Action? Changed;

    public IReadOnlyList<ClipItem> All
    {
        get
        {
            lock (_gate)
            {
                return _items;
            }
        }
    }

    public IEnumerable<ClipItem> Clips => All.Where(i => i.Kind == ClipKind.Clip);
    public IEnumerable<ClipItem> Screenshots => All.Where(i => i.Kind == ClipKind.Screenshot);
    public IEnumerable<string> Games => Clips.Select(c => c.Game).Distinct().OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase);

    private void LoadIndex()
    {
        try
        {
            if (File.Exists(_indexFile))
            {
                _index = JsonSerializer.Deserialize(File.ReadAllText(_indexFile), PocketJson.Default.LibraryIndex) ?? new LibraryIndex();
            }
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            AppLog.Warn("library.json couldn't be read: " + e.Message);
            _index = new LibraryIndex();
        }
    }

    private void SaveIndex()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_indexFile)!);
            var tmp = _indexFile + ".tmp";
            lock (_gate)
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(_index, PocketJson.Default.LibraryIndex));
            }
            File.Move(tmp, _indexFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("couldn't save library.json: " + e.Message);
        }
    }

    /// <summary>Reads the folders again. Cheap: names, sizes and dates only.</summary>
    public void Scan()
    {
        var list = new List<ClipItem>();
        ScanDir(_settings.ClipsDir, ClipKind.Clip, VideoExt, list);
        ScanDir(_settings.ShotsDir, ClipKind.Screenshot, ImageExt, list);
        bool changed;
        lock (_gate)
        {
            changed = list.Count != _items.Count || !list.SequenceEqual(_items);
            _items = list;
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private void ScanDir(string root, ClipKind kind, string[] exts, List<ClipItem> into)
    {
        if (!Directory.Exists(root))
        {
            return;
        }
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (!exts.Contains(ext) || file.Contains(Path.DirectorySeparatorChar + BinFolder + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.GetFileName(file).StartsWith('.'))
                {
                    continue;
                }
                FileInfo info;
                try
                {
                    info = new FileInfo(file);
                    if (info.Length == 0)
                    {
                        continue;  // still being written
                    }
                }
                catch (IOException)
                {
                    continue;
                }
                var dir = Path.GetDirectoryName(file)!;
                var game = PathUtil.Same(dir, root) ? GameFromName(Path.GetFileNameWithoutExtension(file)) : Path.GetFileName(dir);
                ClipMeta? meta;
                lock (_gate)
                {
                    _index.Clips.TryGetValue(file, out meta);
                }
                into.Add(new ClipItem(file, kind, game, info.LastWriteTime, info.Length)
                {
                    Duration = meta != null && meta.Size == info.Length ? meta.Duration : 0,
                    Favourite = meta?.Favourite ?? false,
                    Title = meta?.Title ?? "",
                    IsNew = meta?.Seen != true,
                });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"couldn't read {root}: {e.Message}");
        }
    }

    /// <summary>"Hades II 2026-12-08 20-31-05" -> "Hades II"; a bare date or "Clip ..." -> Other.</summary>
    public static string GameFromName(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*?)[ _-]*\d{4}-\d{2}-\d{2}");
        var game = m.Success ? m.Groups[1].Value.Trim() : "";
        return game.Length == 0 || game is "Clip" or "Screenshot" or "Replay" ? Other : game;
    }

    private ClipMeta Meta(string path)
    {
        if (!_index.Clips.TryGetValue(path, out var m))
        {
            _index.Clips[path] = m = new ClipMeta();
        }
        return m;
    }

    private void Update(string path, Action<ClipMeta> change, Func<ClipItem, ClipItem> apply)
    {
        lock (_gate)
        {
            change(Meta(path));
            _items = _items.Select(i => i.Path == path ? apply(i) : i).ToList();
        }
        SaveIndex();
        Changed?.Invoke();
    }

    /// <summary>A star or title was set here (Windows: the desktop app is told, so its storage limits spare favourites).</summary>
    public event Action? Marked;

    public void SetFavourite(ClipItem item, bool on)
    {
        Update(item.Path, m => { m.Favourite = on; m.Untold = true; }, i => i with { Favourite = on });
        Marked?.Invoke();
    }

    public void SetTitle(ClipItem item, string title)
    {
        Update(item.Path, m => { m.Title = title.Trim(); m.Untold = true; }, i => i with { Title = title.Trim() });
        Marked?.Invoke();
    }

    /// <summary>The stars and titles the desktop app hasn't heard about.</summary>
    public List<DesktopMark> Untold()
    {
        lock (_gate)
        {
            return _items.Where(i => i.Kind == ClipKind.Clip && _index.Clips.TryGetValue(i.Path, out var m) && m.Untold)
                .Select(i => new DesktopMark { Path = i.Path, Favourite = i.Favourite, Title = i.Title }).ToList();
        }
    }

    /// <summary>It heard <paramref name="marks"/>; one changed again since then stays to be told.</summary>
    public void Told(IEnumerable<DesktopMark> marks)
    {
        lock (_gate)
        {
            foreach (var t in marks)
            {
                if (_index.Clips.TryGetValue(t.Path, out var m) && m.Favourite == t.Favourite && m.Title == t.Title)
                {
                    m.Untold = false;
                }
            }
        }
        SaveIndex();
    }

    /// <summary>Takes over the desktop app's stars and titles, except where one set here is still to be told.</summary>
    public void Adopt(IEnumerable<DesktopMark> marks)
    {
        var theirs = new Dictionary<string, DesktopMark>(Platform.PathComparer);
        foreach (var m in marks)
        {
            theirs[m.Path] = m;
        }
        var changed = false;
        lock (_gate)
        {
            _items = _items.Select(i =>
            {
                if (i.Kind != ClipKind.Clip || !theirs.TryGetValue(i.Path, out var t) || _index.Clips.TryGetValue(i.Path, out var known) && known.Untold)
                {
                    return i;
                }
                var (star, title) = (t.Favourite ?? i.Favourite, t.Title ?? i.Title);
                if (star == i.Favourite && title == i.Title)
                {
                    return i;
                }
                changed = true;
                var m = Meta(i.Path);
                (m.Favourite, m.Title) = (star, title);
                return i with { Favourite = star, Title = title };
            }).ToList();
        }
        if (changed)
        {
            SaveIndex();
            Changed?.Invoke();
        }
    }

    public void MarkSeen(ClipItem item)
    {
        if (item.IsNew)
        {
            Update(item.Path, m => m.Seen = true, i => i with { IsNew = false });
        }
    }

    /// <summary>Everything counts as seen (after the "new since last time" greeting).</summary>
    public void MarkAllSeen()
    {
        lock (_gate)
        {
            foreach (var i in _items.Where(i => i.IsNew))
            {
                Meta(i.Path).Seen = true;
            }
            _items = _items.Select(i => i with { IsNew = false }).ToList();
        }
        SaveIndex();
    }

    public void SetDuration(ClipItem item, double seconds)
    {
        lock (_gate)
        {
            var m = Meta(item.Path);
            m.Duration = seconds;
            m.Size = item.Size;
            _items = _items.Select(i => i.Path == item.Path ? i with { Duration = seconds } : i).ToList();
        }
        _dirty = true;
    }

    private volatile bool _dirty;

    /// <summary>Writes durations collected by <see cref="SetDuration"/> (they come in bursts).</summary>
    public void Flush()
    {
        if (_dirty)
        {
            _dirty = false;
            SaveIndex();
            Changed?.Invoke();
        }
    }

    public bool IsExported(ClipItem item)
    {
        lock (_gate)
        {
            return _index.Clips.TryGetValue(item.Path, out var m) && m.Exported;
        }
    }

    public bool IsBackedUp(ClipItem item)
    {
        lock (_gate)
        {
            return _index.Clips.TryGetValue(item.Path, out var m) && m.BackedUp;
        }
    }

    public void SetExported(ClipItem item, bool on = true)
    {
        lock (_gate)
        {
            Meta(item.Path).Exported = on;
        }
        _dirty = true;
    }

    public void SetBackedUp(ClipItem item, bool on = true)
    {
        lock (_gate)
        {
            Meta(item.Path).BackedUp = on;
        }
        _dirty = true;
    }

    /// <summary>Forgets export marks (the export folder changed).</summary>
    public void ClearExported()
    {
        lock (_gate)
        {
            foreach (var m in _index.Clips.Values)
            {
                m.Exported = false;
            }
        }
        SaveIndex();
    }

    /// <summary>A file the app made itself (a trimmed copy): carries the game and favourite over.</summary>
    public void Adopt(string newPath, ClipItem from, bool replaceOriginal)
    {
        lock (_gate)
        {
            var m = Meta(newPath);
            m.Favourite = from.Favourite;
            m.Title = from.Title;
            m.Seen = true;
            if (replaceOriginal)
            {
                _index.Clips.Remove(from.Path);
            }
        }
        SaveIndex();
        Scan();
    }

    /// <summary>Drops entries whose files are gone (run now and then; cheap).</summary>
    public void Prune()
    {
        lock (_gate)
        {
            foreach (var gone in _index.Clips.Keys.Where(p => !File.Exists(p)).ToList())
            {
                _index.Clips.Remove(gone);
            }
        }
        SaveIndex();
    }

    /// <summary>The clip's file name without characters a file system refuses.</summary>
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var s = new string(name.Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        while (s.Contains("  ", StringComparison.Ordinal))
        {
            s = s.Replace("  ", " ");
        }
        return s.Length == 0 ? "Clip" : s.Length > 80 ? s[..80].Trim() : s;
    }

    /// <summary>A path in <paramref name="dir"/> that doesn't exist yet: "name.ext", "name (2).ext"...</summary>
    public static string FreePath(string dir, string name, string ext)
    {
        var path = Path.Combine(dir, name + ext);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(dir, $"{name} ({n}){ext}");
        }
        return path;
    }
}

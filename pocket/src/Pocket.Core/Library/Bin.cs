using System.Text.Json;

namespace Pocket.Core;

public sealed class BinIndex
{
    public List<BinEntry> Items { get; set; } = [];
}

public sealed class BinEntry
{
    public string File { get; set; } = "";
    public string From { get; set; } = "";
    public DateTime DeletedUtc { get; set; }
}

/// <summary>
/// Deleting moves a file into a hidden ".savefile-bin" folder beside it (same drive, so it's
/// instant), and it's removed for good a day after its own delete, the next time the gallery
/// opens. Until then Undo and the Bin page bring it back.
/// </summary>
public sealed class ClipBin
{
    private readonly SettingsStore _settings;

    public ClipBin(SettingsStore settings) => _settings = settings;

    private IEnumerable<string> Roots => new[] { _settings.ClipsDir, _settings.ShotsDir }.Distinct();

    private static string BinDir(string root) => Path.Combine(root, ClipLibrary.BinFolder);

    private static string RootOf(string file, IEnumerable<string> roots) =>
        roots.FirstOrDefault(r => PathUtil.IsUnder(file, r)) ?? Path.GetDirectoryName(file)!;

    private static BinIndex Load(string root)
    {
        try
        {
            var f = Path.Combine(BinDir(root), "bin.json");
            return File.Exists(f) ? JsonSerializer.Deserialize(File.ReadAllText(f), PocketJson.Default.BinIndex) ?? new BinIndex() : new BinIndex();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return new BinIndex();
        }
    }

    private static void MakeDir(string root)
    {
        var dir = new DirectoryInfo(BinDir(root));
        dir.Create();
        if (OperatingSystem.IsWindows())
        {
            dir.Attributes |= FileAttributes.Hidden;  // a dot in front hides nothing here
        }
    }

    private static void Save(string root, BinIndex index)
    {
        MakeDir(root);
        File.WriteAllText(Path.Combine(BinDir(root), "bin.json"), JsonSerializer.Serialize(index, PocketJson.Default.BinIndex));
    }

    /// <summary>Moves the file to the bin. Returns the entry (for Undo).</summary>
    public BinEntry Delete(string file)
    {
        var root = RootOf(file, Roots);
        MakeDir(root);
        var name = $"{Guid.NewGuid().ToString("N")[..8]}-{Path.GetFileName(file)}";
        File.Move(file, Path.Combine(BinDir(root), name));
        var entry = new BinEntry { File = name, From = file, DeletedUtc = DateTime.UtcNow };
        var index = Load(root);
        index.Items.Add(entry);
        Save(root, index);
        AppLog.Info($"to the bin: {file}");
        return entry;
    }

    public IReadOnlyList<(string Root, BinEntry Entry)> Items() =>
        Roots.Where(Directory.Exists).SelectMany(r => Load(r).Items.Select(e => (r, e))).OrderByDescending(x => x.e.DeletedUtc).ToList();

    public static string PathOf(string root, BinEntry e) => Path.Combine(BinDir(root), e.File);

    /// <summary>Puts a binned file back where it was (under a free name if something took its place).</summary>
    public string Restore(BinEntry entry)
    {
        foreach (var root in Roots)
        {
            var index = Load(root);
            var found = index.Items.FirstOrDefault(i => i.File == entry.File);
            if (found == null)
            {
                continue;
            }
            var dir = Path.GetDirectoryName(found.From)!;
            Directory.CreateDirectory(dir);
            var dest = File.Exists(found.From)
                ? ClipLibrary.FreePath(dir, Path.GetFileNameWithoutExtension(found.From), Path.GetExtension(found.From))
                : found.From;
            File.Move(PathOf(root, found), dest);
            index.Items.Remove(found);
            Save(root, index);
            AppLog.Info($"restored from the bin: {dest}");
            return dest;
        }
        throw new FileNotFoundException("That file is no longer in the bin.");
    }

    /// <summary>Drops an entry whose file was removed by hand.</summary>
    public void Forget(BinEntry entry)
    {
        foreach (var root in Roots)
        {
            var index = Load(root);
            if (index.Items.RemoveAll(i => i.File == entry.File) > 0)
            {
                Save(root, index);
            }
        }
    }

    /// <summary>Removes what has waited longer than <paramref name="hours"/> (0 = everything). Returns how many went.</summary>
    public int Empty(int hours)
    {
        var gone = 0;
        foreach (var root in Roots.Where(r => Directory.Exists(BinDir(r))))
        {
            var index = Load(root);
            var cut = DateTime.UtcNow.AddHours(-hours);
            foreach (var e in index.Items.Where(i => hours <= 0 || i.DeletedUtc < cut).ToList())
            {
                try
                {
                    File.Delete(PathOf(root, e));
                    index.Items.Remove(e);
                    gone++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"bin: couldn't remove {e.File}: {ex.Message}");
                }
            }
            try
            {
                Save(root, index);
            }
            catch (IOException)
            {
            }
        }
        return gone;
    }
}

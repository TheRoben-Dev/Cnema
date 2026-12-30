using Godot;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>
/// Picks a folder with a controller: walk down into folders, back up with the first row, and
/// "Use this folder" when you're there. Starts with shortcuts to home, SD cards and drives.
/// </summary>
public partial class FolderPage : CardPage
{
    private readonly string _title;
    private readonly Action<string> _picked;
    private string _dir;
    private Control? _first;

    public FolderPage(string title, string start, Action<string> picked)
    {
        _title = title;
        _picked = picked;
        _dir = Directory.Exists(start) ? start : Directory.Exists(Path.GetDirectoryName(PathUtil.TrimEnd(start)) ?? "") ? Path.GetDirectoryName(PathUtil.TrimEnd(start))! : App.Paths.Home;
    }

    protected override float CardWidth => 760;

    /// <summary>Where removable storage shows up on SteamOS and most desktops.</summary>
    private IEnumerable<(string Label, string Path)> Places()
    {
        yield return (Loc.T("Home"), App.Paths.Home);
        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                string name;
                try
                {
                    if (!drive.IsReady)
                    {
                        continue;
                    }
                    name = drive.VolumeLabel;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                yield return ((drive.Name.TrimEnd('\\') + " " + name).Trim(), drive.Name);
            }
            yield break;
        }
        var user = System.Environment.UserName;
        foreach (var root in new[] { $"/run/media/{user}", "/run/media", $"/media/{user}", "/mnt" })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }
            IEnumerable<string> subs;
            try
            {
                subs = Directory.EnumerateDirectories(root).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var sub in subs)
            {
                if (Path.GetFileName(sub) != user)
                {
                    yield return (Path.GetFileName(sub), sub);
                }
            }
        }
    }

    protected override void Build()
    {
        var col = MakeCard(_title, Fmt.Folder(_dir));
        var list = Column(6);
        var rows = new List<Control>();
        void Add(string label, Action press, Color? color = null)
        {
            var b = new ActionButton(label, press);
            if (color is { } c)
            {
                b.AddThemeColorOverride("font_color", c);
            }
            list.AddChild(b);
            rows.Add(b);
        }
        Add("✓  " + Loc.T("Use this folder"), () =>
        {
            var dir = _dir;
            App.Close(this);
            _picked(dir);
        }, UiTheme.AccentText);
        Add("+  " + Loc.T("New folder here"), () => App.Push(new TextEntryPage("New folder", "", name =>
        {
            name = new string(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
            if (name.Length > 0 && App.Guard(() => Directory.CreateDirectory(Path.Combine(_dir, name))))
            {
                _dir = Path.Combine(_dir, name);
                Rebuild();
            }
        })));
        var parent = Path.GetDirectoryName(PathUtil.TrimEnd(_dir));
        if (!string.IsNullOrEmpty(parent))
        {
            Add("↑  " + Loc.T("Up to") + " " + Fmt.Folder(parent), () => Go(parent));
        }
        List<string> subs = [];
        try
        {
            subs = Directory.EnumerateDirectories(_dir).Where(d => Path.GetFileName(d)[0] is not ('.' or '$')).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase).Take(300).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            list.AddChild(UiTheme.Label(Loc.T("This folder can't be read."), UiTheme.SmallSize + 1, UiTheme.Warn));
        }
        foreach (var sub in subs)
        {
            var path = sub;
            Add("›  " + Path.GetFileName(sub), () => Go(path));
        }
        foreach (var (label, path) in Places().Where(p => p.Path != _dir))
        {
            var target = path;
            Add("→  " + label, () => Go(target));
        }
        var scroll = Scroller(list);
        scroll.CustomMinimumSize = new Vector2(0, 420);
        col.AddChild(scroll);
        _first = rows.Count > 2 && subs.Count > 0 ? rows[0] : rows[0];
        Focus.Column(rows);
    }

    private void Go(string dir)
    {
        _dir = dir;
        Rebuild();
        FocusDefault();
    }

    public override void FocusDefault() => _first?.GrabFocus();
}

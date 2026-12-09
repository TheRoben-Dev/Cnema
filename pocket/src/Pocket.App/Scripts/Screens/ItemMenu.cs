using Godot;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>What you can do with one clip or screenshot, as a menu and as the actions behind it.</summary>
public static class ItemMenu
{
    private static Main App => Main.Instance;

    public static ChoicePage For(ClipItem item, GalleryScreen? gallery, Action? closeViewer = null)
    {
        var options = new List<(string, Action)>();
        if (item.Kind == ClipKind.Clip)
        {
            options.Add(("Trim", () => Trim(item, gallery)));
        }
        options.Add((item.Favourite ? "Remove from favourites" : "Add to favourites", () =>
        {
            App.Library.SetFavourite(item, !item.Favourite);
            if (!item.Favourite)
            {
                Feedback.Play(Cue.Star);
            }
        }));
        options.Add(("Rename", () => Rename(item)));
        if (App.Settings.Current.LocalSend)
        {
            options.Add(("Send to a device", () => App.Push(new SendPage([item]))));
        }
        if (item.Kind == ClipKind.Clip)
        {
            options.Add((App.Settings.Current.DiscordNitro ? "Make a copy under 50 MB" : "Make a copy under 10 MB", () => Shrink(item, gallery)));
        }
        if (gallery != null && closeViewer == null)
        {
            options.Add(("Select several", () => gallery.StartSelecting(item)));
        }
        options.Add(("Details", () => App.Push(new InfoPage(item))));
        options.Add(("Delete", () =>
        {
            closeViewer?.Invoke();
            Delete(item, gallery);
        }));
        return new ChoicePage(item.Display, Fmt.When(item.Created), options.ToArray());
    }

    public static void Trim(ClipItem item, GalleryScreen? gallery)
    {
        if (MediaTools.Ffmpeg == null)
        {
            App.Error("Trimming needs ffmpeg, which wasn't found next to the app.");
            return;
        }
        if (!Playback.ClipPlayer.EngineAvailable(out var why))
        {
            App.Error("Can't open the trimmer: " + why);
            return;
        }
        App.Push(new TrimScreen(item, gallery));
    }

    /// <summary>A copy small enough for Discord (10 MB, or 50 with Nitro), next to the original.</summary>
    public static void Shrink(ClipItem item, GalleryScreen? gallery)
    {
        var limit = (App.Settings.Current.DiscordNitro ? 50 : 10) * 1_000_000L;
        var dir = Path.GetDirectoryName(item.Path)!;
        var output = ClipLibrary.FreePath(dir, Path.GetFileNameWithoutExtension(item.Path) + " " + Loc.T("small"), ".mp4");
        App.Busy(Loc.T("Making a smaller copy"), async (progress, ct) =>
        {
            await MediaTools.ShrinkAsync(item.Path, output, limit, progress, ct);
            return output;
        }, saved =>
        {
            try
            {
                File.SetLastWriteTime(saved, item.Created);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            App.Library.Adopt(saved, item, false);
            App.Success(Loc.F("Saved a copy of {0}. It sits next to the original.", Fmt.Size(new FileInfo(saved).Length)));
            if (gallery != null && GodotObject.IsInstanceValid(gallery) && gallery.IsInsideTree())
            {
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(gallery) && gallery.IsInsideTree())
                    {
                        gallery.FocusPath(saved);
                    }
                }).CallDeferred();
            }
        });
    }

    public static void Rename(ClipItem item) =>
        App.Push(new TextEntryPage("Name", item.Title.Length > 0 ? item.Title : "", title => App.Library.SetTitle(item, title),
            "A name of your own for this one. Leave it empty to show the game's name again. The file keeps its name."));

    /// <summary>Several at once to the bin.</summary>
    public static void Delete(IReadOnlyList<ClipItem> items, GalleryScreen? gallery)
    {
        var moved = 0;
        foreach (var item in items)
        {
            if (App.Guard(() => App.Bin.Delete(item.Path)))
            {
                Thumbs.Instance.Forget(item.Path);
                moved++;
            }
        }
        if (moved == 0)
        {
            return;
        }
        App.Library.Scan();
        var hours = App.Settings.Current.BinHours;
        App.Toast(hours > 0
            ? Loc.F("Moved {0} to the bin. They're deleted for good after {1} hours.", moved, hours)
            : Loc.F("Moved {0} to the bin.", moved));
        gallery?.MochiReact(MochiMood.Sad);
    }

    /// <summary>To the bin, where it waits (24 hours by default) before it is deleted for good.</summary>
    public static void Delete(ClipItem item, GalleryScreen? gallery)
    {
        if (!App.Guard(() => App.Bin.Delete(item.Path)))
        {
            return;
        }
        Thumbs.Instance.Forget(item.Path);
        App.Library.Scan();
        var hours = App.Settings.Current.BinHours;
        App.Toast(hours > 0
            ? Loc.F("Moved to the bin. It's deleted for good after {0} hours.", hours)
            : "Moved to the bin.");
        gallery?.MochiReact(MochiMood.Sad);
    }
}

/// <summary>Facts about one file.</summary>
public partial class InfoPage : CardPage
{
    private readonly ClipItem _item;
    private Button? _close;
    private Label? _video;

    public InfoPage(ClipItem item) => _item = item;

    protected override float CardWidth => 680;

    protected override void Build()
    {
        var col = MakeCard(_item.Display);
        void Row(string caption, string value, out Label label)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 16);
            var c = UiTheme.Label(caption, UiTheme.FontSize - 2, UiTheme.Dim);
            c.CustomMinimumSize = new Vector2(150, 0);
            row.AddChild(c);
            label = UiTheme.Label(value, UiTheme.FontSize - 2, UiTheme.Text, wrap: true);
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(label);
            col.AddChild(row);
        }
        Row("Game", _item.Game == ClipLibrary.Other ? Loc.T("Other") : _item.Game, out _);
        Row("Saved", Fmt.Long(_item.Created), out _);
        if (_item.Kind == ClipKind.Clip)
        {
            Row("Length", _item.Duration > 0 ? Fmt.Duration(_item.Duration) : "…", out _);
            Row("Video", "…", out _video);
            Probe();
        }
        Row("Size", Fmt.Size(_item.Size), out _);
        Row("File", _item.FileName, out _);
        Row("Folder", Fmt.Folder(Path.GetDirectoryName(_item.Path) ?? ""), out _);
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        _close = new ActionButton("Close", () => App.Close(this));
        col.AddChild(_close);
    }

    private async void Probe()
    {
        var info = await MediaTools.ProbeAsync(_item.Path);
        if (IsInstanceValid(this) && _video != null && IsInstanceValid(_video))
        {
            _video.Text = info is { } i ? $"{i.Width}×{i.Height}, {i.Fps:0.##} fps" : Loc.T("Unknown");
        }
    }

    public override void FocusDefault() => _close?.GrabFocus();
}

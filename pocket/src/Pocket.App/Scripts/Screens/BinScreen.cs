using Pocket.Core;
using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>The bin: deleted clips and screenshots wait here before they're gone for good.</summary>
public partial class BinScreen : Screen
{
    private Control? _first;

    public override IEnumerable<(string Action, string Label)> Hints =>
        App.Bin.Items().Count > 0 ? [(Pad.Tertiary, "Empty the bin")] : [];

    protected override void Build()
    {
        var col = Column(8);
        AddChild(Faded(Scroller(col)));
        col.AddChild(UiTheme.Heading("Bin", UiTheme.TitleSize));
        var hours = App.Settings.Current.BinHours;
        col.AddChild(UiTheme.Label(hours > 0
            ? Loc.F("Deleted clips and screenshots stay here for {0} hours, then they're deleted for good.", hours)
            : "Deleted clips and screenshots stay here until you empty the bin.", UiTheme.SmallSize + 1, UiTheme.Dim, wrap: true));
        var rows = new List<Control>();
        var items = App.Bin.Items();
        if (items.Count == 0)
        {
            col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 16) });
            col.AddChild(UiTheme.Label("The bin is empty.", UiTheme.FontSize, UiTheme.Dim));
        }
        foreach (var (root, entry) in items)
        {
            var e = entry;
            var left = hours > 0 ? e.DeletedUtc.AddHours(hours) - DateTime.UtcNow : TimeSpan.Zero;
            var status = hours <= 0 ? "" : left.TotalHours >= 1 ? Loc.F("{0} h left", (int)Math.Ceiling(left.TotalHours)) : Loc.F("{0} min left", Math.Max(1, (int)left.TotalMinutes));
            long size = 0;
            try
            {
                size = new FileInfo(ClipBin.PathOf(root, e)).Length;
            }
            catch (IOException)
            {
            }
            var row = new ListRow(Path.GetFileNameWithoutExtension(e.From), $"{Fmt.When(e.DeletedUtc.ToLocalTime())}  ·  {Fmt.Size(size)}", status, UiTheme.Dim, onPress: () =>
                App.Push(new ChoicePage(Path.GetFileNameWithoutExtension(e.From),
                    ("Put it back", () =>
                    {
                        if (App.Guard(() => App.Bin.Restore(e)))
                        {
                            App.Library.Scan();
                            App.Success("It's back in your gallery.");
                            Rebuild();
                        }
                    }),
                    ("Delete it for good now", () =>
                    {
                        App.Guard(() => File.Delete(ClipBin.PathOf(root, e)));
                        App.Bin.Forget(e);
                        Rebuild();
                    }),
                    ("Cancel", () => { }))));
            col.AddChild(row);
            rows.Add(row);
        }
        _first = rows.FirstOrDefault();
        Focus.Column(rows);
        if (_first == null)
        {
            var back = new ActionButton("Back", () => App.Pop());
            col.AddChild(back);
            _first = back;
        }
    }

    public override void OnAction(string action)
    {
        if (action == Pad.Tertiary && App.Bin.Items().Count > 0)
        {
            App.Confirm("Delete everything in the bin for good? This can't be undone.", "Empty the bin", () =>
            {
                App.Bin.Empty(0);
                Rebuild();
            });
        }
    }

    public override void FocusDefault() => _first?.GrabFocus();
}

using Godot;
using Pocket.App.Playback;
using Pocket.App.Ui;
using Pocket.Core;

namespace Pocket.App.Screens;

/// <summary>
/// Clips (or Screenshots): Mochi with something to say, then every item as a card, newest first.
/// A opens, the favourite and options buttons act on the focused card, and the menu button
/// filters by game or favourites and changes the order. The focused clip plays silently in its
/// card after a moment.
/// </summary>
public partial class GalleryScreen : Screen
{
    private readonly ClipKind _kind;
    private ClipGrid? _grid;
    private Mochi? _mochi;
    private SpeechBubble? _bubble;
    private Button? _mochiButton;
    private Label? _summary;
    private IReadOnlyList<ClipItem> _items = [];
    private ClipCard? _previewing;
    private double _previewIn = -1;
    private bool _wasEmpty;

    /// <summary>What is shown: "all", "favourites", or a game's name. Kept per tab while the app runs.</summary>
    private static readonly Dictionary<ClipKind, string> Filters = new();

    public GalleryScreen(ClipKind kind) => _kind = kind;

    public ClipKind Kind => _kind;

    private string Filter
    {
        get => Filters.GetValueOrDefault(_kind, "all");
        set => Filters[_kind] = value;
    }

    private bool Clips => _kind == ClipKind.Clip;

    public override IEnumerable<(string Action, string Label)> Hints
    {
        get
        {
            var onCard = GetViewport()?.GuiGetFocusOwner() is ClipCard;
            if (_selected != null)
            {
                yield return (Pad.Secondary, "Actions");
                yield break;
            }
            if (onCard)
            {
                yield return (Pad.Tertiary, "Favourite");
                yield return (Pad.Secondary, "Options");
            }
            if (App.Library.All.Any(i => i.Kind == _kind))
            {
                yield return (Pad.Menu, "Filter");
            }
        }
    }

    public override string AcceptLabel => GetViewport()?.GuiGetFocusOwner() is ClipCard ? (_selected != null ? "Select" : Clips ? "Play" : "View") : "Talk";

    // ---- picking several at once ----

    /// <summary>The paths picked while "Select several" is on; null when it is off.</summary>
    private HashSet<string>? _selected;

    /// <summary>Starts picking several items, with this one picked. A picks more, Y acts on them, B stops.</summary>
    public void StartSelecting(ClipItem first)
    {
        _selected = [first.Path];
        ClipArt.Selecting = _selected;
        _grid?.RedrawBadges();
        App.UpdateChrome();
        App.Toast("Pick the ones you want, then open Actions. Back stops.");
    }

    private void StopSelecting()
    {
        _selected = null;
        ClipArt.Selecting = null;
        _grid?.RedrawBadges();
        App.UpdateChrome();
    }

    public override bool OnBack()
    {
        if (_selected != null)
        {
            StopSelecting();
            return true;
        }
        return false;
    }

    private void SelectionMenu()
    {
        var picked = _items.Where(i => _selected!.Contains(i.Path)).ToList();
        var options = new List<(string, Action)>();
        if (picked.Count > 0)
        {
            options.Add(("Add to favourites", () =>
            {
                foreach (var i in picked)
                {
                    App.Library.SetFavourite(i, true);
                }
                Feedback.Play(Cue.Star);
                StopSelecting();
            }));
            if (App.Settings.Current.LocalSend)
            {
                options.Add(("Send to a device", () =>
                {
                    StopSelecting();
                    App.Push(new SendPage(picked));
                }));
            }
            options.Add(("Delete", () =>
            {
                StopSelecting();
                ItemMenu.Delete(picked, this);
            }));
        }
        if (picked.Count < _items.Count)
        {
            options.Add(("Select everything shown", () =>
            {
                foreach (var i in _items)
                {
                    _selected!.Add(i.Path);
                }
                _grid?.RedrawBadges();
            }));
        }
        options.Add(("Stop selecting", StopSelecting));
        App.Push(new ChoicePage(Loc.F("{0} selected", picked.Count), options.ToArray()));
    }

    private List<ClipItem> Load()
    {
        var all = (Clips ? App.Library.Clips : App.Library.Screenshots).ToList();
        var filter = Filter;
        if (filter != "all" && filter != "favourites" && all.All(i => i.Game != filter))
        {
            Filter = filter = "all";  // that game's last clip is gone
        }
        IEnumerable<ClipItem> q = filter switch
        {
            "all" => all,
            "favourites" => all.Where(i => i.Favourite),
            _ => all.Where(i => i.Game == filter),
        };
        return (App.Settings.Current.Sort switch
        {
            "oldest" => q.OrderBy(i => i.Created),
            "longest" => q.OrderByDescending(i => i.Duration).ThenByDescending(i => i.Created),
            "largest" => q.OrderByDescending(i => i.Size),
            "game" => q.OrderBy(i => i.Game, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(i => i.Created),
            _ => q.OrderByDescending(i => i.Created),
        }).ToList();
    }

    protected override void Build()
    {
        _grid = null;
        _mochi = null;
        _bubble = null;
        _mochiButton = null;
        _previewing = null;
        _items = Load();
        var total = App.Library.All.Count(i => i.Kind == _kind);
        _wasEmpty = total == 0;
        var s = App.Settings.Current;
        if (total == 0)
        {
            BuildEmpty();
            return;
        }
        // Mochi's banner sits above the grid and tucks itself away once you go down into the
        // clips, so the grid gets the whole screen; back on the first row it comes out again.
        var page = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        page.AddThemeConstantOverride("separation", 0);
        _banner = null;
        _bannerShut = false;
        if (s.Mochi)
        {
            var inner = MochiBanner(96, 640, MochiTalk.Greeting(_kind));
            _bannerHeight = inner.CustomMinimumSize.Y + 22;
            _banner = new Control { ClipContents = true, CustomMinimumSize = new Vector2(0, _bannerHeight), MouseFilter = MouseFilterEnum.Ignore };
            inner.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
            inner.OffsetTop = -inner.CustomMinimumSize.Y - 8;
            inner.OffsetBottom = -8;
            inner.OffsetLeft = 4;
            _banner.AddChild(inner);
            page.AddChild(_banner);
        }
        // "128 clips · 4.2 GB        Showing: Favourites"
        var line = new MarginContainer();
        line.AddThemeConstantOverride("margin_left", 4);
        line.AddThemeConstantOverride("margin_bottom", 2);
        _summary = UiTheme.Label("", UiTheme.SmallSize + 1, UiTheme.Dim);
        _summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(_summary);
        page.AddChild(line);
        UpdateSummary(total);

        var col = Column(12);
        const float gap = 18;
        var columns = ColumnsFor(280, gap);
        _columns = Math.Max(1, columns);
        var scale = FillScale();
        var size = (new Vector2(280, 157.5f) * scale).Round();
        _grid = new ClipGrid(_items, columns, size.X, gap, item => new ClipCard(item, size, Open));
        col.AddChild(_grid);
        if (_items.Count == 0)
        {
            col.AddChild(UiTheme.Label(Filter == "favourites" ? "No favourites yet. Press the favourite button on a clip you love." : "Nothing here.", UiTheme.FontSize, UiTheme.Dim, wrap: true));
        }
        page.AddChild(Faded(Scroller(col)));
        AddChild(page);
        Callable.From(WireMochi).CallDeferred();
    }

    private Control? _banner;
    private float _bannerHeight;
    private bool _bannerShut;
    private int _columns = 4;
    private Tween? _bannerTween;

    /// <summary>Tucks the banner away (or brings it back), gliding.</summary>
    private void ShutBanner(bool shut)
    {
        if (_banner == null || !IsInstanceValid(_banner) || shut == _bannerShut)
        {
            return;
        }
        _bannerShut = shut;
        if (_mochiButton != null)
        {
            _mochiButton.FocusMode = shut ? FocusModeEnum.None : FocusModeEnum.All;
        }
        _bannerTween?.Kill();
        var height = shut ? 0 : _bannerHeight;
        if (!Anim.Enabled)
        {
            _banner.CustomMinimumSize = new Vector2(0, height);
            _banner.Modulate = Colors.White with { A = shut ? 0 : 1 };
            return;
        }
        _bannerTween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _bannerTween.TweenProperty(_banner, "custom_minimum_size:y", height, 0.32);
        _bannerTween.TweenProperty(_banner, "modulate:a", shut ? 0f : 1f, shut ? 0.18 : 0.32);
    }

    private void UpdateSummary(int total)
    {
        if (_summary == null)
        {
            return;
        }
        var size = _items.Sum(i => i.Size);
        var count = Clips
            ? Loc.F(_items.Count == 1 ? "{0} clip" : "{0} clips", _items.Count)
            : Loc.F(_items.Count == 1 ? "{0} screenshot" : "{0} screenshots", _items.Count);
        var filter = Filter switch
        {
            "all" => "",
            "favourites" => "  ·  " + Loc.T("Favourites"),
            var g => "  ·  " + g,
        };
        var sort = App.Settings.Current.Sort switch
        {
            "oldest" => "  ·  " + Loc.T("Oldest first"),
            "longest" => "  ·  " + Loc.T("Longest first"),
            "largest" => "  ·  " + Loc.T("Largest first"),
            "game" => "  ·  " + Loc.T("By game"),
            _ => "",
        };
        _summary.Text = $"{count}  ·  {Fmt.Size(size)}{filter}{sort}";
    }

    /// <summary>Mochi and the speech bubble, with an invisible button over Mochi so A (or a tap) talks.</summary>
    private Control MochiBanner(float mochiSize, float bubbleWidth, string[] pages)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, mochiSize * 1.15f + 6) };
        row.AddThemeConstantOverride("separation", 6);
        _mochi = new Mochi(mochiSize) { SizeFlagsVertical = SizeFlags.ShrinkEnd };
        var holder = new Control { CustomMinimumSize = _mochi.CustomMinimumSize, SizeFlagsVertical = SizeFlags.ShrinkEnd };
        holder.AddChild(_mochi);
        _mochiButton = new Button { Flat = true, FocusMode = FocusModeEnum.All, TooltipText = "Mochi" };
        _mochiButton.SetMeta(Main.NoHelp, true);
        _mochiButton.SetMeta(FocusHighlight.OwnFocus, true);
        var mochi = _mochi;
        _mochiButton.FocusEntered += () => mochi.Selected = true;
        _mochiButton.FocusExited += () => mochi.Selected = false;
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
        {
            _mochiButton.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        }
        _mochiButton.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mochiButton.Pressed += Talk;
        holder.AddChild(_mochiButton);
        row.AddChild(holder);
        _bubble = new SpeechBubble(bubbleWidth)
        {
            Speaker = _mochi,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Voice = App.Settings.Current.SoundVolume > 0,
        };
        row.AddChild(_bubble);
        if (App.Settings.Current.MochiTalks)
        {
            var bubble = _bubble;
            GetTree().CreateTimer(0.45).Timeout += () =>
            {
                if (IsInstanceValid(bubble) && bubble.IsInsideTree() && !bubble.Showing)
                {
                    bubble.Say(pages);
                }
            };
        }
        if (App.Library.All.Any(i => i.Kind == _kind && i.IsNew))
        {
            _mochi.Mood = MochiMood.Happy;
        }
        return row;
    }

    /// <summary>A on Mochi: finish the sentence, turn the page, or say something new.</summary>
    private void Talk()
    {
        if (_bubble == null || _mochi == null)
        {
            return;
        }
        _mochi.Poke();
        if (_bubble.Showing && (_bubble.Typing || _bubble.HasMore))
        {
            _bubble.Advance();
            return;
        }
        _mochi.Mood = MochiMood.Idle;
        _bubble.Say(_wasEmpty ? MochiTalk.Empty(_kind) : [MochiTalk.Next(_kind)]);
    }

    private void WireMochi()
    {
        if (_mochiButton == null || _grid == null || !IsInstanceValid(_mochiButton) || !_mochiButton.IsInsideTree())
        {
            return;
        }
        // Down from Mochi lands on the grid's remembered card; up from the first row reaches Mochi
        // (the grid leaves "up" pointing at the card itself there, so listen for it instead).
        _mochiButton.FocusNeighborLeft = _mochiButton.GetPath();
        _mochiButton.FocusNeighborRight = _mochiButton.GetPath();
        _mochiButton.FocusNeighborTop = _mochiButton.GetPath();
    }

    public override void _Input(InputEvent e)
    {
        if (!IsVisibleInTree() || App.TopOrNull != this)
        {
            return;
        }
        var focus = GetViewport().GuiGetFocusOwner();
        if (_mochiButton != null && _grid != null && _items.Count > 0)
        {
            if (focus == _mochiButton && e.IsActionPressed("ui_down"))
            {
                _grid.FocusItem(_grid.FocusedIndex);
                GetViewport().SetInputAsHandled();
            }
            else if (focus is ClipCard card && e.IsActionPressed("ui_up") && _grid.TileAt(0) is { } first
                     && card.Position.Y <= first.Position.Y + 1 && card.GetParent() == _grid)
            {
                _mochiButton.GrabFocus();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void BuildEmpty()
    {
        // Nothing yet: Mochi, large, explains how to make the first clip.
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 18);
        center.AddChild(col);
        if (App.Settings.Current.Mochi)
        {
            var banner = MochiBanner(150, 620, MochiTalk.Greeting(_kind));
            col.AddChild(banner);
        }
        else
        {
            var text = Clips && DesktopApp.Used && !App.Settings.Current.Clipping
                ? Loc.T("No clips yet, and clipping is off. Turn it on under Settings, Clipping.")
                : Clips
                ? Loc.F("No clips yet. In a game, press {0} to save the last {1} seconds.", MochiTalk.ClipBind(), App.Settings.Current.ClipSeconds)
                : Loc.F("No screenshots yet. In a game, press {0} to take one.", MochiTalk.ShotBind());
            var l = UiTheme.Label(text, 22, UiTheme.Dim, wrap: true);
            l.CustomMinimumSize = new Vector2(640, 0);
            l.HorizontalAlignment = HorizontalAlignment.Center;
            col.AddChild(l);
        }
    }

    public override void Refresh()
    {
        var total = App.Library.All.Count(i => i.Kind == _kind);
        if (_grid == null || total == 0 != _wasEmpty || !IsInstanceValid(_grid))
        {
            Rebuild();
            return;
        }
        var before = _items.Count;
        _items = Load();
        if (_items.Count == 0 != (before == 0))
        {
            Rebuild();
            return;
        }
        StopPreview();
        _grid.SetItems(_items);
        UpdateSummary(total);
    }

    protected override string? FocusKey() => GetViewport()?.GuiGetFocusOwner() is ClipCard c ? c.Item.Path : null;

    protected override bool RestoreFocusKey(string key)
    {
        if (_grid == null)
        {
            return false;
        }
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Path == key)
            {
                _grid.FocusItem(i);
                return true;
            }
        }
        return false;
    }

    public override void FocusDefault()
    {
        if (_grid != null && _items.Count > 0)
        {
            _grid.FocusItem(_grid.FocusedIndex);
        }
        else
        {
            _mochiButton?.GrabFocus();
        }
    }

    /// <summary>Focuses the card of a file (back from the player on another clip than it was opened on).</summary>
    public void FocusPath(string path) => RestoreFocusKey(path);

    private void Open(ClipItem item)
    {
        if (_selected != null)
        {
            if (!_selected.Remove(item.Path))
            {
                _selected.Add(item.Path);
            }
            Feedback.Play(Cue.Toggle);
            _grid?.RedrawBadges();
            return;
        }
        StopPreview();
        var index = Math.Max(0, _items.ToList().FindIndex(i => i.Path == item.Path));
        if (Clips)
        {
            if (!ClipPlayer.EngineAvailable(out var why))
            {
                App.Error("Can't play clips: " + why);
                return;
            }
            App.Push(new PlayerScreen(_items, index, this));
        }
        else
        {
            App.Push(new ShotScreen(_items, index, this));
        }
    }

    public override void OnAction(string action)
    {
        var card = GetViewport().GuiGetFocusOwner() as ClipCard;
        if (_selected != null)
        {
            if (action == Pad.Secondary)
            {
                SelectionMenu();
            }
            return;
        }
        if (action == Pad.Menu)
        {
            OpenFilter();
        }
        else if (card == null)
        {
            return;
        }
        else if (action == Pad.Tertiary)
        {
            ToggleFavourite(card);
        }
        else if (action == Pad.Secondary)
        {
            App.Push(ItemMenu.For(card.Item, this));
        }
    }

    private void ToggleFavourite(ClipCard card)
    {
        var on = !card.Item.Favourite;
        App.Library.SetFavourite(card.Item, on);
        if (on)
        {
            Feedback.Play(Cue.Star);
            card.StarBurst();
            _mochi?.React(MochiMood.Happy, 1.6);
        }
        else
        {
            Feedback.Play(Cue.Toggle);
        }
    }

    /// <summary>Mochi reacts to something that happened to a clip (deleted, trimmed, renamed).</summary>
    public void MochiReact(MochiMood mood, string? say = null)
    {
        _mochi?.React(mood);
        if (say != null && App.Settings.Current.MochiTalks)
        {
            _bubble?.Say(say);
        }
    }

    private static readonly Dictionary<string, string?> Covers = new();

    private static string? Cover(string gameDir)
    {
        if (!Covers.TryGetValue(gameDir, out var cover))
        {
            Covers[gameDir] = cover = GameArt.For(gameDir, Main.Instance.Paths.Home);
        }
        return cover;
    }

    private void OpenFilter()
    {
        var all = (Clips ? App.Library.Clips : App.Library.Screenshots).ToList();
        if (all.Count == 0)
        {
            return;
        }
        var options = new List<(string, Action)>();
        var pictures = new List<string?>();
        void Show(string label, string value, string? picture = null)
        {
            pictures.Add(picture);
            options.Add(((Filter == value ? "●  " : "○  ") + label, () =>
            {
                Filter = value;
                Rebuild();
            }));
        }
        Show(Loc.T("Everything") + $"  ({all.Count})", "all");
        Show(Loc.T("Favourites") + $"  ({all.Count(i => i.Favourite)})", "favourites");
        foreach (var g in all.GroupBy(i => i.Game).OrderByDescending(g => g.Count()))
        {
            // The game's cover, from what Steam keeps on this device.
            var cover = g.Key == ClipLibrary.Other ? null : Cover(Path.GetDirectoryName(g.First().Path)!);
            Show($"{(g.Key == ClipLibrary.Other ? Loc.T("Other") : g.Key)}  ({g.Count()})", g.Key, cover);
        }
        var sort = App.Settings.Current.Sort;
        var orders = Clips
            ? new[] { ("newest", "Newest first"), ("oldest", "Oldest first"), ("longest", "Longest first"), ("largest", "Largest first"), ("game", "By game") }
            : new[] { ("newest", "Newest first"), ("oldest", "Oldest first"), ("game", "By game") };
        var next = orders[(Array.FindIndex(orders, o => o.Item1 == sort) + 1) % orders.Length];
        var current = orders.FirstOrDefault(o => o.Item1 == sort, orders[0]);
        options.Add(($"{Loc.T("Order")}: {Loc.T(current.Item2)}  →  {Loc.T(next.Item2)}", () =>
        {
            App.Settings.Save(App.Settings.Current with { Sort = next.Item1 });
            Rebuild();
        }));
        if (all.Any(i => i.IsNew))
        {
            options.Add((Loc.T("Mark everything as seen"), () =>
            {
                App.Library.MarkAllSeen();
            }));
        }
        App.Push(new ChoicePage(Clips ? "Show which clips?" : "Show which screenshots?", options.ToArray())
        {
            Pictures = pictures.Any(p => p != null) ? pictures.ToArray() : null,
        });
    }

    // ---- silent preview on the focused card ----

    public override void _EnterTree()
    {
        GetViewport().GuiFocusChanged += OnFocus;
        App.AwakeChanged += OnAwake;
    }

    public override void _ExitTree()
    {
        if (GetViewport() is { } vp)
        {
            vp.GuiFocusChanged -= OnFocus;
        }
        App.AwakeChanged -= OnAwake;
        StopPreview();
        if (_selected != null)
        {
            _selected = null;
            ClipArt.Selecting = null;
        }
    }

    private void OnAwake(bool awake)
    {
        if (!awake)
        {
            StopPreview();
        }
    }

    private void OnFocus(Control c)
    {
        StopPreview();
        if (c is ClipCard row && _grid != null && IsAncestorOf(row))
        {
            ShutBanner(row.Position.Y > row.Size.Y * 0.5f);
        }
        else if (c == _mochiButton)
        {
            ShutBanner(false);
        }
        if (c is ClipCard card && Clips && IsAncestorOf(card) && App.Settings.Current.Previews && Anim.Enabled)
        {
            _previewing = card;
            _previewIn = 0.8;
        }
    }

    private void StopPreview()
    {
        _previewIn = -1;
        if (_previewing != null)
        {
            if (IsInstanceValid(_previewing))
            {
                _previewing.Preview(false);
            }
            _previewing = null;
            // Only stop what we started: the player page may own the player by now.
            if (App.TopOrNull is not (PlayerScreen or TrimScreen) && ClipPlayer.Instance.Active)
            {
                ClipPlayer.Instance.Stop();
            }
        }
    }

    public override void _Process(double delta)
    {
        if (_previewIn < 0 || _previewing == null)
        {
            return;
        }
        if (!IsVisibleInTree() || App.TopOrNull != this || !Main.Awake)
        {
            StopPreview();
            return;
        }
        _previewIn -= delta;
        if (_previewIn <= 0)
        {
            _previewIn = -1;
            var card = _previewing;
            if (IsInstanceValid(card) && card.HasFocus() && ClipPlayer.EngineAvailable(out _))
            {
                var item = card.Item;
                // Start a little before the end: that's where the moment usually is.
                var start = item.Duration > 14 ? item.Duration - 12 : 0;
                if (ClipPlayer.Instance.Play(item.Path, start, preview: true))
                {
                    card.Preview(true);
                }
            }
        }
    }
}

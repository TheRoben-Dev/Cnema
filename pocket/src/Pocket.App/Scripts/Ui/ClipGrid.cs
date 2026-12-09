using Pocket.Core;
using Godot;

namespace Pocket.App.Ui;

/// <summary>
/// A poster grid for a whole library section that only has tiles for the rows on screen (plus
/// one row either side, and the focused tile's neighbours). Tiles scrolled out are given the
/// next item to show instead of being freed and rebuilt, so a section of 10 000 titles costs
/// about as much as one of 50. It sits in a page's scroller like any other content: its height is
/// that of every row, so the scroller, the wheel, touch drags and the gliding focus all work as
/// before. Controller focus moves tile to tile through explicit neighbours, re-wired whenever the
/// set of tiles changes; the neighbour in the direction you press always exists already.
/// </summary>
public partial class ClipGrid : Control
{
    private readonly int _columns;
    private readonly float _cellW;
    private readonly float _gap;
    private readonly Func<ClipItem, ClipCard> _make;
    private readonly Dictionary<int, ClipCard> _live = new();
    private readonly Stack<ClipCard> _free = new();
    private IReadOnlyList<ClipItem> _items;
    private ScrollContainer? _scroll;
    private float _cellH;
    private (int From, int To) _window = (-1, -1);
    private int _focus;
    private int _settle;

    public ClipGrid(IReadOnlyList<ClipItem> items, int columns, float cellWidth, float gap, Func<ClipItem, ClipCard> make)
    {
        _items = items;
        _columns = Math.Max(1, columns);
        _cellW = cellWidth;
        _gap = gap;
        _make = make;
        MouseFilter = MouseFilterEnum.Pass;
        FocusMode = FocusModeEnum.None;
    }

    public IReadOnlyList<ClipItem> Items => _items;

    /// <summary>Index of the item last focused in the grid (where focus returns).</summary>
    public int FocusedIndex => Math.Clamp(_focus, 0, Math.Max(0, _items.Count - 1));

    /// <summary>The tile showing an item, if it has one now.</summary>
    public ClipCard? TileAt(int index) => _live.GetValueOrDefault(index);

    /// <summary>Redraws the marks on every card on screen (selection changed).</summary>
    public void RedrawBadges()
    {
        foreach (var card in _live.Values)
        {
            card.RedrawBadges();
        }
    }

    private int Rows => (_items.Count + _columns - 1) / _columns;

    private float RowH => _cellH + _gap;

    public override void _Ready()
    {
        for (var n = GetParent(); n != null; n = n.GetParent())
        {
            if (n is ScrollContainer s)
            {
                _scroll = s;
                break;
            }
        }
        Measure();
        Update(force: true);
    }

    public override void _EnterTree() => GetViewport().GuiFocusChanged += OnFocus;

    public override void _ExitTree()
    {
        if (GetViewport() is { } vp)
        {
            vp.GuiFocusChanged -= OnFocus;
        }
    }

    /// <summary>Row height from a real tile (art plus caption, as the fonts measure on this screen).</summary>
    private void Measure()
    {
        if (_items.Count == 0)
        {
            CustomMinimumSize = Vector2.Zero;
            return;
        }
        var probe = _live.Values.FirstOrDefault() ?? Take(_items[0]);
        var h = probe.MeasuredHeight;
        if (!_live.ContainsValue(probe))
        {
            Release(probe);
        }
        if (Math.Abs(h - _cellH) < 0.5f)
        {
            return;
        }
        _cellH = h;
        CustomMinimumSize = new Vector2(_columns * (_cellW + _gap) - _gap, Rows * RowH - _gap);
        foreach (var (i, tile) in _live)
        {
            Place(tile, i);
        }
    }

    private void OnFocus(Control c)
    {
        if (c is ClipCard t && t.GetParent() == this)
        {
            foreach (var (i, tile) in _live)
            {
                if (tile == t)
                {
                    _focus = i;
                    Update(force: false);
                    return;
                }
            }
        }
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            return;
        }
        // Fonts can settle a frame or two after the first layout: re-measure early on.
        if (_settle < 4)
        {
            _settle++;
            Measure();
        }
        Update(force: false);
    }

    /// <summary>Focuses the item at <paramref name="index"/>, making its tile first if needed.</summary>
    public void FocusItem(int index)
    {
        if (_items.Count == 0)
        {
            return;
        }
        _focus = Math.Clamp(index, 0, _items.Count - 1);
        Update(force: true);
        _live.GetValueOrDefault(_focus)?.GrabFocus();
    }

    /// <summary>
    /// The same items again with fresh badges and progress (back from the player), or a new list
    /// (a library refresh): the tiles on screen are re-filled, nothing is rebuilt.
    /// </summary>
    public void SetItems(IReadOnlyList<ClipItem> items)
    {
        var focusedId = _items.Count > 0 ? _items[FocusedIndex].Path : null;
        _items = items;
        if (focusedId != null && (_focus >= items.Count || items[_focus].Path != focusedId))
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].Path == focusedId)
                {
                    _focus = i;
                    break;
                }
            }
        }
        _focus = FocusedIndex;
        var hadFocus = _live.Values.FirstOrDefault(t => t.HasFocus()) is not null;
        CustomMinimumSize = new Vector2(_columns * (_cellW + _gap) - _gap, Math.Max(0, Rows * RowH - _gap));
        foreach (var (i, tile) in _live.ToList())
        {
            if (i < items.Count)
            {
                tile.Bind(items[i]);
            }
        }
        _window = (-1, -1);
        Update(force: true);
        if (hadFocus)
        {
            _live.GetValueOrDefault(_focus)?.GrabFocus();
        }
    }

    /// <summary>Indexes that should have a tile: the rows on screen plus a row either side, and the focused tile's rows.</summary>
    private (int From, int To) WantedRows()
    {
        var rows = Rows;
        if (rows == 0 || _cellH <= 0)
        {
            return (0, -1);
        }
        int first, last;
        if (_scroll != null && _scroll.Size.Y > 0)
        {
            var top = _scroll.GetGlobalPosition().Y - GetGlobalPosition().Y;
            first = (int)Math.Floor(top / RowH) - 1;
            last = (int)Math.Floor((top + _scroll.Size.Y) / RowH) + 1;
        }
        else
        {
            var fr = _focus / _columns;
            (first, last) = (fr - 2, fr + 6);
        }
        return (Math.Clamp(first, 0, rows - 1), Math.Clamp(last, 0, rows - 1));
    }

    private void Update(bool force)
    {
        var (first, last) = WantedRows();
        var focusRow = _focus / _columns;
        var window = (first, last);
        if (!force && window == _window && _live.ContainsKey(_focus))
        {
            return;
        }
        _window = window;
        var want = new HashSet<int>();
        void AddRow(int row)
        {
            if (row < 0 || row >= Rows)
            {
                return;
            }
            for (var c = 0; c < _columns; c++)
            {
                var i = row * _columns + c;
                if (i < _items.Count)
                {
                    want.Add(i);
                }
            }
        }
        for (var r = first; r <= last; r++)
        {
            AddRow(r);
        }
        // The focused tile and every tile it can move to (down from a short last row lands on the last item).
        AddRow(focusRow - 1);
        AddRow(focusRow);
        AddRow(focusRow + 1);
        if (_items.Count > 0)
        {
            want.Add(_items.Count - 1);
        }
        var changed = false;
        foreach (var i in _live.Keys.ToList())
        {
            if (!want.Contains(i) && !_live[i].HasFocus())
            {
                Release(_live[i]);
                _live.Remove(i);
                changed = true;
            }
        }
        foreach (var i in want)
        {
            if (!_live.ContainsKey(i))
            {
                var tile = Take(_items[i]);
                _live[i] = tile;
                Place(tile, i);
                changed = true;
            }
        }
        if (changed || force)
        {
            Wire();
        }
    }

    private ClipCard Take(ClipItem item)
    {
        if (_free.TryPop(out var tile))
        {
            tile.Bind(item);
            tile.Visible = true;
            return tile;
        }
        tile = _make(item);
        AddChild(tile);
        return tile;
    }

    private void Release(ClipCard tile)
    {
        // Kept in the tree (hidden) for the next row to reuse: no free, no rebuild.
        tile.Visible = false;
        _free.Push(tile);
    }

    private void Place(ClipCard tile, int i)
    {
        var (row, col) = (i / _columns, i % _columns);
        tile.Position = new Vector2(col * (_cellW + _gap), row * RowH);
        tile.Size = new Vector2(_cellW, _cellH);
    }

    /// <summary>Row-major neighbours like <see cref="Focus.Grid"/>, among the tiles that exist.</summary>
    private void Wire()
    {
        var count = _items.Count;
        var lastRowStart = (count - 1) / _columns * _columns;
        foreach (var (i, c) in _live)
        {
            var self = c.GetPath();
            NodePath At(int j) => _live.TryGetValue(j, out var t) ? t.GetPath() : self;
            var col = i % _columns;
            c.FocusNeighborLeft = col > 0 ? At(i - 1) : self;
            c.FocusNeighborRight = col < _columns - 1 && i + 1 < count ? At(i + 1) : self;
            c.FocusNeighborTop = i - _columns >= 0 ? At(i - _columns) : self;
            var down = i + _columns;
            c.FocusNeighborBottom = down < count ? At(down) : i < lastRowStart ? At(count - 1) : self;
            c.FocusPrevious = i > 0 ? At(i - 1) : self;
            c.FocusNext = i < count - 1 ? At(i + 1) : self;
        }
    }
}

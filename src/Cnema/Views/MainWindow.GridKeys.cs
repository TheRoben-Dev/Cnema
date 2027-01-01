using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Cnema.Controls;
using Cnema.ViewModels;

namespace Cnema.Views;

// The library with the keyboard: arrows move the highlight from clip to clip (and up into the Worth a rewatch
// shelf), Space or Enter opens the one it's on. Settings, Library, "Browse clips with the keyboard".
public partial class MainWindow
{
    /// <summary>The clip the keyboard is on. Kept by video, not by card: cards are reused when the list scrolls or refreshes.</summary>
    private VideoItemViewModel? _keyItem;
    /// <summary>Space or Enter is still down since it opened a clip: its key repeat must not pause the clip that just started.</summary>
    private Key? _openKeyHeld;

    private void SetUpGridKeys()
    {
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == _openKeyHeld) _openKeyHeld = null; }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => _openKeyHeld = null;
        // A click moves the keyboard's place too.
        GridScroller.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (CardAt(e.Source)?.DataContext is VideoItemViewModel v) _keyItem = v;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static Button? CardAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("card"));

    private bool InShelf(Visual card) => ShelfScroll.IsVisualAncestorOf(card);

    private List<Button> ShelfCards() => !ShelfPanel.IsEffectivelyVisible ? new()
        : ShelfScroll.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("card")).ToList();

    /// <summary>Controls that use the arrow keys themselves keep them.</summary>
    private static bool UsesArrows(object? source) => source is Visual v && v.GetSelfAndVisualAncestors()
        .Any(a => a is ListBox or ComboBox or ComboBoxItem or Slider or TextBox or MenuBase or MenuItem or TabStrip or FlyoutPresenter);

    private bool HandleShotsKey(MainViewModel vm, KeyEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBox>(includeSelf: true) is not null && e.Key != Key.Right)
        {
            // Moving along the sidebar's lists picks clips to show.
            if (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Space or Key.Enter) vm.CloseShotsCommand.Execute(null);
            return false;
        }
        return ShotsLazy.Child is ScreenshotsPanel shots && shots.HandleKey(e);
    }

    private bool HandleGridKey(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.Features.KeyboardBrowse || e.KeyModifiers != KeyModifiers.None) return false;
        var card = CardAt(e.Source);
        if (e.Key is Key.Space or Key.Enter)
        {
            // Only on a card: everywhere else these keys press the button that has the focus.
            if (card?.DataContext is not VideoItemViewModel item || !ReferenceEquals(card, e.Source)) return false;
            if (_openKeyHeld == e.Key) return true;
            _openKeyHeld = e.Key;
            _keyItem = item;
            vm.OpenCommand.Execute(item);
            return true;
        }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return false;
        if (UsesArrows(e.Source))
        {
            // From the sidebar's lists, Right steps into the clips; they have no use for it themselves.
            if (e.Key != Key.Right || (e.Source as Visual)?.FindAncestorOfType<ListBox>(includeSelf: true) is null) return false;
            return StartGrid(vm);
        }
        if (card is not null && InShelf(card)) return MoveInShelf(vm, card, e.Key);

        if (vm.Videos.Count == 0) return false;
        var at = card?.DataContext is VideoItemViewModel on ? vm.Videos.IndexOf(on) : -1;
        // The focused card may have been put away while the list was scrolled by hand: go on from the clip, unless it's
        // off screen now, then from what is on screen.
        if ((at < 0 || !OnScreen(at)) && _keyItem is not null) at = vm.Videos.IndexOf(_keyItem);
        if (at < 0 || !OnScreen(at))
        {
            if (e.Key is Key.Home) return FocusVideo(vm, 0);
            if (e.Key is Key.End) return FocusVideo(vm, vm.Videos.Count - 1);
            return StartGrid(vm);
        }

        var layout = (CardGridLayout)VideoGrid.Layout!;
        var (columns, last) = (layout.Columns, vm.Videos.Count - 1);
        var page = columns * Math.Max(1, (int)(GridScroller.Viewport.Height / ((layout.RectOf(0)?.Height ?? 250) + layout.Spacing)));
        switch (e.Key)
        {
            case Key.Left: at = Math.Max(0, at - 1); break;
            case Key.Right: at = Math.Min(last, at + 1); break;
            case Key.Up when at < columns: return LeaveTop(vm, at);
            case Key.Up: at -= columns; break;
            // From the row above a shorter last row: to its last clip.
            case Key.Down: at = at + columns <= last ? at + columns : at / columns < last / columns ? last : at; break;
            case Key.Home: at = 0; break;
            case Key.End: at = last; break;
            case Key.PageUp: at = at - page >= 0 ? at - page : at % columns; break;
            case Key.PageDown: at = Math.Min(last, at + page); break;
        }
        return FocusVideo(vm, at);
    }

    /// <summary>Is any part of this clip's card in view?</summary>
    private bool OnScreen(int index)
    {
        if ((VideoGrid.Layout as CardGridLayout)?.RectOf(index) is not { } r) return false;
        var top = VideoGrid.Bounds.Y + r.Y - GridScroller.Offset.Y;
        return top + r.Height > 0 && top < GridScroller.Viewport.Height;
    }

    /// <summary>Puts the highlight on the clip the keyboard was on, if it's in view, or else the first whole one that is.</summary>
    private bool StartGrid(MainViewModel vm)
    {
        if (vm.Videos.Count == 0 || VideoGrid.Layout is not CardGridLayout layout) return false;
        if (_keyItem is not null && vm.Videos.IndexOf(_keyItem) is var known and >= 0 && OnScreen(known)) return FocusVideo(vm, known);
        if (layout.RectOf(0) is not { } first) return false;
        var above = GridScroller.Offset.Y - VideoGrid.Bounds.Y;
        var row = Math.Max(0, (int)Math.Ceiling((above - 1) / (first.Height + layout.Spacing)));
        return FocusVideo(vm, Math.Min(vm.Videos.Count - 1, row * layout.Columns));
    }

    /// <summary>Down or Enter in the search box: to the first result.</summary>
    private bool EnterGridFromSearch(MainViewModel vm) =>
        vm.Features.KeyboardBrowse && !vm.IsPlayerOpen && !vm.IsMiniPlayerOpen && vm.Videos.Count > 0 && FocusVideo(vm, 0);

    /// <summary>Scrolls the clip into view and gives its card the focus; the highlight glides there.</summary>
    private bool FocusVideo(MainViewModel vm, int index)
    {
        if (index < 0 || index >= vm.Videos.Count || VideoGrid.Layout is not CardGridLayout layout) return false;
        UpdateLayout(); // a list that was just filtered isn't laid out yet
        if (layout.RectOf(index) is not { } r) return false;
        const double margin = 16;
        var top = VideoGrid.Bounds.Y + r.Y;
        var (offset, view) = (GridScroller.Offset.Y, GridScroller.Viewport.Height);
        var want = top - margin < offset || r.Height + 2 * margin > view ? top - margin
            : top + r.Height + margin > offset + view ? top + r.Height + margin - view : offset;
        ScrollGrid(Math.Clamp(want, 0, Math.Max(0, GridScroller.Extent.Height - view)));
        UpdateLayout();
        _keyItem = vm.Videos[index];
        if (VideoGrid.TryGetElement(index)?.GetSelfAndVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("card")) is not { } card)
            return false;
        FocusCard(card);
        return true;
    }

    private void FocusCard(Button card)
    {
        // A reused card can already have the focus under another clip: focus it afresh, so the highlight hears of it.
        if (card.IsFocused) FocusManager?.ClearFocus();
        card.Focus(NavigationMethod.Directional);
    }

    /// <summary>Up from the first row: into the Worth a rewatch shelf when it's there, otherwise just to the very top.</summary>
    private bool LeaveTop(MainViewModel vm, int at)
    {
        var shelf = ShelfCards();
        if (shelf.Count == 0)
        {
            FocusVideo(vm, at);
            ScrollGrid(0);
            return true;
        }
        var x = VideoGrid.Bounds.X + ((VideoGrid.Layout as CardGridLayout)?.RectOf(at)?.Center.X ?? 0);
        ScrollGrid(Math.Max(0, Math.Min(GridScroller.Offset.Y, TopOf(ShelfPanel) - 90)));
        FocusCard(shelf.MinBy(b => Math.Abs(CenterX(b) - x))!);
        return true;
    }

    private bool MoveInShelf(MainViewModel vm, Button card, Key key)
    {
        var shelf = ShelfCards();
        var at = shelf.IndexOf(card);
        switch (key)
        {
            case Key.Down when vm.Videos.Count > 0 && VideoGrid.Layout is CardGridLayout layout:
                var x = CenterX(card) - VideoGrid.Bounds.X;
                return FocusVideo(vm, Enumerable.Range(0, Math.Min(layout.Columns, vm.Videos.Count)).MinBy(i => Math.Abs((layout.RectOf(i)?.Center.X ?? 0) - x)));
            case Key.Up: ScrollGrid(0); return true;
            case Key.Left: at--; break;
            case Key.Right: at++; break;
            case Key.Home: at = 0; break;
            case Key.End: at = shelf.Count - 1; break;
            default: return false;
        }
        if (at < 0 || at >= shelf.Count) return true;
        FocusCard(shelf[at]); // the shelf scrolls sideways to what gets the focus
        return true;
    }

    private double CenterX(Visual v) => v.TranslatePoint(new Point(v.Bounds.Width / 2, 0), GridScroller)?.X ?? 0;
    private double TopOf(Visual v) => (v.TranslatePoint(default, GridScroller)?.Y ?? 0) + GridScroller.Offset.Y;

    // ---------- scrolling ----------

    private double _slide;
    private TimeSpan? _slideLast;
    private bool _sliding;

    /// <summary>
    /// Scrolls the library to <paramref name="y"/>. The list is there at once (so the card to focus exists), and its
    /// picture slides the rest of the way in a moment; held-down arrows add up into one smooth movement.
    /// </summary>
    private void ScrollGrid(double y)
    {
        var from = GridScroller.Offset.Y;
        if (Math.Abs(y - from) < 0.5) return;
        GridScroller.Offset = new Vector(0, y);
        if (GridScroller.Content is not Control content || Vm is not { ReducedMotion: false }) return;
        // Only as far as the rows that are kept ready around the view; a longer way starts nearer.
        var reach = GridScroller.Viewport.Height * 0.6;
        _slide = Math.Clamp(_slide + GridScroller.Offset.Y - from, -reach, reach);
        content.RenderTransform = new TranslateTransform(0, _slide);
        if (_sliding) return;
        _sliding = true;
        _slideLast = null;
        RequestAnimationFrame(SlideGrid);
    }

    private void SlideGrid(TimeSpan now)
    {
        var dt = _slideLast is { } l ? Math.Clamp((now - l).TotalSeconds, 0, 1 / 30.0) : 1 / 60.0;
        _slideLast = now;
        _slide *= Math.Exp(-dt * 20);
        var done = Math.Abs(_slide) < 0.5;
        if (done) _slide = 0;
        if (GridScroller.Content is Control content) content.RenderTransform = done ? null : new TranslateTransform(0, _slide);
        if (done) _sliding = false;
        else RequestAnimationFrame(SlideGrid);
    }

    /// <summary>After the Quick player closes from the keyboard: back on the clip that was playing, which may not be the one it started with.</summary>
    private void ReturnToGrid(MainViewModel vm, VideoItemViewModel? watched)
    {
        if (!vm.Features.KeyboardBrowse || watched is null) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (vm.IsMiniPlayerOpen || vm.IsPlayerOpen || vm.Videos.IndexOf(watched) is not (var i and >= 0)) return;
            FocusVideo(vm, i);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }
}

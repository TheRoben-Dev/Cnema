using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Cnema.Controls;
using Cnema.ViewModels;

namespace Cnema.Views;

/// <summary>The Screenshots page, built the first time it's shown (see <see cref="Controls.LazyView"/>).</summary>
public partial class ScreenshotsPanel : UserControl
{
    private readonly ItemsRepeater _grid;
    private readonly ScrollViewer _scroll;
    /// <summary>The picture the keyboard is on.</summary>
    private ShotViewModel? _at;

    public ScreenshotsPanel()
    {
        AvaloniaXamlLoader.Load(this);
        _grid = this.FindControl<ItemsRepeater>("ShotGrid")!;
        _scroll = this.FindControl<ScrollViewer>("ShotScroll")!;
        // Under the Windows caption buttons, like the library's.
        if (OperatingSystem.IsWindows())
            foreach (var bar in new[] { this.FindControl<Grid>("Toolbar")!, this.FindControl<Grid>("ViewerBar")! })
                bar.Margin = new Thickness(bar.Margin.Left, bar.Margin.Top, 150, bar.Margin.Bottom);
        AddHandler(ContextRequestedEvent, OnMenuRequested, RoutingStrategies.Tunnel);
        _grid.ElementPrepared += (_, e) => _ = (e.Element.DataContext as ShotViewModel)?.ShowThumbAsync();
        _grid.ElementClearing += (_, e) => (e.Element.DataContext as ShotViewModel)?.DropThumb();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>A key while the page is open. True when it was used here.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (Vm is not { } vm) return false;
        var plain = e.KeyModifiers == KeyModifiers.None;
        if (e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            vm.CopyShotCommand.Execute(vm.OpenShot ?? Focused);
            return true;
        }
        if (!plain) return false;
        // A button the keyboard is on (in the sidebar, say) keeps the keys that press it.
        if (e.Key is Key.Space or Key.Enter && Focused is null && e.Source is Button) return false;
        if (vm.OpenShot is { } open)
        {
            switch (e.Key)
            {
                case Key.Left: vm.StepShot(-1); break;
                case Key.Right: vm.StepShot(1); break;
                case Key.Home: vm.StepShot(-vm.ShotItems.Count); break;
                case Key.End: vm.StepShot(vm.ShotItems.Count); break;
                case Key.Delete or Key.Back: vm.DeleteShotCommand.Execute(null); break;
                case Key.Escape or Key.Space:
                    vm.CloseShotCommand.Execute(null);
                    Dispatcher.UIThread.Post(() => Focus(vm.ShotItems.IndexOf(open)), DispatcherPriority.Background);
                    break;
                default: return false;
            }
            return true;
        }
        if (e.Key == Key.Escape) { vm.CloseShotsCommand.Execute(null); return true; }
        if (Focused is { } shot)
        {
            if (e.Key is Key.Space or Key.Enter) { _at = shot; vm.ViewShotCommand.Execute(shot); return true; }
            if (e.Key is Key.Delete or Key.Back)
            {
                var i = vm.ShotItems.IndexOf(shot);
                vm.DeleteShotCommand.Execute(shot);
                Dispatcher.UIThread.Post(() => Focus(Math.Min(i, vm.ShotItems.Count - 1)), DispatcherPriority.Background);
                return true;
            }
        }
        var (last, layout) = (vm.ShotItems.Count - 1, (CardGridLayout)_grid.Layout!);
        if (last < 0 || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return false;
        var at = (Focused ?? _at) is { } s ? vm.ShotItems.IndexOf(s) : -1;
        var page = layout.Columns * Math.Max(1, (int)(_scroll.Viewport.Height / ((layout.RectOf(0)?.Height ?? 200) + layout.Spacing)));
        Focus(at < 0 ? e.Key == Key.End ? last : 0 : e.Key switch
        {
            Key.Left => Math.Max(0, at - 1),
            Key.Right => Math.Min(last, at + 1),
            Key.Up => at >= layout.Columns ? at - layout.Columns : at,
            Key.Down => at + layout.Columns <= last ? at + layout.Columns : at / layout.Columns < last / layout.Columns ? last : at,
            Key.Home => 0,
            Key.End => last,
            Key.PageUp => at >= page ? at - page : at % layout.Columns,
            _ => Math.Min(last, at + page),
        });
        return true;
    }

    private static Button? CardIn(Visual? v) => v?.GetSelfAndVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("shot"));

    private ShotViewModel? Focused =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button b && b.Classes.Contains("shot") ? b.DataContext as ShotViewModel : null;

    private void Focus(int index)
    {
        if (Vm is not { } vm || index < 0 || index >= vm.ShotItems.Count) return;
        UpdateLayout();
        if ((_grid.Layout as CardGridLayout)?.RectOf(index) is not { } r) return;
        var (top, offset, view) = (_grid.Bounds.Y + r.Y, _scroll.Offset.Y, _scroll.Viewport.Height);
        if (top - 8 < offset) _scroll.Offset = new Vector(0, Math.Max(0, top - 8));
        else if (top + r.Height + 8 > offset + view) _scroll.Offset = new Vector(0, top + r.Height + 8 - view);
        UpdateLayout();
        _at = vm.ShotItems[index];
        if (CardIn(_grid.TryGetElement(index)) is not { } card) return;
        if (card.IsFocused) TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        card.Focus(NavigationMethod.Directional);
    }

    private static ShotViewModel? ShotOf(object? sender) => (sender as Control)?.DataContext as ShotViewModel;
    private void OnOpenClick(object? sender, RoutedEventArgs e) => Vm?.ViewShotCommand.Execute(ShotOf(sender));
    private void OnCopyClick(object? sender, RoutedEventArgs e) => Vm?.CopyShotCommand.Execute(ShotOf(sender));
    private void OnRevealClick(object? sender, RoutedEventArgs e) => Vm?.RevealShotCommand.Execute(ShotOf(sender));
    private void OnSendClick(object? sender, RoutedEventArgs e) => Vm?.SendShotCommand.Execute(ShotOf(sender));
    private void OnOpenLinkClick(object? sender, RoutedEventArgs e) { if (ShotOf(sender) is { } s) Vm?.OpenInLightcone(s.AsEntry()); }
    private void OnCopyLinkClick(object? sender, RoutedEventArgs e) { if (ShotOf(sender) is { } s) _ = Vm?.CopyLightconeLinkOf(s.AsEntry()); }
    private void OnEditCaptionClick(object? sender, RoutedEventArgs e) { if (ShotOf(sender) is { } s) _ = Vm?.EditLightconeCaptionAsync(s); }
    private void OnPrivateClick(object? sender, RoutedEventArgs e) { if (ShotOf(sender) is { } s) _ = Vm?.ToggleLightconePrivateAsync(s.AsEntry()); }

    /// <summary>Runs before the card's own handler opens the menu; the menu has no DataContext yet then.</summary>
    private void OnMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        var card = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("shot"));
        if (Vm is not { } vm || card is not { DataContext: ShotViewModel shot, ContextMenu: { } menu }) return;
        var there = vm.HasLightconeLink(shot.AsEntry());
        foreach (var mi in menu.Items.OfType<MenuItem>())
            switch (mi.Tag as string)
            {
                case "send": mi.IsVisible = vm.ShowLightconeShots; break;
                case "link": mi.IsVisible = there; break;
                case "private":
                    mi.IsVisible = there && vm.LightconeCanHide;
                    mi.Header = vm.IsPrivateInLightcone(shot.AsEntry()) ? T("Make public in Lightcone") : T("Make private in Lightcone");
                    break;
            }
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e) => Vm?.DeleteShotCommand.Execute(ShotOf(sender));
}

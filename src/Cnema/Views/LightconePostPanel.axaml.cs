using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Cnema.ViewModels;

namespace Cnema.Views;

/// <summary>Posting to Lightcone: a caption and who sees it. Built the first time it's shown (see <see cref="Controls.LazyView"/>).</summary>
public partial class LightconePostPanel : UserControl
{
    private MainViewModel? _vm;

    public LightconePostPanel() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVmChanged;
        FocusCaption();
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LightconePost)) FocusCaption();
    }

    /// <summary>Straight to writing: the first caption box gets the keyboard.</summary>
    private void FocusCaption()
    {
        if (_vm?.LightconePost is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible) is not { } box) return;
                box.Focus();
                box.CaretIndex = box.Text?.Length ?? 0;
            }, DispatcherPriority.Background);
    }
}

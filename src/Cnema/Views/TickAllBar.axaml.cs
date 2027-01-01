using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Cnema.Views;

/// <summary>"Select all" and how many are ticked, above the list in Smart rename, Clean up, Make room and Merge folders.</summary>
public partial class TickAllBar : UserControl
{
    public TickAllBar() => AvaloniaXamlLoader.Load(this);
}

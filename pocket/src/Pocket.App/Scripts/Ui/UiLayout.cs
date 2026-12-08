namespace Pocket.App.Ui;

/// <summary>
/// Savefile Pocket has one layout, made for a controller and a handheld's screen. On a desktop it
/// opens in a window where the mouse works too. (Kept as a type so shared controls can ask.)
/// </summary>
public static class UiLayout
{
    /// <summary>Always false: there is no separate desktop layout.</summary>
    public static bool Desktop => false;
}

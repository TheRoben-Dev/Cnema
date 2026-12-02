using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Cnema.Controls;

public static class Converters
{
    public static readonly IValueConverter NavIcon = new FuncValueConverter<Cnema.ViewModels.NavKind, Geometry?>(kind =>
        Lookup(kind switch
        {
            Cnema.ViewModels.NavKind.All => "IcLibrary",
            Cnema.ViewModels.NavKind.Favorites => "IcStar",
            _ => "IcFolder",
        }));

    /// <summary>Caps for mono data lines (Nightgrid), in the language's own casing rules.</summary>
    public static readonly IValueConverter Upper = new FuncValueConverter<string?, string?>(s => s?.ToUpper(System.Globalization.CultureInfo.CurrentCulture));
    public static readonly IValueConverter BoolToOpacity = new FuncValueConverter<bool, double>(v => v ? 1 : 0);
    public static readonly IValueConverter IsZero = new FuncValueConverter<double, bool>(v => v <= 0);

    /// <summary>Width (minus card padding) → 16:9 height.</summary>
    public static readonly IValueConverter SixteenByNine = new FuncValueConverter<double, double>(w =>
        Math.Max(0, (w - 16) * 9 / 16));

    private static Geometry? Lookup(string key) =>
        Avalonia.Application.Current?.TryFindResource(key, out var r) == true ? r as Geometry : null;
}

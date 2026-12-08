using Godot;

namespace Pocket.App.Ui;

/// <summary>One look: Savefile's violet identity in dark or light. Flat colours only, no gradients.</summary>
public sealed record ThemeSpec(string Id, string Label)
{
    public Color Bg { get; init; }
    public Color Panel { get; init; }
    public Color PanelHi { get; init; }
    public Color Line { get; init; }
    public Color Accent { get; init; }
    public Color Text { get; init; }
    public Color Dim { get; init; }
    public Color Good { get; init; }
    public Color Warn { get; init; }
    public Color Bad { get; init; }
    public Color Info { get; init; }
    public Color Shell { get; init; }
    public bool Light { get; init; }
    public int Radius { get; init; } = 16;
}

/// <summary>Themes built in code (no .tres to drift out of sync).</summary>
public static class UiTheme
{
    public static readonly IReadOnlyList<ThemeSpec> Themes =
    [
        // Dark, but not too dark: a soft violet-grey night.
        new("dark", "Dark")
        {
            Bg = new("1c1a26"), Panel = new("282536"), PanelHi = new("353148"), Line = new("423d5a"),
            Accent = new("8e6bff"), Text = new("f3f0fc"), Dim = new("a9a3c2"),
            Good = new("5fd39a"), Warn = new("f4b860"), Bad = new("ff6b7d"), Info = new("7cc4ff"),
            Shell = new("3a3650"),
        },
        new("light", "Light")
        {
            Bg = new("f3f0fb"), Panel = new("ffffff"), PanelHi = new("e9e3fa"), Line = new("d6cdee"),
            Accent = new("7652ee"), Text = new("231d38"), Dim = new("6b6488"),
            Good = new("1f9d63"), Warn = new("b8760a"), Bad = new("d63a52"), Info = new("2a78c8"),
            Shell = new("cfc6ea"), Light = true,
        },
    ];

    /// <summary>Favourites are flat gold everywhere.</summary>
    public static readonly Color Gold = new("ffd166");

    /// <summary>Savefile violet, whatever the theme (Mochi, the logo).</summary>
    public static readonly Color Violet = new("8e6bff");

    public static ThemeSpec Spec { get; private set; } = Themes[0];

    public static Color Bg => Spec.Bg;
    public static Color Panel => Spec.Panel;
    public static Color PanelHi => Spec.PanelHi;
    public static Color Accent => Spec.Accent;
    public static Color Text => Spec.Text;
    public static Color Dim => Spec.Dim;
    public static Color Good => Spec.Good;
    public static Color Warn => Spec.Warn;
    public static Color Bad => Spec.Bad;
    public static Color Info => Spec.Info;
    public static Color Line => Spec.Line;
    public static string Name => Spec.Id;

    // Looks Savefile Pocket doesn't have (shared controls ask).
    public static bool Terminal => false;
    public static bool Nightgrid => false;
    public static bool Poly3D => false;
    public static bool Mono => false;

    /// <summary>Text colour for focused/pressed controls: brighter than Text on dark themes.</summary>
    public static Color Bright => Spec.Light ? Spec.Text : Colors.White;

    /// <summary>Accent used for text (values, labels): lifted on dark themes, as-is on light ones.</summary>
    public static Color AccentText => Spec.Light ? Accent : Accent.Lightened(0.32f);

    /// <summary>Text drawn on an accent fill.</summary>
    public static Color OnAccent => Colors.White;

    private static Font? _font;
    private static Font? _bold;

    /// <summary>Selects the palette ("dark", "light" or "system"). Main rebuilds the UI after a change.</summary>
    public static void Use(string name)
    {
        if (name is not ("dark" or "light"))
        {
            name = DisplayServer.IsDarkModeSupported() && !DisplayServer.IsDarkMode() ? "light" : "dark";
        }
        Spec = Themes.First(t => t.Id == name);
        _font ??= Weight(650);
        _bold ??= Weight(800);
    }

    /// <summary>Nunito (SIL OFL 1.1, bundled under Assets/Fonts): round and friendly, readable at arm's length.</summary>
    private static Font? Weight(int weight)
    {
        const string path = "res://Assets/Fonts/Nunito.ttf";
        if (!ResourceLoader.Exists(path))
        {
            return null;
        }
        var file = GD.Load<FontFile>(path);
        return new FontVariation
        {
            BaseFont = file,
            VariationOpentype = new Godot.Collections.Dictionary { [TextServerManager.GetPrimaryInterface().NameToTag("wght")] = weight },
        };
    }

    /// <summary>Drops the cached fonts at quit (see Main._ExitTree).</summary>
    public static void ReleaseFonts()
    {
        _font?.Dispose();
        _bold?.Dispose();
        _font = _bold = null;
    }

    public const int FontSize = 20;
    public const int TitleSize = 34;
    public const int SmallSize = 15;

    /// <summary>The font in use (or Godot's fallback).</summary>
    public static Font CurrentFont => _font ?? ThemeDB.FallbackFont;

    /// <summary>The heavy weight, for headings and Mochi's speech.</summary>
    public static Font BoldFont => _bold ?? CurrentFont;

    public static Theme Build()
    {
        var t = new Theme { DefaultFontSize = FontSize };
        if (_font != null)
        {
            t.DefaultFont = _font;
        }

        foreach (var type in new[] { "Button", "CheckButton" })
        {
            t.SetStylebox("normal", type, Box(Panel, 0));
            t.SetStylebox("hover", type, Box(PanelHi, 0));
            t.SetStylebox("pressed", type, Box(Spec.Light ? PanelHi.Darkened(0.06f) : Accent.Darkened(0.45f), 0));
            t.SetStylebox("disabled", type, Box(Spec.Light ? Panel.Darkened(0.04f) : Panel.Darkened(0.2f), 0));
            // Focus is drawn by the shared, sliding FocusHighlight, not per control.
            t.SetStylebox("focus", type, new StyleBoxEmpty());
            t.SetColor("font_color", type, Text);
            t.SetColor("font_hover_color", type, Text);
            t.SetColor("font_focus_color", type, Bright);
            t.SetColor("font_pressed_color", type, Bright);
            t.SetColor("font_disabled_color", type, Spec.Light ? Dim.Lightened(0.3f) : Dim.Darkened(0.3f));
        }
        t.SetConstant("h_separation", "Button", 12);

        t.SetColor("font_color", "Label", Text);
        t.SetStylebox("panel", "PanelContainer", Box(Panel, 0));
        t.SetStylebox("panel", "Panel", Box(Panel, 0));

        t.SetStylebox("background", "ProgressBar", Pill(Spec.Light ? PanelHi : Bg, 0, 0));
        t.SetStylebox("fill", "ProgressBar", Pill(Accent, 0, 0));

        foreach (var bar in new[] { "VScrollBar", "HScrollBar" })
        {
            t.SetStylebox("scroll", bar, Thin(new Color(0, 0, 0, 0.12f)));
            t.SetStylebox("scroll_focus", bar, Thin(new Color(0, 0, 0, 0.12f)));
            t.SetStylebox("grabber", bar, Thin(Line));
            t.SetStylebox("grabber_highlight", bar, Thin(Dim));
            t.SetStylebox("grabber_pressed", bar, Thin(Accent));
        }
        return t;
    }

    public static StyleBoxFlat Box(Color bg, int border, int radius = 14, Color? borderColor = null)
    {
        var b = new StyleBoxFlat
        {
            BgColor = bg,
            ContentMarginLeft = 18,
            ContentMarginRight = 18,
            ContentMarginTop = 10,
            ContentMarginBottom = 10,
            BorderColor = borderColor ?? Accent,
        };
        b.SetCornerRadiusAll(Math.Min(radius, Spec.Radius + 8));
        b.SetBorderWidthAll(border);
        b.AntiAliasing = true;
        return b;
    }

    /// <summary>A pill: fully rounded ends.</summary>
    public static StyleBoxFlat Pill(Color bg, int padX = 14, int padY = 4)
    {
        var b = new StyleBoxFlat { BgColor = bg, AntiAliasing = true };
        b.SetCornerRadiusAll(999);
        b.ContentMarginLeft = b.ContentMarginRight = padX;
        b.ContentMarginTop = b.ContentMarginBottom = padY;
        return b;
    }

    private static StyleBoxFlat Thin(Color c)
    {
        var b = new StyleBoxFlat { BgColor = c };
        b.SetCornerRadiusAll(3);
        b.ContentMarginLeft = b.ContentMarginRight = 3;
        b.ContentMarginTop = b.ContentMarginBottom = 3;
        return b;
    }

    /// <summary>Focus ring: a flat accent tint and one crisp accent border.</summary>
    public static StyleBoxFlat Focus()
    {
        var b = new StyleBoxFlat
        {
            BgColor = Accent with { A = Spec.Light ? 0.12f : 0.16f },
            BorderColor = Spec.Light ? Accent : Accent.Lightened(0.18f),
            AntiAliasing = true,
        };
        b.SetBorderWidthAll(3);
        b.SetCornerRadiusAll(16);
        return b;
    }

    /// <summary>A stable, muted colour per game, for placeholder art and game chips.</summary>
    public static Color TileColor(string seed)
    {
        uint h = 2166136261;
        foreach (var ch in seed)
        {
            h = (h ^ ch) * 16777619;
        }
        return Spec.Light
            ? Color.FromHsv(h % 360 / 360f, 0.28f, 0.86f)
            : Color.FromHsv(h % 360 / 360f, 0.42f, 0.40f);
    }

    public static Label Label(string text, int size = FontSize, Color? color = null, bool wrap = false)
    {
        var l = new Label { Text = text };
        l.AddThemeFontSizeOverride("font_size", size);
        if (color is { } c)
        {
            l.AddThemeColorOverride("font_color", c);
        }
        if (wrap)
        {
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        return l;
    }

    /// <summary>A heading in the heavy weight.</summary>
    public static Label Heading(string text, int size = TitleSize, Color? color = null)
    {
        var l = Label(text, size, color ?? Text);
        l.AddThemeFontOverride("font", BoldFont);
        return l;
    }
}

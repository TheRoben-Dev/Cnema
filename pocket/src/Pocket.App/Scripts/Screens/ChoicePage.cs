using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>A small menu or a question with several answers; the first option is focused.</summary>
public partial class ChoicePage : CardPage
{
    private readonly string _title;
    private readonly string? _message;
    private readonly (string Label, Action Action)[] _options;
    private Button? _first;

    /// <summary>Which option to focus (defaults to the first).</summary>
    public int Start { get; init; }

    /// <summary>A small picture file per option (a game's cover), or null for none. Same order as the options.</summary>
    public string?[]? Pictures { get; init; }

    public ChoicePage(string title, params (string Label, Action Action)[] options) : this(title, null, options)
    {
    }

    public ChoicePage(string title, string? message, (string Label, Action Action)[] options)
    {
        _title = title;
        _message = message;
        _options = options;
    }

    protected override void Build()
    {
        var col = MakeCard(_title, _message);
        var list = Column(8);
        var buttons = new List<Control>();
        foreach (var (label, action) in _options)
        {
            var a = action;
            var b = new ActionButton(label, () =>
            {
                App.Close(this);
                a();
            });
            if (Pictures != null)
            {
                // Every row keeps the same indent, with or without a picture.
                b.Icon = Picture(Pictures.ElementAtOrDefault(buttons.Count)) ?? Blank();
                b.ExpandIcon = true;
                b.AddThemeConstantOverride("icon_max_width", 40);
                b.CustomMinimumSize = new Vector2(0, 70);
                b.AddThemeConstantOverride("h_separation", 14);
            }
            list.AddChild(b);
            buttons.Add(b);
        }
        if (_options.Length > 7)
        {
            var scroll = Scroller(list);
            scroll.CustomMinimumSize = new Vector2(0, 430);
            col.AddChild(scroll);
        }
        else
        {
            col.AddChild(list);
        }
        _first = buttons.ElementAtOrDefault(Math.Clamp(Start, 0, Math.Max(0, buttons.Count - 1))) as Button;
        Focus.Column(buttons);
    }

    public override void FocusDefault() => _first?.GrabFocus();

    private static Texture2D? Picture(string? file)
    {
        if (string.IsNullOrEmpty(file))
        {
            return null;
        }
        try
        {
            var image = Image.LoadFromFile(file);
            if (image == null || image.IsEmpty())
            {
                return null;
            }
            // A cover, cropped to a small upright card whatever shape the file has.
            const int w = 68, h = 96;
            var scale = Math.Max((float)w / image.GetWidth(), (float)h / image.GetHeight());
            image.Resize(Math.Max(w, (int)Math.Ceiling(image.GetWidth() * scale)), Math.Max(h, (int)Math.Ceiling(image.GetHeight() * scale)), Image.Interpolation.Lanczos);
            var crop = image.GetRegion(new Rect2I((image.GetWidth() - w) / 2, (image.GetHeight() - h) / 2, w, h));
            return ImageTexture.CreateFromImage(crop);
        }
        catch (Exception e)
        {
            Pocket.Core.AppLog.Warn("cover: " + e.Message);
            return null;
        }
    }

    private static Texture2D Blank() => ImageTexture.CreateFromImage(Image.CreateEmpty(68, 96, false, Image.Format.Rgba8));
}

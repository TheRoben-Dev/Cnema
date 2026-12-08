using Godot;

namespace Pocket.App.Playback;

/// <summary>The clip player's picture, letterboxed (keep-aspect) on black, or cropped to fill (card previews).</summary>
public partial class VideoView : Control
{
    private readonly TextureRect _rect;
    private readonly ColorRect _bg;
    private static Shader? _opaque;

    // mpv leaves the alpha of what it draws undefined; the picture is always solid.
    private const string OpaqueCode = """
        shader_type canvas_item;
        void fragment() { COLOR = vec4(texture(TEXTURE, UV).rgb, 1.0); }
        """;

    public VideoView(bool cover = false, bool background = true)
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
        _bg = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore, Visible = background };
        _bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_bg);
        _rect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = cover ? TextureRect.StretchModeEnum.KeepAspectCovered : TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear,
            Material = new ShaderMaterial { Shader = _opaque ??= new Shader { Code = OpaqueCode } },
        };
        _rect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_rect);
    }

    /// <summary>Only show the picture while this file is the one playing (card previews).</summary>
    public string? OnlyFor { get; set; }

    /// <summary>True once the picture is really on screen.</summary>
    public bool Showing => _rect.Texture != null;

    public override void _Process(double delta)
    {
        var svc = ClipPlayer.Instance;
        var tex = svc.FrameShown && (OnlyFor == null || svc.File == OnlyFor) ? svc.Texture : null;
        if (_rect.Texture != tex)
        {
            _rect.Texture = tex;
        }
        if (tex != null)
        {
            _rect.QueueRedraw();
        }
    }
}

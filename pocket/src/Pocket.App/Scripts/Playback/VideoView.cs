using Godot;

namespace Pocket.App.Playback;

/// <summary>
/// The video texture, letterboxed (keep-aspect) on black. Optional cinema touches (Settings >
/// Cinema): a fine film grain over the picture, new each video frame (so it follows the film's
/// cadence when the screen is paced), and for scope films on a wider-than-tall screen the bars
/// can be a velvet curtain lit by the picture, or a soft vignette, instead of plain black.
/// </summary>
public partial class VideoView : Control
{
    private static Shader? _picture;
    private static Shader? _matte;
    private readonly TextureRect _rect;
    private readonly ColorRect _bg;
    private readonly ShaderMaterial _pictureMat;
    private readonly ShaderMaterial _matteMat;
    private string _grain = "";
    private string _matteMode = "";

    private const string PictureCode = """
        shader_type canvas_item;
        uniform float grain = 0.0;
        uniform float seed = 0.0;
        float hash(vec2 p) { p = fract(p * vec2(443.897, 441.423)); p += dot(p, p.yx + 19.19); return fract((p.x + p.y) * p.x); }
        void fragment() {
            vec3 c = texture(TEXTURE, UV).rgb;
            if (grain > 0.0) {
                vec2 px = floor(FRAGCOORD.xy / 1.5);
                float n = hash(px + seed) + hash(px * 1.37 + seed * 1.71) - 1.0;
                float l = dot(c, vec3(0.299, 0.587, 0.114));
                c += n * grain * (1.0 - abs(l * 2.0 - 1.0) * 0.6);  // most in the midtones, like film
            }
            COLOR = vec4(c, 1.0);
        }
        """;

    private const string MatteCode = """
        shader_type canvas_item;
        uniform int mode = 0;          // 1 curtain, 2 vignette
        uniform vec4 pic = vec4(0.0);  // picture rect: x, y, w, h (pixels)
        uniform vec2 size = vec2(1.0);
        uniform vec3 tint = vec3(0.4, 0.04, 0.06);
        void fragment() {
            vec2 p = UV * size;
            // Distance to the picture's edge, for the light spilling onto the curtain.
            vec2 d = max(max(pic.xy - p, p - (pic.xy + pic.zw)), vec2(0.0));
            float edge = length(d) / max(size.y * 0.25, 1.0);
            vec3 c = vec3(0.0);
            if (mode == 1) {
                float x = p.x / size.y;
                float folds = 0.55 + 0.45 * sin(x * 38.0 + sin(x * 7.0) * 1.6);
                folds = pow(folds, 1.6);
                float spill = exp(-edge * 3.0) * 0.55 + 0.12;
                c = tint * (0.25 + folds * 0.9) * spill;
            } else if (mode == 2) {
                c = vec3(0.09, 0.08, 0.07) * exp(-edge * 4.0);
            }
            COLOR = vec4(c, 1.0);
        }
        """;

    public VideoView()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _matte ??= new Shader { Code = MatteCode };
        _picture ??= new Shader { Code = PictureCode };
        _matteMat = new ShaderMaterial { Shader = _matte };
        _bg = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
        _bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_bg);
        _pictureMat = new ShaderMaterial { Shader = _picture };
        _rect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Material = _pictureMat,
            MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear,
        };
        _rect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_rect);
    }

    /// <summary>Grain strength for a setting.</summary>
    public static float GrainFor(string setting) => setting switch { "subtle" => 0.035f, "film" => 0.075f, _ => 0f };

    public override void _Process(double delta)
    {
        var svc = PlayerService.Instance;
        var tex = svc.HasVideo ? svc.Texture : null;
        if (_rect.Texture != tex)
        {
            _rect.Texture = tex;
        }
        var s = Main.Instance.Host?.Settings;
        var cinema = svc.Current?.SourceId != PlayerService.ExtraSource;
        var grain = cinema ? s?.FilmGrain ?? "off" : "off";
        if (grain != _grain)
        {
            _grain = grain;
            _pictureMat.SetShaderParameter("grain", GrainFor(grain));
        }
        UpdateMatte(tex, cinema ? s?.ScopeMatte ?? "black" : "black");
        // Paced (idle playback): draw only when a frame is due, so the screen follows the video's
        // rate. Otherwise every frame, so menus and controls stay at the display's rate.
        if (!svc.Paced || svc.FramePending)
        {
            if (_grain != "off")
            {
                _pictureMat.SetShaderParameter("seed", (float)(Random.Shared.NextDouble() * 100));
            }
            _rect.QueueRedraw();
        }
    }

    /// <summary>Is the picture letterboxed (bars above and below)? Then the bars may be dressed.</summary>
    private void UpdateMatte(Texture2D? tex, string mode)
    {
        var size = Size;
        var ts = tex?.GetSize() ?? Vector2.Zero;
        var scope = ts.Y > 0 && size.Y > 0 && ts.X / ts.Y > size.X / size.Y * 1.08f;
        var want = scope && mode is "curtain" or "vignette" ? mode : "black";
        if (want != _matteMode)
        {
            _matteMode = want;
            _bg.Material = want == "black" ? null : _matteMat;
            _matteMat.SetShaderParameter("mode", want == "curtain" ? 1 : 2);
            var accent = Ui.UiTheme.Accent;
            var deep = new Color(0.42f, 0.04f, 0.07f).Lerp(accent.Darkened(0.5f), 0.25f);
            _matteMat.SetShaderParameter("tint", new Vector3(deep.R, deep.G, deep.B));
        }
        if (want != "black")
        {
            var h = size.X * ts.Y / ts.X;
            _matteMat.SetShaderParameter("size", size);
            _matteMat.SetShaderParameter("pic", new Vector4(0, (size.Y - h) / 2, size.X, h));
        }
    }

    /// <summary>Frees the shared shaders while .NET still runs (Main._ExitTree).</summary>
    public static void ReleaseShared()
    {
        _picture = null;
        _matte = null;
    }
}

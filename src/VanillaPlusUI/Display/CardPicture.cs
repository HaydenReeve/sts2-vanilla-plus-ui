using System;
using System.Collections.Generic;

using Godot;

using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.Display;

/// <summary>
///     A small card for any card of the game or of a mod: the middle of its picture, in a border of the
///     colour that its banner has. A shader draws it from the texture that the card itself has
///     loaded. A new card therefore doesn't cost a picture of its own.
/// </summary>
internal static class CardPicture
{
    /// <summary>
    ///     The size of the drawing, with its outline. Every length in the shader is in the same pixels.
    /// </summary>
    private static readonly Vector2 size = new(286f, 334f);

    private static readonly Dictionary<ModelId, Icon?> made = new();

    /// <summary>
    ///     Has the engine compile the shader. That can take longer than a frame, so do it while a room
    ///     loads.
    /// </summary>
    public static void Prepare()
    {
        _ = CardShader.Shader.GetRid();
    }

    /// <summary>
    ///     Returns the picture for <paramref name="card"/>, or <see langword="null"/> if loading its portrait
    ///     or building the picture fails. Reuses valid icons while their textures stay usable, and caches
    ///     <see langword="null"/> permanently.
    /// </summary>
    public static Icon? Of(CardModel card)
    {
        if (made.TryGetValue(card.Id, out Icon? icon) && (icon is null || Art.IsUsable(icon.Value.Texture)))
            return icon;

        try
        {
            Texture2D picture = card.Portrait;

            if (!Art.IsUsable(picture))
            {
                Log.Warn($"[VanillaPlusUI] Missing or invalid portrait for {card.Id}");
                return made[card.Id] = null;
            }

            ShaderMaterial paint = new() { Shader = CardShader.Shader };
            paint.SetShaderParameter("region", RegionOf(picture));
            Color border = BorderOf(card.BannerMaterial as ShaderMaterial);
            paint.SetShaderParameter("border", new Vector3(border.R, border.G, border.B));
            return made[card.Id] = new Icon(picture, new Rect2(0f, 0f, 1f, 1f)) { Paint = paint, Size = size };
        }
        catch (Exception ex)
        {
            Log.Warn($"[VanillaPlusUI] Failed to build picture for {card.Id}: {ex.Message}");
            ModEntry.Reports.Tell(ex);
            return made[card.Id] = null;
        }
    }

    /// <summary>
    ///     Returns the colour that <paramref name="banner"/> gives a border. A material that sets none of
    ///     the three keeps the colour as it is.
    /// </summary>
    private static Color BorderOf(ShaderMaterial? banner)
    {
        if (banner is null || !GodotObject.IsInstanceValid(banner))
            return BannerColor.Of(1f, 1f, 1f);

        return BannerColor.Of(Setting("h"), Setting("s"), Setting("v"));

        float Setting(string name)
        {
            Variant set = banner.GetShaderParameter(name);
            return set.VariantType == Variant.Type.Float ? set.AsSingle() : 1f;
        }
    }

    private static Vector4 RegionOf(Texture2D picture)
    {
        if (picture is not AtlasTexture
            {
                Atlas:
                { } atlas,
            } part)
            return new Vector4(0f, 0f, 1f, 1f);

        Vector2 whole = atlas.GetSize();
        return new Vector4(
            part.Region.Position.X / whole.X,
            part.Region.Position.Y / whole.Y,
            part.Region.Size.X / whole.X,
            part.Region.Size.Y / whole.Y
        );
    }

    /// <summary>
    ///     Constructs the card shader on first access. Headless calls with a missing portrait return before
    ///     creating a Godot shader.
    /// </summary>
    private static class CardShader
    {
        public static readonly Shader Shader = new()
        {
            Code = """
                   shader_type canvas_item;

                   // Where the card's picture is in its texture, as its corner and its size, and the border's colour.
                   uniform vec4 region = vec4(0.0, 0.0, 1.0, 1.0);
                   uniform vec3 border = vec3(0.5);

                   const vec2 SIZE = vec2(286.0, 334.0);
                   const vec2 PICTURE = vec2(208.0, 256.0);
                   const vec3 INK = vec3(0.078, 0.067, 0.055);

                   varying vec4 tint;

                   void vertex() {
                       tint = COLOR;
                   }

                   // How much of a pixel at p is in a box of this size with round corners.
                   float box(vec2 p, vec2 whole, float corner, float soft) {
                       vec2 q = abs(p) - whole * 0.5 + corner;
                       float d = length(max(q, vec2(0.0))) + min(max(q.x, q.y), 0.0) - corner;
                       return 1.0 - smoothstep(-soft, soft, d);
                   }

                   void fragment() {
                       vec2 p = ((UV - region.xy) / region.zw - 0.5) * SIZE;
                       // Half of a real pixel.
                       float soft = 0.5 * length(dFdx(p));

                       // The middle of the picture, as large as fits. It is drawn far smaller than it is, so each pixel
                       // is the mean of several places in it.
                       vec2 art = region.zw / TEXTURE_PIXEL_SIZE;
                       vec2 crop = min(vec2(1.0), art.yx * vec2(PICTURE.x / PICTURE.y, PICTURE.y / PICTURE.x) / art);
                       vec2 at = region.xy + region.zw * (0.5 + clamp(p / PICTURE, -0.5, 0.5) * crop);
                       vec2 right = dFdx(UV) * crop * SIZE / PICTURE * 0.25;
                       vec2 down = dFdy(UV) * crop * SIZE / PICTURE * 0.25;
                       vec3 seen = vec3(0.0);
                       for (int y = 0; y < 4; y++) {
                           for (int x = 0; x < 4; x++) {
                               seen += textureLod(TEXTURE, at + right * (float(x) - 1.5) + down * (float(y) - 1.5), 0.0).rgb;
                           }
                       }

                       // The border is lit from above, as the card's is.
                       vec3 c = border * mix(1.0, 1.22, smoothstep(145.0 - soft, 145.0 + soft, -p.y));
                       c *= mix(1.0, 0.72, smoothstep(142.0 - soft, 142.0 + soft, p.y));
                       c = mix(min(c, vec3(1.0)), INK, box(p, PICTURE + 8.0, 12.0, soft));
                       c = mix(c, seen / 16.0, box(p, PICTURE, 9.0, soft));

                       // The game's own outline is black at half strength.
                       float card = box(p, vec2(252.0, 300.0), 26.0, soft);
                       float a = card + (1.0 - card) * 0.5 * box(p, SIZE, 43.0, soft);
                       COLOR = vec4(c * card / max(a, 0.001), a) * tint;
                   }
                   """,
        };
    }
}

using System;
using System.Collections.Generic;

using Godot;

using MegaCrit.Sts2.Core.Logging;

namespace VanillaPlusUI.Display;

/// <summary>
///     Paints the game's heart, filled as far as the HP the creature keeps, and the game's skull in
///     its place for a death. The heart breaks in two as it changes into the skull, and closes over it
///     when a card saves the creature. Everything is in the bar's own pixels, from the node's corner.
/// </summary>
internal static class HeartShader
{
    /// <summary>
    ///     The clear margin around the heart in <see cref="Field"/>.
    /// </summary>
    private const int MARGIN = 8;

    /// <summary>
    ///     How far from the heart's edge <see cref="Field"/> can tell, in pixels of the picture.
    /// </summary>
    private const float REACH = 16f;

    /// <summary>
    ///     The heart in the game's picture, with its outline and its shadow.
    /// </summary>
    private static readonly Rect2I picture = new(8, 3, 92, 77);

    private static readonly Shader shader = new()
    {
        Code = $$"""
                 shader_type canvas_item;

                 {{Pulse.CODE}}

                 // The game's heart, how far each point is from its edge, and the game's skull.
                 uniform sampler2D art : filter_linear;
                 uniform sampler2D field : filter_linear;
                 uniform sampler2D skull : filter_linear;

                 // The heart's picture, as its corner and its size, and the middle of the slot.
                 uniform vec4 heart;
                 uniform vec2 face;

                 // How much of the maximum HP is left in the worst case, before the change and after it, and whether
                 // the creature dies then.
                 uniform vec2 share = vec2(1.0);
                 uniform vec2 dead = vec2(0.0);

                 // The HP now, or the HP after a gain, and whether it is a gain. Then the part that Poison takes, and the
                 // HP left in the best case.
                 uniform float full = 1.0;
                 uniform float gains = 0.0;
                 uniform float poison = 0.0;
                 uniform float best = 1.0;

                 // Seconds since the change.
                 uniform float since = 1000.0;

                 varying vec2 at;

                 const vec3 INK = vec3(0.07, 0.085, 0.07);
                 const vec3 CREAM = vec3(1.0, 0.96, 0.88);
                 const vec3 RED = vec3(0.925, 0.235, 0.255);
                 const vec3 RED_LIGHT = vec3(1.0, 0.60, 0.56);
                 const vec3 RED_SHADE = vec3(0.66, 0.11, 0.16);
                 const vec3 HEAD = vec3(0.988, 0.322, 0.314);
                 const vec3 HOLE = vec3(0.294, 0.118, 0.094);

                 // The surface's height for a share of HP. The heart's tip is too narrow for a true tenth to show.
                 const float SHARES[10] = float[10](0.0, 0.0125, 0.03, 0.1, 0.25, 0.5, 0.75, 0.9, 0.97, 1.0);
                 const float HEIGHTS[10] = float[10](0.96, 0.89, 0.87, 0.80, 0.73, 0.47, 0.25, 0.165, 0.11, -0.2);

                 // The chips that open at 25% and at 10% HP left.
                 const vec2 CHIPS[10] = vec2[10](
                     vec2(0.86, -0.16), vec2(0.90, 0.10), vec2(0.85, 0.40), vec2(1.03, 0.20), vec2(1.20, -0.10),
                     vec2(-0.12, 0.34), vec2(0.12, 0.47), vec2(0.40, 0.56), vec2(0.17, 0.62), vec2(-0.04, 0.82));

                 // The crosses that rise around the heart at a gain, each with where it starts from the heart's middle, and
                 // when. They stay out of the way of the equals sign and of a number that is as wide as the heart.
                 const vec3 CROSSES[4] = vec3[4](
                     vec3(-16.0, 20.0, 0.0), vec3(20.5, -4.0, 0.5), vec3(-13.0, -12.0, 0.75), vec3(6.0, -14.0, 0.25));

                 void vertex() {
                     at = VERTEX;
                     VERTEX.y += gains * bob();
                 }

                 float past(float edge, float value, float soft) {
                     return smoothstep(edge - soft, edge + soft, value);
                 }

                 // Lights the edge of a thing at depth d inside it. facing is 1 towards the light at the top left.
                 vec3 bevel(vec3 c, vec3 light, vec3 shade, float d, float w, float soft, float facing) {
                     return mix(c, mix(shade, light, smoothstep(-0.35, 0.45, facing)), 1.0 - past(w, d, soft));
                 }

                 float height_of(float s) {
                     for (int i = 1; i < 10; i++) {
                         if (s <= SHARES[i]) {
                             return mix(HEIGHTS[i - 1], HEIGHTS[i], (s - SHARES[i - 1]) / (SHARES[i] - SHARES[i - 1]));
                         }
                     }
                     return HEIGHTS[9];
                 }

                 // The distance to a chip opened as far as open, below 0 inside it.
                 float chip(vec2 p, int which, float open) {
                     vec2 v[5];
                     vec2 mouth = (CHIPS[which * 5] + CHIPS[which * 5 + 4]) * 0.5;
                     for (int i = 0; i < 5; i++) {
                         v[i] = mix(mouth, CHIPS[which * 5 + i], open);
                     }
                     float d = dot(p - v[0], p - v[0]);
                     float side = 1.0;
                     int j = 4;
                     for (int i = 0; i < 5; i++) {
                         vec2 e = v[j] - v[i];
                         vec2 w = p - v[i];
                         vec2 b = w - e * clamp(dot(w, e) / max(dot(e, e), 0.000001), 0.0, 1.0);
                         d = min(d, dot(b, b));
                         bool above = p.y >= v[i].y;
                         bool below = p.y < v[j].y;
                         bool left = e.x * w.y > e.y * w.x;
                         if ((above && below && left) || (!above && !below && !left)) {
                             side = -side;
                         }
                         j = i;
                     }
                     return side * sqrt(d);
                 }

                 // A slow wave of 2 pixels of the bar, where x goes from -1 to 1. Its two halves mirror each other, so as
                 // much rises on one side as sinks on the other, and the amount shown stays the same.
                 float wave(float x) {
                     float t = TIME * TAU / 4.0;
                     return 1.968 * (sin(0.5 * PI * x) * sin(t) + 0.6 * sin(PI * x) * cos(t));
                 }

                 // How far inside the heart a point of its picture is, in pixels of the bar.
                 float inside(vec2 a, float q) {
                     return (texture(field, (a + 8.0) / vec2(108.0, 93.0)).r - 0.5) * 32.0 * q;
                 }

                 vec4 heart_at(vec2 p, float t, float soft) {
                     float q = heart.w / 77.0;
                     float h = q * 69.0;
                     float k = h / 38.0;
                     vec2 a = (p - heart.xy) / q;
                     vec2 u = (a - vec2(0.0, 1.0)) / 69.0;

                     float d = inside(a, q);
                     vec2 n = vec2(
                         inside(a + vec2(3.0, 0.0), q) - inside(a - vec2(3.0, 0.0), q),
                         inside(a + vec2(0.0, 3.0), q) - inside(a - vec2(0.0, 3.0), q));

                     // The chips tell how little HP is left once the round is over, so a gain counts.
                     vec2 left = max(share, full * gains);
                     for (int i = 0; i < 2; i++) {
                         float limit = i == 0 ? 0.251 : 0.101;
                         float was = step(left.x, limit);
                         float now = left.y <= 0.0 ? was : step(left.y, limit);
                         float open = now;
                         if (now > was) {
                             open = clamp((t - 0.28 - 0.1 * float(i)) / 0.14, 0.0, 1.0);
                         } else if (now < was) {
                             open = 1.0 - clamp((t - 0.1) / 0.2, 0.0, 1.0);
                         }
                         if (open > 0.0) {
                             float b = chip(u, i, open) * h;
                             if (b < d) {
                                 d = b;
                                 n = vec2(chip(u + vec2(0.02, 0.0), i, open), chip(u + vec2(0.0, 0.02), i, open)) * h - b;
                             }
                         }
                     }

                     float facing = dot(n / max(length(n), 0.0001), vec2(0.45, 0.89));

                     // The red's surface moves for 0.45 s. The living keep at least 3% of red, and a loss 8% of a band.
                     float go = 1.0 - pow(1.0 - clamp(t / 0.45, 0.0, 1.0), 3.0);
                     float cost = step(0.0005, full - share.y);
                     float y0 = height_of(clamp(share.x, 0.03, share.x < full ? 0.92 : 1.0));
                     float y1 = height_of(clamp(share.y, 0.03, cost > 0.0 ? 0.92 : 1.0));
                     float y = mix(y0, share.y <= 0.0 ? 1.1 : y1, go);
                     float brim = min(height_of(full), y - mix(mix(0.07, 0.12, smoothstep(0.62, 0.76, y)), 0.17, gains));
                     // Where the part of the loss that Poison takes ends.
                     float mid = brim;
                     if (poison > 0.0) {
                         mid = poison < full - share.y - 0.0005
                             ? clamp(height_of(full - poison), max(brim, 0.05) + 0.06, y - 0.06)
                             : y;
                     }

                     // Every surface sags in the middle, as paint in a round thing does.
                     float level = u.y - 0.045 * (1.0 - 4.0 * (u.x - 0.61) * (u.x - 0.61));
                     // The heart narrows towards its tip, and the wave gets lower with it.
                     float side = clamp(1.37 - 1.38 * y, 0.05, 0.6);
                     level += wave(clamp((u.x - 0.61) / side, -1.0, 1.0)) * min(1.0, side / 0.35) * k / h;
                     float lip = 1.25 * k;
                     vec3 strokes = texture(art, (clamp(a, vec2(0.0), vec2(92.0, 77.0)) + vec2(8.0, 3.0)) / vec2(100.0, 80.0)).rgb;
                     float brush = mix(1.0, clamp(dot(strokes, vec3(0.4, 0.4, 0.2)) / 0.53, 0.75, 1.2), 0.8);

                     vec3 c = bevel(mix(vec3(0.22, 0.055, 0.07), vec3(0.40, 0.085, 0.11), gains) * brush, vec3(0.80, 0.27, 0.28), vec3(0.36, 0.07, 0.09), d, 1.5 * k, soft, facing);
                     if (cost > 0.0 && poison > 0.0) {
                         vec3 green = mix(vec3(0.46, 0.70, 0.24), vec3(0.27, 0.45, 0.14) * brush, past(lip, (level - brim) * h, soft));
                         c = mix(c, bevel(green, vec3(0.46, 0.70, 0.24), vec3(0.12, 0.21, 0.07), d, 1.5 * k, soft, facing), past(0.0, (level - brim) * h, soft));
                     }
                     if (cost > 0.0 && mid < y - 0.001) {
                         vec3 light = mix(vec3(0.80, 0.27, 0.28), HEALED_LIGHT, gains);
                         vec3 shade = mix(vec3(0.36, 0.07, 0.09), vec3(0.08, 0.42, 0.33), gains);
                         vec3 changed = mix(vec3(0.58, 0.135, 0.16), healed(), gains) * brush;
                         changed = bevel(mix(light, changed, past(lip, (level - mid) * h, soft)), light, shade, d, 1.5 * k, soft, facing);
                         c = mix(c, changed, past(0.0, (level - mid) * h, soft));
                     }

                     // What may not happen is drained in stripes along the red's surface.
                     if (best > share.y + 0.0005) {
                         float w = (y - level) * h / k;
                         float top = best > full - 0.0005 ? brim : max(brim, min(height_of(best), y - 0.1));
                         float span = (y - top) * h / k;
                         float gap = span / max(1.0, floor(span / 7.0 + 0.5));
                         float stripe = past(0.0, w, soft / k) * past(0.0, span - w, soft / k) * past(gap * 0.5, mod(w, gap), soft / k);
                         c = mix(c, bevel(RED * brush, RED_LIGHT, RED_SHADE, d, 1.5 * k, soft, facing), 0.45 * stripe);
                     }

                     // The red that is kept. After a loss, it has a dark line after its edge, and a lit rim above it.
                     if (cost > 0.0) {
                         c = mix(c, INK, 0.8 * (1.0 - gains) * past(-1.1 * k, (level - y) * h, soft));
                     }
                     vec3 rim = mix(vec3(0.80, 0.17, 0.21), vec3(1.0, 0.42, 0.42), smoothstep(-0.35, 0.45, facing));
                     c = mix(c, rim, (1.0 - gains) * (1.0 - past(1.9 * k, d, soft)) * past(level, y, soft / h));
                     vec3 kept = mix(RED_LIGHT, RED * brush, past(lip, (level - y) * h, soft));
                     c = mix(c, bevel(kept, RED_LIGHT, RED_SHADE, d, 1.5 * k, soft, facing), past(0.0, (level - y) * h, soft));

                     // What just changed glows, and a gain glows more than a loss.
                     float lit = smoothstep(0.0, 0.06, t) * (1.0 - smoothstep(0.1, 0.7, t)) * step(0.0005, abs(share.x - share.y));
                     lit *= step(min(y0, y1), level) * step(level, max(y0, y1));
                     c = mix(c, CREAM, lit * mix(0.28, 0.6, step(share.x, share.y)));
                     c = mix(INK, c, past(0.0, d, soft));
                     return vec4(c, past(-1.6 * k, d, soft));
                 }

                 // The game's skull at size times its height, and white as far as flash.
                 vec4 skull_at(vec2 p, float k, float size, float flash) {
                     // The head is 62.75 of the picture's 72 pixels tall, and it is as tall as the heart.
                     float h = 38.0 * k * size * 72.0 / 62.75;
                     vec2 uv = (p - face - vec2(0.0, 1.5 * k)) / h + vec2(36.0, 35.0) / 72.0;
                     if (uv != clamp(uv, 0.0, 1.0)) {
                         return vec4(0.0);
                     }
                     vec4 s = texture(skull, uv);
                     // The picture is a pale skull on a black outline of half strength. How solid a pixel is tells how
                     // much of it is skull, whose light and dark parts take the game's red.
                     float cover = clamp(2.0 * s.a - 1.0, 0.0, 1.0);
                     float bone = clamp((s.g * s.a / max(cover, 0.01) - 0.337) / 0.557, 0.0, 1.0);
                     vec3 c = mix(HOLE, mix(HEAD, vec3(1.0), flash * 0.8), bone);
                     return vec4(c * cover / max(s.a, 0.01), s.a);
                 }

                 vec4 over(vec4 below, vec4 above) {
                     float a = above.a + below.a * (1.0 - above.a);
                     vec3 c = above.rgb * above.a + below.rgb * below.a * (1.0 - above.a);
                     return vec4(a > 0.0 ? c / a : vec3(0.0), a);
                 }

                 // The line the heart breaks along, from the dip between its lobes to its tip.
                 float jag(float v) {
                     float part = floor(v * 5.0);
                     float odd = mod(part, 2.0);
                     float from = part < 0.5 ? 0.0 : (odd > 0.5 ? 0.075 : -0.06);
                     float to = part > 3.5 ? 0.0 : (odd > 0.5 ? -0.06 : 0.075);
                     return mix(from, to, clamp(v * 5.0 - part, 0.0, 1.0));
                 }

                 // The heart in two halves, which tip outwards and fall as open goes to 1. crack is how far down
                 // the dark line between them has run.
                 vec4 halves(vec2 p, float t, float open, float crack, float soft) {
                     float h = heart.w * 69.0 / 77.0;
                     float k = h / 38.0;
                     vec2 middle = vec2(face.x, heart.y + heart.w * 35.5 / 77.0);
                     vec4 both = vec4(0.0);
                     for (int i = 0; i < 2; i++) {
                         float side = i == 0 ? -1.0 : 1.0;
                         vec2 moved = p - middle - vec2(side * 11.0 * open, -5.0 * open + 19.0 * open * open) * k;
                         float turn = side * 0.55 * open;
                         vec2 a = vec2(cos(turn) * moved.x - sin(turn) * moved.y, sin(turn) * moved.x + cos(turn) * moved.y) + middle;
                         float v = (a.y - middle.y) / h + 0.5;
                         float x = side * ((a.x - middle.x) / h - jag(clamp(v, 0.0, 1.0))) * h;
                         vec4 c = heart_at(a, t, soft);
                         float gap = 1.15 * k * min(1.0, crack * 1.4 - clamp(v, 0.0, 1.0) * 0.4) * step(v, crack);
                         c.rgb = mix(c.rgb, INK, (1.0 - past(gap, x, soft)) * step(0.001, gap));
                         c.a *= open > 0.0 ? past(-0.2 * k, x, soft) : step(0.0, x);
                         both = over(both, c);
                     }
                     return both;
                 }

                 // The game's healing crosses, which rise over whole and fade.
                 vec4 with_crosses(vec4 whole, vec2 p, float soft) {
                     float k = heart.w * 69.0 / 77.0 / 38.0;
                     for (int i = 0; i < 4; i++) {
                         float way = fract(TIME / 2.0 + CROSSES[i].z);
                         vec2 z = abs(p - face - vec2(CROSSES[i].x, CROSSES[i].y - 11.0 * way) * k);
                         vec2 size = vec2(4.2, 1.5) * k;
                         float d = min(max(z.x - size.x, z.y - size.y), max(z.x - size.y, z.y - size.x));
                         float there = smoothstep(0.0, 0.2, way) * (1.0 - smoothstep(0.75, 1.0, way)) * smoothstep(0.4, 0.6, since);
                         whole = over(whole, vec4(mix(CROSS, vec3(0.07, 0.34, 0.25), past(0.0, d, soft)), there * (1.0 - past(1.3 * k, d, soft))));
                     }
                     return whole;
                 }

                 vec4 paint(vec2 p, float soft) {
                     float k = heart.w * 69.0 / 77.0 / 38.0;
                     bool dies = dead.y > 0.5;
                     bool died = dead.x > 0.5;

                     if (dies && (died || since > 0.8)) {
                         return skull_at(p, k, 1.0, 0.0);
                     }
                     if (!dies && !died) {
                         return heart_at(p, since, soft);
                     }

                     vec4 behind = vec4(0.0);
                     if (dies) {
                         // The heart drains, cracks, and falls in two, and the skull grows behind it.
                         if (since > 0.28) {
                             float x = clamp((since - 0.28) / 0.24, 0.0, 1.0) - 1.0;
                             float size = 0.62 + 0.38 * (1.0 + 2.2 * x * x * x + 1.2 * x * x);
                             behind = skull_at(p, k, size, 1.0 - smoothstep(0.34, 0.62, since));
                             behind.a *= smoothstep(0.28, 0.32, since);
                         }
                         float fade = 1.0 - smoothstep(0.44, 0.60, since);
                         if (fade > 0.0) {
                             vec4 broken = halves(p, since, clamp((since - 0.30) / 0.30, 0.0, 1.0), smoothstep(0.12, 0.28, since), soft);
                             broken.a *= fade;
                             behind = over(behind, broken);
                         }
                         return behind;
                     }

                     // A save: the halves close over the skull, the crack heals, and the red comes back up.
                     if (since < 0.2) {
                         behind = skull_at(p, k, 1.0 - 0.38 * smoothstep(0.03, 0.2, since), 0.0);
                         behind.a *= 1.0 - smoothstep(0.12, 0.2, since);
                     }
                     float shut = 1.0 - clamp(since / 0.2, 0.0, 1.0);
                     vec4 mended = halves(p, since - 0.16, shut * shut, 1.0 - smoothstep(0.22, 0.40, since), soft);
                     mended.a *= smoothstep(0.0, 0.1, since);
                     return over(behind, mended);
                 }

                 void fragment() {
                     // Half of a real pixel, in pixels of the bar.
                     float soft = 0.5 * length(dFdx(at));
                     COLOR = paint(at, soft);
                     if (gains > 0.5) {
                         COLOR = with_crosses(COLOR, at, soft);
                     }
                 }
                 """,
    };

    private static readonly ImageTexture field = BuildField();

    private static ImageTexture BuildField()
    {
        if (ReferenceEquals(Art.HeartIcon.Texture, Art.Missing))
            return Art.Missing;

        Image? image = Art.HeartIcon.Texture.GetImage();

        if (image is null
            || !GodotObject.IsInstanceValid(image)
            || image.GetWidth() < picture.End.X
            || image.GetHeight() < picture.End.Y)
        {
            Log.Warn("[VanillaPlusUI] Heart texture image is missing or too small.");
            return Art.Missing;
        }

        return ImageTexture.CreateFromImage(Field(image));
    }

    /// <summary>
    ///     The paint for one heart. Its node sets where the heart is and what it shows.
    /// </summary>
    public static ShaderMaterial NewMaterial()
    {
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("art", Art.HeartIcon.Texture);
        material.SetShaderParameter("field", field);
        material.SetShaderParameter("skull", Art.SkullIcon.Texture);
        return material;
    }

    /// <summary>
    ///     Returns the box of the heart's picture when its red is <paramref name="height"/> tall, starts
    ///     at <paramref name="left"/>, and has its middle at <paramref name="middle"/>.
    /// </summary>
    public static Vector4 BoxOf(float left, float middle, float height)
    {
        float scale = height / 69f;
        return new Vector4(left, middle - (35.5f * scale), picture.Size.X * scale, picture.Size.Y * scale);
    }

    /// <summary>
    ///     Draws how far each point is from the heart's edge, at two pixels for each of the picture's. Mid
    ///     grey is the edge, and white is inside.
    /// </summary>
    private static Image Field(Image image)
    {
        if (image.IsCompressed())
            image.Decompress();

        int width = 2 * (picture.Size.X + (2 * MARGIN));
        int height = 2 * (picture.Size.Y + (2 * MARGIN));
        float[,] solid = Smooth(image, width, height);
        List<Vector2> edge = [];

        for (int y = 1; y < height; y++)
        {
            for (int x = 1; x < width; x++)
            {
                float here = solid[x, y];
                float left = solid[x - 1, y];
                float above = solid[x, y - 1];
                if ((here > 0.5f) != (left > 0.5f))
                    edge.Add(new Vector2(x - ((here - 0.5f) / (here - left)), y));
                if ((here > 0.5f) != (above > 0.5f))
                    edge.Add(new Vector2(x, y - ((here - 0.5f) / (here - above))));
            }
        }

        byte[] greys = new byte[width * height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float nearest = float.MaxValue;
                foreach (Vector2 point in edge)
                    nearest = Math.Min(nearest, point.DistanceSquaredTo(new Vector2(x, y)));

                float distance = (MathF.Sqrt(nearest) / 2f) * (solid[x, y] > 0.5f ? 1f : -1f);
                greys[(y * width) + x] = (byte)(255f * Math.Clamp(0.5f + (distance / (2f * REACH)), 0f, 1f));
            }
        }

        return Image.CreateFromData(width, height, false, Image.Format.L8, greys);
    }

    /// <summary>
    ///     Returns how solid the heart is at each point, without its soft shadow, and with its rough
    ///     brushed edge made smooth.
    /// </summary>
    private static float[,] Smooth(Image image, int width, int height)
    {
        // Three passes of a box blur come close to a Gaussian one.
        const int PASSES = 3;
        const int BLUR = 4;
        float[,] solid = new float[width, height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int column = ((x / 2) - MARGIN) + picture.Position.X;
                int row = ((y / 2) - MARGIN) + picture.Position.Y;
                if (column >= picture.Position.X && column < image.GetWidth() && row >= 0 && row < image.GetHeight())
                    solid[x, y] = Math.Clamp((image.GetPixel(column, row).A - 0.353f) / 0.588f, 0f, 1f);
            }
        }

        for (int pass = 0; pass < PASSES; pass++)
        {
            solid = Blurred(solid, 1, 0);
            solid = Blurred(solid, 0, 1);
        }

        return solid;

        float[,] Blurred(float[,] from, int right, int down)
        {
            float[,] to = new float[width, height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    for (int i = -BLUR; i <= BLUR; i++)
                    {
                        int column = Math.Clamp(x + (i * right), 0, width - 1);
                        int row = Math.Clamp(y + (i * down), 0, height - 1);
                        to[x, y] += from[column, row] / ((2 * BLUR) + 1);
                    }
                }
            }

            return to;
        }
    }
}

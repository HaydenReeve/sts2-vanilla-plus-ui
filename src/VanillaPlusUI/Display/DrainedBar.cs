using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     How the game colours a bar whose creature Poison or Doom kills.
/// </summary>
internal enum Lethal
{
    /// <summary>Neither kills it.</summary>
    None,

    /// <summary>Poison does, and the whole bar is green.</summary>
    Poison,

    /// <summary>Doom does, and the bar is purple.</summary>
    Doom,
}

/// <summary>What the paint on a health bar shows.</summary>
/// <param name="Shape">The bar under it.</param>
/// <param name="Worst">The HP left in the worst case.</param>
/// <param name="Best">The HP left in the best case.</param>
/// <param name="Unsaved">
///     The HP that would be left without the hovered card, when the card saves some or adds to a gain.
/// </param>
/// <param name="Poison">
///     The HP that the game has coloured as Poison.
/// </param>
/// <param name="HasBlock">
///     Whether the game has coloured the bar for block.
/// </param>
/// <param name="Lethal">What the game says kills the creature.</param>
internal readonly record struct DrainedBarState
    (BarShape Shape, int Worst, int Best, int? Unsaved, int Poison, bool HasBlock, Lethal Lethal);

/// <summary>
///     Paints what the round does over the game's own health bar. The HP that goes drains out of the
///     bar and leaves its outline, and a bright point marks where the creature ends. What may not
///     happen is striped, what a hovered card saves is lit, and a death lights the whole outline. HP
///     that the round gives glows from the end of the fill to a bright edge.
/// </summary>
internal sealed class DrainedBar
{
    private static readonly Vector3 cream = new(1f, 0.96f, 0.88f);
    private static readonly Vector3 paleBlue = new(0.706f, 0.886f, 1f);

    private static readonly Vector3 freshBlue = new(0.44f, 0.70f, 0.95f);
    private static readonly Vector3 freshRed = new(1f, 0.50f, 0.47f);

    private static readonly Shader shader = new()
    {
        Code = $$"""
                 shader_type canvas_item;

                 {{Pulse.CODE}}

                 // How far down the fill starts, its height, and where the HP that the creature has now ends.
                 uniform float top = 3.0;
                 uniform float high = 10.0;
                 uniform float end;

                 // Where the HP left in the worst case ends, before the change and after it, and the same for the best
                 // case. A creature that dies has them before the fill starts.
                 uniform vec2 keep;
                 uniform vec2 sure;

                 // Where the HP left without the hovered card ends, or below zero when the card changes none.
                 uniform float unsaved = -1.0;

                 // Where the HP that the round gives ends, or below zero when it gives none, and its colour.
                 uniform float gain = -1.0;
                 uniform vec3 fresh;

                 // Where the game's own green or purple starts.
                 uniform float own;

                 // How dark the HP that goes is, on the bar's colour and on the game's own green or purple.
                 uniform vec2 drain;

                 // The colour of what is lit, and of the outline at a death.
                 uniform vec3 shine;
                 uniform vec4 death;

                 // Seconds since the change.
                 uniform float since = 1000.0;

                 varying vec2 at;

                 const vec3 INK = vec3(0.05, 0.03, 0.035);
                 const vec3 WHITE = vec3(1.0, 0.98, 0.93);
                 const vec3 GREEN = vec3(0.498, 1.0, 0.0);

                 void vertex() {
                     at = VERTEX;
                 }

                 float past(float edge, float value, float soft) {
                     return smoothstep(edge - soft, edge + soft, value);
                 }

                 vec4 over(vec4 below, vec4 above) {
                     float a = above.a + below.a * (1.0 - above.a);
                     vec3 c = above.rgb * above.a + below.rgb * below.a * (1.0 - above.a);
                     return vec4(a > 0.0 ? c / a : vec3(0.0), a);
                 }

                 // How much of a pixel a plus covers, at z from its middle, with edges that are grow wider.
                 float plus(vec2 z, float arm, float width, float grow) {
                     vec2 along = clamp(0.5 - z + arm + grow, 0.0, 1.0);
                     vec2 across = clamp(0.5 - z + 0.5 * width + grow, 0.0, 1.0);
                     return max(along.x * across.y, along.y * across.x);
                 }

                 // Paints the point p of the bar. scale is the real pixels for each of the bar's, and pixel is where p is
                 // on the screen.
                 vec4 paint(vec2 p, vec2 scale, vec2 pixel) {
                     float soft = 0.5 / abs(scale.x);
                     float half_high = 0.5 * high;
                     float down = p.y - top;
                     float up = abs(down - half_high);

                     // Every end in the bar is a point, so each end is one value of x, and the left end is one of left.
                     float x = p.x + up * 5.0 / half_high;
                     float left = p.x - up * 5.0 / half_high;

                     float go = 1.0 - pow(1.0 - clamp(since / 0.45, 0.0, 1.0), 3.0);
                     float kept = mix(keep.x, keep.y, go);
                     float certain = max(kept, mix(sure.x, sure.y, go));
                     float from = max(kept, 5.0);
                     float edge = step(5.0, kept) * step(0.5, end - kept);
                     float owned = past(own, x, soft);
                     float gone = past(kept, x, soft);

                     float inside = past(5.0, left, soft) * (1.0 - past(end, x, soft)) * smoothstep(-soft, soft, half_high - up);
                     // How deep inside the HP that the creature has now, which keeps an outline.
                     float deep = min(half_high - up, min(end - x, left - 5.0) * 0.71);
                     float rim = 1.0 - past(1.0, deep, soft);

                     // Every other slanted band of what may not happen is less drained.
                     float dark = mix(drain.x, drain.y, owned);
                     float span = certain - from;
                     float risk = past(certain, x, soft);
                     if (span > 0.5) {
                         float gap = span / max(1.0, floor(span / 9.0 + 0.5));
                         float along = p.x + half_high - down - from;
                         float wave = along < 0.0 ? 0.0 : mod(along, max(gap, 1.0));
                         float band = past(gap * 0.5, wave, soft) * (1.0 - past(gap, wave, soft));
                         risk = max(risk, gone * (1.0 - 0.3 / dark * band));
                     }

                     vec4 c = over(vec4(INK, mix(dark, 0.12, rim) * risk),
                         vec4(shine, rim * risk * (0.10 + 0.16 * owned) * (1.0 - 0.7 * step(half_high, down))));

                     // A death lights the whole outline as the skull lands, and the line swells once.
                     bool died = keep.x < 5.0;
                     bool dies = keep.y < 5.0;
                     float lit = dies ? 1.0 : 0.0;
                     float swell = 0.0;
                     if (dies && !died) {
                         lit = smoothstep(0.34, 0.44, since);
                         swell = lit * (1.0 - smoothstep(0.44, 0.8, since));
                     } else if (died && !dies) {
                         lit = 1.0 - smoothstep(0.0, 0.14, since);
                     }
                     c = over(c, vec4(death.rgb, death.a * lit * (1.0 - past(1.7 + swell, deep, soft))));

                     // The edge of the HP that stays: a lit lip on it, and a dark line after it.
                     c = over(c, vec4(INK, 0.92 * gone * (1.0 - past(kept + 1.5, x, soft)) * edge));
                     c = over(c, vec4(shine, 0.92 * past(kept - 2.2, x, soft) * (1.0 - gone) * edge));

                     // What the hovered card saves is lit, more towards the edge, with a plus where there is room.
                     if (unsaved >= 0.0) {
                         float a = max(unsaved, 5.0);
                         float b = kept - 2.2;
                         float before = 1.0 - past(b, x, soft);
                         c = over(c, vec4(shine, past(a, x, soft) * before * mix(0.16, 0.52, clamp((x - a) / max(b - a, 1.0), 0.0, 1.0))));

                         float arm = min((b - a) * 0.5 - 0.6, 3.2);
                         if (arm > 2.2) {
                             // On whole pixels of the screen, so that its arms are sharp and even.
                             float big = abs(scale.x);
                             float width = max(1.0, floor(1.8 * big + 0.5));
                             float odd = 0.5 * mod(width, 2.0);
                             vec2 middle = vec2(min((a + b) * 0.5, b - arm - 2.2), top + half_high);
                             vec2 z = abs(pixel - floor(pixel + (middle - p) * scale - odd + 0.51) - odd);
                             arm = floor(arm * big - odd + 0.5) + odd;
                             float show = smoothstep(0.2, 0.4, since) * before;
                             c = over(c, vec4(INK, 0.38 * show * plus(z, arm, width, big)));
                             c = over(c, vec4(WHITE, show * plus(z, arm, width, 0.0)));
                         }
                     }

                     // What just changed glows, and a gain glows more than a loss.
                     bool certain_moved = abs(sure.x - sure.y) > 0.5;
                     float moved = (1.0 - smoothstep(0.1, 0.7, since)) * step(0.5, abs(keep.x - keep.y) + abs(sure.x - sure.y));
                     float last = max(max(keep.x, keep.y), certain_moved ? max(sure.x, sure.y) : 0.0);
                     moved *= past(min(keep.x, keep.y), x, soft) * (1.0 - past(last, x, soft));
                     c = over(c, vec4(shine, moved * mix(0.3, 0.62, step(keep.x, keep.y))));
                     c.a *= inside;

                     // The HP that the round gives starts at the fill's point and ends flat. The hovered card's part is green.
                     if (gain > 0.0) {
                         float lower = smoothstep(0.50, 0.62, down / high);
                         vec3 g = fresh * mix(1.06, 0.80, lower) + 0.2 * pulse();
                         g = mix(g, shine, 0.92 * past(gain - 1.6, p.x, soft));
                         g = mix(g, INK, 0.9 * (1.0 - past(end + 1.3, x, soft)));
                         if (unsaved >= 0.0) {
                             g = mix(g, GREEN * mix(1.0, 0.78, lower), past(clamp(unsaved, end, gain - 4.0), p.x, soft));
                         }
                         c = over(c, vec4(g, past(end, x, soft) * (1.0 - past(gain, p.x, soft)) * smoothstep(-soft, soft, half_high - up)));
                     }
                     return c;
                 }

                 void fragment() {
                     COLOR = paint(at, 1.0 / vec2(dFdx(at).x, dFdy(at).y), FRAGCOORD.xy);
                 }
                 """,
    };

    private readonly Clock clock;
    private readonly Control fill;
    private readonly ShaderMaterial material = new() { Shader = shader };
    private readonly ColorRect node = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };

    private DrainedBarState? shown;
    private (int Worst, int Best) was;

    /// <summary>
    ///     Adds the paint to <paramref name="bar"/>, over the game's <paramref name="fill"/> and under
    ///     <paramref name="number"/>.
    /// </summary>
    public DrainedBar(Control bar, Control fill, Control number)
    {
        this.fill = fill;
        node.Material = material;
        node.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        bar.AddChild(node);
        bar.MoveChild(node, number.GetIndex());
        clock = new Clock(node, material, 0.8f);
    }

    /// <summary>
    ///     Changes to <paramref name="next"/>, or takes the paint off when it is <see langword="null"/>.
    ///     The first state after that changes from the HP the creature has. Each change plays once.
    /// </summary>
    public void Show(DrainedBarState? next)
    {
        if (next == shown)
            return;

        DrainedBarState? last = shown;
        shown = next;
        node.Visible = next is not null;

        if (next is not
            { } state)
        {
            clock.Stop();
            return;
        }

        bool changes = (last?.Worst, last?.Best, last?.Unsaved) != (state.Worst, state.Best, state.Unsaved);
        if (changes)
            was = (last?.Worst ?? state.Shape.Hp, last?.Best ?? state.Shape.Hp);

        BarShape shape = state.Shape;
        material.SetShaderParameter("top", fill.Position.Y);
        material.SetShaderParameter("high", fill.Size.Y);
        material.SetShaderParameter("end", shape.End);
        material.SetShaderParameter("keep", new Vector2(shape.EndOf(was.Worst), shape.EndOf(state.Worst)));
        material.SetShaderParameter(
            "sure",
            new Vector2(shape.EndOfDoubt(was.Worst, was.Best), shape.EndOfDoubt(state.Worst, state.Best))
        );
        material.SetShaderParameter(
            "unsaved",
            state.Unsaved is
                { } unsaved
                ? unsaved > shape.Hp ? shape.EndOfGain(unsaved) : shape.EndOf(unsaved)
                : -1f
        );
        material.SetShaderParameter("gain", state.Worst > shape.Hp ? shape.EndOfGain(state.Worst) : -1f);
        material.SetShaderParameter("fresh", state.HasBlock ? freshBlue : freshRed);
        material.SetShaderParameter("own", OwnFrom(state));
        material.SetShaderParameter(
            "drain",
            new Vector2(state.HasBlock ? 0.48f : 0.66f, state.Lethal == Lethal.Doom ? 0.3f : 0.52f)
        );
        material.SetShaderParameter("shine", state.HasBlock ? paleBlue : cream);
        material.SetShaderParameter(
            "death",
            state.Lethal switch
            {
                Lethal.Poison => new Vector4(0.463f, 1f, 0.251f, 0.95f),
                Lethal.Doom => new Vector4(0.984f, 0.553f, 1f, 0.8f),
                _ => new Vector4(1f, 0.333f, 0.333f, 0.95f),
            }
        );

        if (changes)
            clock.Start();
    }

    /// <summary>
    ///     Returns where the game's green or purple starts on the bar, or a place past its end when there
    ///     is none in the HP that goes.
    /// </summary>
    private static float OwnFrom(DrainedBarState state)
    {
        int above = state.Shape.Hp - state.Poison;
        return state.Lethal != Lethal.None || above <= state.Worst ? 0f :
            state.Poison > 0 ? state.Shape.EndOfFill(above) : state.Shape.Width;
    }
}

using System;

using Godot;

using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     The strip of a health bar between the HP the creature ends on now and the HP it would end on
///     after a hovered card. HP the card saves turns from orange to blue, and HP it costs turns from
///     the bar's colour to orange. The strip stays lit while the card is hovered.
/// </summary>
internal sealed class ChangeStrip
{
    private const double FRONT_SECONDS = 0.14;
    private const double HOT_SECONDS = 0.05;
    private const double COOL_SECONDS = 0.15;
    private const double BACK_SECONDS = 0.1;
    private const float GLOW = 0.75f;

    private static readonly Color saved = new(0.42f, 0.68f, 0.92f);
    private static readonly Color savedHot = new(0.93f, 0.98f, 1f);
    private static readonly Color cost = new(1f, 0.72f, 0.3f);
    private static readonly Color costHot = new(1f, 0.97f, 0.85f);

    private static readonly StringName front = "front";
    private static readonly StringName heat = "heat";
    private static readonly StringName hot = "hot";
    private static readonly StringName lit = "lit";
    private static readonly StringName span = "span";
    private static readonly StringName was = "was";

    /// <summary>
    ///     A soft light around the strip, in the colour of the node that wears it.
    /// </summary>
    private static readonly StyleBoxFlat light = new()
    {
        DrawCenter = false, ShadowColor = Colors.White, ShadowSize = 8,
    };

    /// <summary>
    ///     The game's fill between the two ends of <c>span</c>, and clear outside it. <c>front</c> runs
    ///     from the first end to the second, with <c>lit</c> behind it and <c>was</c> ahead.
    /// </summary>
    private static readonly Shader shader = new()
    {
        Code = """
               shader_type canvas_item;

               uniform vec2 span;
               uniform float front = 0.0;
               uniform float heat = 0.0;
               uniform vec4 was : source_color;
               uniform vec4 lit : source_color;
               uniform vec4 hot : source_color;
               varying vec2 at;

               void vertex() {
                   at = VERTEX;
               }

               void fragment() {
                   float along = (at.x - span.x) / (span.y - span.x);
                   float soft = 0.5 / abs(span.y - span.x);
                   float edge = mix(-soft, 1.0 + soft, front);
                   float behind = 1.0 - smoothstep(edge - soft, edge + soft, along);
                   vec4 paint = mix(was, mix(lit, hot, heat), behind);
                   COLOR.rgb *= paint.rgb;
                   COLOR.a *= paint.a * step(0.0, along) * step(along, 1.0);
               }
               """,
    };

    private readonly NinePatchRect fill;
    private readonly Panel glow;
    private readonly ShaderMaterial material = new() { Shader = shader };
    private readonly NinePatchRect strip;

    private (int From, int To) change;
    private Tween? tween;

    /// <summary>
    ///     Creates the strip straight above <paramref name="fill"/>, under any sibling added there later.
    /// </summary>
    public ChangeStrip(NHealthBar bar, NinePatchRect fill)
    {
        this.fill = fill;
        strip = (NinePatchRect)fill.Duplicate();
        strip.ClipChildren = CanvasItem.ClipChildrenMode.Disabled;
        strip.SelfModulate = Colors.White;
        strip.Material = material;
        strip.Visible = false;
        fill.AddSibling(strip);

        // The bar clips what is in it, so the light goes behind it.
        glow = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        glow.AddThemeStyleboxOverride("panel", light);
        bar.HpBarContainer.AddChild(glow);
        bar.HpBarContainer.MoveChild(glow, bar.GetNode("%HpForegroundContainer").GetIndex());
    }

    /// <summary>
    ///     Lights up the HP between <paramref name="from"/> and <paramref name="to"/>. Each has its place
    ///     along the fill. The same change again only moves the strip to where the bar now has it.
    /// </summary>
    public void Light((int Hp, float X) from, (int Hp, float X) to)
    {
        strip.OffsetRight = fill.OffsetRight;
        material.SetShaderParameter(span, new Vector2(from.X, to.X));

        if (change == (from.Hp, to.Hp))
            return;

        change = (from.Hp, to.Hp);
        bool saves = to.Hp > from.Hp;
        material.SetShaderParameter(was, saves ? Art.Orange : fill.SelfModulate);
        material.SetShaderParameter(lit, saves ? saved : cost);
        material.SetShaderParameter(hot, saves ? savedHot : costHot);
        strip.Visible = true;
        tween?.Kill();

        if (!Motion.Plays || !strip.IsVisibleInTree())
        {
            glow.Visible = false;
            material.SetShaderParameter(front, 1f);
            material.SetShaderParameter(heat, 0f);
            return;
        }

        PlaceGlow(Math.Min(from.X, to.X), Math.Max(from.X, to.X));
        glow.Modulate = new Color(saves ? saved : cost, GLOW);
        glow.Visible = true;
        material.SetShaderParameter(front, 0f);
        material.SetShaderParameter(heat, 1f);

        tween = strip.CreateTween().SetParallel();
        tween
            .TweenProperty(material, "shader_parameter/front", 1f, FRONT_SECONDS)
            .SetEase(Tween.EaseType.Out)
            .SetTrans(Tween.TransitionType.Cubic);
        tween.TweenProperty(material, "shader_parameter/heat", 0f, COOL_SECONDS).SetDelay(HOT_SECONDS);
        tween.TweenProperty(glow, "modulate:a", 0f, COOL_SECONDS).SetDelay(HOT_SECONDS);
        tween.Chain().TweenCallback(new Callable(glow, CanvasItem.MethodName.Hide));
    }

    /// <summary>
    ///     Draws the strip back to the end it came from, which uncovers the bar as it now is.
    /// </summary>
    public void GoBack()
    {
        if (change == default((int, int)))
            return;

        if (!Motion.Plays || !strip.IsVisibleInTree())
        {
            PutBack();
            return;
        }

        change = default((int, int));
        tween?.Kill();
        glow.Visible = false;
        material.SetShaderParameter(was, Colors.Transparent);
        material.SetShaderParameter(heat, 0f);
        tween = strip.CreateTween();
        tween
            .TweenProperty(material, "shader_parameter/front", 0f, BACK_SECONDS)
            .SetEase(Tween.EaseType.Out)
            .SetTrans(Tween.TransitionType.Cubic);
        tween.TweenCallback(new Callable(strip, CanvasItem.MethodName.Hide));
    }

    /// <summary>Takes the strip away at once.</summary>
    public void PutBack()
    {
        change = default((int, int));
        tween?.Kill();
        strip.Visible = false;
        glow.Visible = false;
    }

    private void PlaceGlow(float left, float right)
    {
        Control inner = (Control)strip.GetParent().GetParent();
        glow.Position = inner.Position + new Vector2(left, 0f);
        glow.Size = new Vector2(right - left, inner.Size.Y);
    }
}

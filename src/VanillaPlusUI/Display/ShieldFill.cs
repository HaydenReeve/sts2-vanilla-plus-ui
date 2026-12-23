using System;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes.Combat;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Display;

/// <summary>
///     Fills the game's shield as far as the block goes against the attacks, and writes the block
///     still to come above it. A whole shield is the game's own shield: nothing gets through. It
///     follows the shield wherever a layout puts it.
/// </summary>
internal sealed class ShieldFill
{
    /// <summary>
    ///     The size of the shield on the battlefield, which the measures below are for.
    /// </summary>
    private const float FULL_SIZE = 60f;

    private const float FONT_SIZE = 20f;

    /// <summary>
    ///     How far above the middle of the shield the middle of the number sits.
    /// </summary>
    private const float RISE = 27f;

    private const double FILL_SECONDS = 0.5;
    private const double LAND_SECONDS = 0.35;

    /// <summary>
    ///     How long the light on the shield takes, from the start of the fill until it is still.
    /// </summary>
    private const double SETTLE_SECONDS = 1.3;

    private static readonly StringName held = "held";
    private static readonly StringName level = "level";
    private static readonly StringName since = "since";

    /// <summary>
    ///     The shield in its own colours up to <c>held</c>, pale from there to <c>level</c>, and dark with
    ///     an orange face above it. <c>since</c> is the time since the last change, which the ripple, the
    ///     pulse of the gap, and the light across a whole shield all follow.
    /// </summary>
    private static readonly Shader shader = new()
    {
        Code = """
               shader_type canvas_item;

               // Where the shield's own top and foot are in the game's picture, which has a clear margin.
               const float TOP = 0.164;
               const float FOOT = 0.914;

               uniform float held = 1.0;
               uniform float level = 1.0;
               uniform float since = 1.3;

               float surge(float t, float rise, float fall) {
                   float down = clamp(1.0 - (t - rise) / fall, 0.0, 1.0);
                   return t < rise ? max(t, 0.0) / rise : down * down;
               }

               void fragment() {
                   vec3 art = COLOR.rgb;
                   float face = dot(art, vec3(0.3, 0.5, 0.2));
                   float up = (FOOT - UV.y) / (FOOT - TOP);
                   float soft = fwidth(up) * 0.8;
                   float gap = step(level, 0.995);

                   float wave = sin(UV.x * 14.4 + since * 9.0) * 0.035 * surge(since, 0.15, 0.95) * gap;
                   float top = level + wave + (1.0 - gap) * 0.1;
                   float full = 1.0 - smoothstep(top - soft, top + soft, up);
                   float here = 1.0 - smoothstep(held + wave - soft, held + wave + soft, up);
                   here = max(here, step(0.995, held));

                   vec3 pale = mix(art, vec3(0.9, 0.98, 1.0), 0.78 * smoothstep(0.15, 0.5, face));
                   float glow = 0.8 + 0.2 * surge(since - 0.3, 0.15, 0.8);
                   vec3 empty = mix(vec3(0.05, 0.04, 0.04), vec3(1.0, 0.5, 0.0), smoothstep(0.15, 0.9, face) * glow);
                   vec3 color = mix(empty, mix(pale, art, here), full);

                   float surface = full * smoothstep(top - 0.05, top - 0.02, up) * gap;
                   color = mix(color, vec3(0.95, 1.0, 1.0), surface * smoothstep(0.15, 0.5, face));

                   float cross = clamp((since - 0.4) / 0.6, 0.0, 1.0);
                   float off = (UV.x + UV.y) * 0.5 - mix(-0.2, 1.2, cross);
                   float lit = step(0.001, cross) * step(cross, 0.999) * (1.0 - gap);
                   color += exp(-off * off * 90.0) * 0.8 * smoothstep(0.1, 0.5, face) * lit;
                   COLOR.rgb = color;
               }
               """,
    };

    private readonly NHealthBar bar;
    private readonly Creature creature;

    /// <summary>
    ///     Stands in for the game's shield, which is hidden without block, while block is still to come.
    /// </summary>
    private readonly TextureRect empty;

    private readonly Material? gameMaterial;
    private readonly TextureRect icon;
    private readonly MegaLabel landing;
    private readonly ShaderMaterial material = new() { Shader = shader };
    private readonly Control shield;

    private int block;
    private BlockCover cover;
    private (float Held, float Level) drawn;
    private Tween? fillTween;
    private Tween? landTween;

    /// <summary>
    ///     Reads <c>+N</c>, in the style of the shield's number, for block that arrives before the enemies
    ///     attack.
    /// </summary>
    public MegaLabel Coming { get; }

    public ShieldFill(NHealthBar bar, Creature creature)
    {
        this.bar = bar;
        this.creature = creature;
        shield = bar.GetNode<Control>("%BlockContainer");
        icon = shield.GetNode<TextureRect>("BlockIcon");
        gameMaterial = icon.Material;

        empty = (TextureRect)icon.Duplicate();
        empty.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        empty.Size = shield.Size;
        empty.Material = material;
        bar.AddChild(empty);

        landing = NewNumber();
        Coming = NewNumber();
        Reset();
    }

    /// <summary>
    ///     Shows <paramref name="next"/>. It is <see langword="null"/> without a forecast. A player's
    ///     shield then keeps its last state until the fight ends, because the attacks it was measured
    ///     against are still to land.
    /// </summary>
    public void Show(BlockCover? next)
    {
        if (next is
            { } known)
        {
            cover = known;
            block = creature.Block;
        }
        else if (!creature.IsPlayer || !CombatManager.Instance.IsInProgress)
            cover = default(BlockCover);

        Fill();
    }

    /// <summary>
    ///     Catches up with the creature's block, after the game has set the bar out. Block a player gains
    ///     once their turn is ending is the block that was still to come.
    /// </summary>
    public void Refresh()
    {
        PlayerTurnPhase? phase = creature.Player?.PlayerCombatState?.Phase;
        int gained = Math.Min(creature.Block - block, cover.Coming);
        block = creature.Block;

        if (gained > 0 && phase is PlayerTurnPhase.AutoPostPlay or PlayerTurnPhase.End)
        {
            Land(gained);
            Fill();
        }

        Coming.Visible = cover.Coming > 0 && phase is not PlayerTurnPhase.None;
        if (Coming.Visible)
            Coming.Text = $"+{cover.Coming}";
        empty.Visible = Coming.Visible && creature.Block == 0;
    }

    /// <summary>
    ///     Puts the numbers over the shield, after a layout has placed it.
    /// </summary>
    public void Place()
    {
        if (!Coming.Visible)
            return;

        // The shield can still be dropping in, so this goes by where it comes to rest.
        Vector2 rest = bar.Get(BarMarks.ShieldRest).AsVector2();
        Vector2 middle = rest + (shield.Size / 2f);
        empty.Position = rest;
        Coming.Position = (middle + new Vector2(0f, -RISE * Scale())) - (Coming.Size / 2f);
    }

    /// <summary>
    ///     Puts back the game's own shield at once.
    /// </summary>
    public void PutBack()
    {
        fillTween?.Kill();
        landTween?.Kill();
        icon.Material = gameMaterial;
        Coming.Visible = false;
        landing.Visible = false;
        empty.Visible = false;
        Reset();
    }

    private void Reset()
    {
        cover = default(BlockCover);
        drawn = (cover.Held, cover.Level);
        Set(drawn.Held, drawn.Level, SETTLE_SECONDS);
    }

    /// <summary>
    ///     Drops the number for <paramref name="gained"/> block into the shield.
    /// </summary>
    private void Land(int gained)
    {
        cover = cover.Land(gained);
        if (!Motion.Plays || !Coming.IsVisibleInTree())
            return;

        landing.Text = $"+{gained}";
        landing.Position = Coming.Position;
        landing.Modulate = Colors.White;
        landing.Visible = true;

        landTween?.Kill();
        landTween = landing.CreateTween().SetParallel().SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Quad);
        landTween.TweenProperty(landing, "position:y", landing.Position.Y + (RISE * Scale()), LAND_SECONDS);
        landTween.TweenProperty(landing, "modulate:a", 0f, LAND_SECONDS);
        landTween.Chain().TweenCallback(new Callable(landing, CanvasItem.MethodName.Hide));
    }

    /// <summary>
    ///     Takes the fill to where the cover now puts it. It does nothing when it is there already.
    /// </summary>
    private void Fill()
    {
        (float Held, float Level) next = (cover.Held, cover.Level);
        if (next == drawn)
            return;

        drawn = next;
        fillTween?.Kill();
        icon.Material = material;

        if (!Motion.Plays || !bar.IsVisibleInTree() || (creature.Block == 0 && cover.Coming == 0))
        {
            Set(next.Held, next.Level, SETTLE_SECONDS);
            return;
        }

        material.SetShaderParameter(since, 0f);
        fillTween = icon.CreateTween().SetParallel();
        fillTween.TweenProperty(material, "shader_parameter/since", (float)SETTLE_SECONDS, SETTLE_SECONDS);
        Rise("shader_parameter/held", next.Held);
        Rise("shader_parameter/level", next.Level);

        return;

        void Rise(string property, float to)
        {
            fillTween!
                .TweenProperty(material, property, to, FILL_SECONDS)
                .SetEase(Tween.EaseType.Out)
                .SetTrans(Tween.TransitionType.Cubic);
        }
    }

    private void Set(float toHeld, float toLevel, double at)
    {
        material.SetShaderParameter(held, toHeld);
        material.SetShaderParameter(level, toLevel);
        material.SetShaderParameter(since, (float)at);
    }

    private float Scale()
    {
        return shield.Size.X / FULL_SIZE;
    }

    private MegaLabel NewNumber()
    {
        MegaLabel number = (MegaLabel)bar.GetNode("%BlockLabel").Duplicate();
        number.AutoSizeEnabled = false;
        number.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        number.Size = new Vector2(80f, 30f);
        number.AddThemeFontSizeOverride(ThemeConstants.Label.FontSize, (int)(FONT_SIZE * Scale()));
        number.Visible = false;
        bar.AddChild(number);
        return number;
    }
}

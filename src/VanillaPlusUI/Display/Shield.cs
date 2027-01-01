using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     The game's own shield, moved from the left end of the bar to its right end. Its top darkens by
///     the share of the block that hits use up, and its number takes in the block that a hovered card
///     gives.
/// </summary>
internal sealed class Shield
{
    /// <summary>
    ///     How long the shield takes to change, after which only the slow wave moves.
    /// </summary>
    private const float SETTLED = 0.7f;

    /// <summary>
    ///     The game's field for where the shield rests, which its animation for new block ends on.
    /// </summary>
    private static readonly StringName restField = "_originalBlockPosition";

    /// <summary>
    ///     The game's field for its animation for new block.
    /// </summary>
    private static readonly StringName tweenField = "_blockTween";

    /// <summary>
    ///     Where the middle of the shield is in the game's picture, which has a clear margin.
    /// </summary>
    private static readonly Vector2 middle = new(0.504f, 0.539f);

    private static readonly Shader shader = new()
    {
        Code = """
               shader_type canvas_item;

               // How much of the shield keeps its own colours, before the change and after it.
               uniform vec2 hold = vec2(1.0);

               // Seconds since the change.
               uniform float since = 1000.0;

               // A slow wave of 2 pixels of the bar, where x goes from -1 to 1. Its two halves mirror each other, so as
               // much rises on one side as sinks on the other, and the amount shown stays the same.
               float wave(float x) {
                   float t = TIME * TAU / 4.0 - 0.5 * PI;
                   return 1.968 * (sin(0.5 * PI * x) * sin(t) + 0.6 * sin(PI * x) * cos(t));
               }

               void fragment() {
                   // Pixels of the shield's drawing, which is 93 wide and 98 tall in a picture of 128.
                   vec2 a = UV * 128.0 - vec2(18.0, 20.0);
                   float soft = 0.5 * length(dFdx(a));
                   vec3 art = COLOR.rgb;
                   float face = smoothstep(0.18, 0.40, dot(art, vec3(0.3, 0.5, 0.2)));

                   // The shield is two faces that meet in a ridge, so a cut across it is a shallow V.
                   float go = 1.0 - pow(1.0 - clamp(since / 0.45, 0.0, 1.0), 3.0);
                   vec2 cuts = 1.0 + 96.0 * (1.0 - hold);
                   float cut = mix(cuts.x, cuts.y, go);
                   float y = a.y - 7.0 * (0.5 - abs(a.x - 46.5) / 46.5);
                   // A pixel of the bar is 96 / 45 of the drawing. The wave gets lower as the shield narrows, and a whole
                   // shield has no cut, so it stays still.
                   float side = clamp(1.05 * (95.0 - cut), 4.0, 40.0);
                   y += wave(clamp((a.x - 46.5) / side, -1.0, 1.0)) * 96.0 / 45.0
                       * min(1.0, side / 23.0) * clamp((cut - 1.0) / 8.0, 0.0, 1.0);
                   float edge = (1.0 - smoothstep(2.67 - soft, 2.67 + soft, y - cut)) * step(1.5, cut);
                   vec3 kept = mix(art, vec3(0.78, 0.92, 1.0), edge);
                   vec3 c = mix(art, mix(art * vec3(0.33, 0.38, 0.46), kept, smoothstep(-soft, soft, y - cut)), face);

                   // What just changed glows.
                   float lit = (1.0 - smoothstep(0.1, 0.7, since)) * step(0.0005, abs(hold.x - hold.y));
                   lit *= step(min(cuts.x, cuts.y), y) * step(y, max(cuts.x, cuts.y));
                   COLOR.rgb = mix(c, vec3(1.0, 0.96, 0.88), lit * 0.6 * face);
               }
               """,
    };

    /// <summary>
    ///     The paint of a shield with no block left, for one that stays so.
    /// </summary>
    public static readonly ShaderMaterial Spent = NewSpent();

    private readonly NHealthBar bar;
    private readonly Clock clock;
    private readonly Creature creature;
    private readonly Material? gameMaterial;
    private readonly TextureRect icon;
    private readonly ShaderMaterial material = new() { Shader = shader };
    private readonly MegaLabel number;
    private readonly Control shield;

    /// <summary>
    ///     Stands in for the game's shield, which is hidden without block, while a hovered card gives
    ///     some.
    /// </summary>
    private readonly Control standIn;

    private readonly MegaLabel standInNumber;

    private (int Block, bool FromCard) drawn;
    private Vector2 gameRest;
    private float held = 1f;
    private Vector2? movedRest;
    private Tween? popTween;

    /// <summary>
    ///     Takes over the shield of <paramref name="bar"/>, which belongs to <paramref name="creature"/>.
    /// </summary>
    public Shield(NHealthBar bar, Creature creature)
    {
        this.bar = bar;
        this.creature = creature;
        shield = bar.GetNode<Control>("%BlockContainer");
        number = bar.GetNode<MegaLabel>("%BlockLabel");
        icon = shield.GetNode<TextureRect>("BlockIcon");
        gameMaterial = icon.Material;
        gameRest = bar.Get(restField).AsVector2();

        standIn = (Control)shield.Duplicate();
        standIn.Modulate = Colors.White;
        standIn.Visible = false;
        standInNumber = standIn.GetNode<MegaLabel>("BlockLabel");
        standIn.GetNode<TextureRect>("BlockIcon").Material = material;
        bar.AddChild(standIn);
        clock = new Clock(bar, material, SETTLED);
    }

    /// <summary>
    ///     Shows <paramref name="block"/> on the shield, with its middle at <paramref name="at"/>.
    ///     <paramref name="fromCard"/> says that a hovered card gives some of it, and
    ///     <paramref name="hold"/> is the share of the shield that keeps its colours. Returns whether
    ///     there is a shield.
    /// </summary>
    public bool Show(int block, bool fromCard, float hold, Vector2 at)
    {
        Rest(at - (middle * shield.Size));
        standIn.Visible = block > 0 && creature.Block == 0;
        standIn.Position = movedRest!.Value;
        icon.Material = material;

        // The game writes the block back whenever it sets the bar out.
        MegaLabel label = standIn.Visible ? standInNumber : number;
        if (block > 0)
            label.SetTextAutoSize($"{block}");

        if (drawn != (block, fromCard) && block > 0)
        {
            Color color = fromCard ? StsColors.green : StsColors.cream;
            popTween?.Kill();
            label.Scale = Vector2.One;
            label.AddThemeColorOverride(ThemeConstants.Label.FontColor, color);
            popTween = Digits.Pop(label, color, label.Size / 2f);
        }

        drawn = (block, fromCard);
        Hold(hold);
        return block > 0;
    }

    /// <summary>
    ///     Puts back the game's own shield at once, where the game has it.
    /// </summary>
    public void PutBack()
    {
        clock.Stop();
        popTween?.Kill();
        number.Scale = Vector2.One;
        number.AddThemeColorOverride(ThemeConstants.Label.FontColor, StsColors.cream);
        if (creature.Block > 0)
            number.SetTextAutoSize($"{creature.Block}");

        icon.Material = gameMaterial;
        standIn.Visible = false;
        held = 1f;
        drawn = default((int, bool));
        if (movedRest is null)
            return;

        MoveTo(gameRest);
        movedRest = null;
    }

    private static ShaderMaterial NewSpent()
    {
        ShaderMaterial spent = new() { Shader = shader };
        spent.SetShaderParameter("hold", Vector2.Zero);
        return spent;
    }

    private void Hold(float hold)
    {
        // It is the same number until the forecast changes.
        // ReSharper disable once CompareOfFloatsByEqualityOperator
        if (hold == held)
            return;

        material.SetShaderParameter("hold", new Vector2(held, hold));
        held = hold;
        clock.Start();
    }

    /// <summary>
    ///     Rests the shield at <paramref name="corner"/>, and remembers where the game last put it.
    /// </summary>
    private void Rest(Vector2 corner)
    {
        Vector2 rest = bar.Get(restField).AsVector2();
        // The game moves the shield along the bar when it sets the creature's bounds, and leaves it as high as it is.
        if (rest != movedRest)
            gameRest.X = rest.X;

        movedRest = corner;
        MoveTo(corner);
    }

    /// <summary>
    ///     Moves the shield. The game's animation for new block carries it to where it rested when the
    ///     animation began, so a new place ends the animation there at once.
    /// </summary>
    private void MoveTo(Vector2 corner)
    {
        Vector2 last = bar.Get(restField).AsVector2();
        Tween? blockTween = bar.Get(tweenField).As<Tween?>();
        bool moving = blockTween?.IsValid() == true;
        if (last == corner && moving)
            return;

        bar.Set(restField, corner);
        shield.Position = corner;
        if (!moving)
            return;

        blockTween!.Kill();
        shield.Modulate = shield.Modulate with { A = 1f };
    }
}

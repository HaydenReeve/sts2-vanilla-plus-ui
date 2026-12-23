using Godot;

using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Display;

/// <summary>
///     The game's art that the display draws with, and the one thing it adds: a stripe over the game's
///     bar fill.
/// </summary>
internal static class Art
{
    /// <summary>
    ///     The game's colour for HP that a hit has just taken.
    /// </summary>
    public static readonly Color Orange = new("FF7F00");

    public static readonly Texture2D Skull = Load("ui/emote/skull.png");
    public static readonly Texture2D Attack = Load("atlases/intent_atlas.sprites/attack/intent_attack_3.tres");
    public static readonly Texture2D Unknown = Load("atlases/intent_atlas.sprites/intent_unknown.tres");

    /// <summary>
    ///     Diagonal stripes in the slice's own colour and a darker one, with soft edges.
    /// </summary>
    public static readonly ShaderMaterial Stripes = new()
    {
        Shader = new Shader
        {
            Code = """
                   shader_type canvas_item;
                   varying vec2 at;
                   void vertex() { at = VERTEX; }
                   void fragment() {
                       float wave = abs(fract((at.x + at.y) / 10.0) - 0.5) * 10.0;
                       COLOR.rgb *= mix(vec3(0.62, 0.42, 1.0), vec3(1.0), smoothstep(2.0, 3.0, wave));
                   }
                   """,
        },
    };

    /// <summary>
    ///     Returns the game's own symbol for what took the HP, or for an effect that isn't previewed, as
    ///     <see cref="HpLoss.Source"/> names it. Returns <see langword="null"/> when it has none.
    /// </summary>
    public static Texture2D? IconOf(string? source)
    {
        if (source == HpLoss.ATTACK)
            return Attack;

        if (source?.Split('.') is not [{ } category, { } entry])
            return null;

        return ModelDb.GetByIdOrNull<AbstractModel>(new ModelId(category, entry)) switch
        {
            PowerModel power => power.Icon,
            OrbModel orb => orb.Icon,
            RelicModel relic => relic.Icon,
            CardModel card => card.EnergyIcon,
            _ => null,
        };
    }

    private static Texture2D Load(string path)
    {
        return ResourceLoader.Load<Texture2D>(ImageHelper.GetImagePath(path));
    }
}

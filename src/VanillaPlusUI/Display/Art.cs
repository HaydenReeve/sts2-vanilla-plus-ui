using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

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
    public static readonly Texture2D Heart = Load("atlases/ui_atlas.sprites/top_bar/top_bar_heart.tres");
    public static readonly Texture2D Unknown = Load("atlases/intent_atlas.sprites/intent_unknown.tres");

    /// <summary>
    ///     The game's attack intents, from the smallest attack to the largest.
    /// </summary>
    private static readonly Texture2D[] attacks = Enumerable
        .Range(1, 5)
        .Select(i => Load($"atlases/intent_atlas.sprites/attack/intent_attack_{i}.tres"))
        .ToArray();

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
    ///     Returns the symbol for what costs the creature HP, and the size to draw it at. An attack that
    ///     is any part of the loss gives the game's attack intent for that much damage. Otherwise the
    ///     largest cause gives its own symbol, or <see langword="null"/> when it has none.
    /// </summary>
    public static (Texture2D? Icon, Vector2 Size) CauseOf(HpOutcome outcome)
    {
        // The attack art has a wide clear margin, so it is drawn larger than the rest and trimmed.
        if (outcome.HpLosses.Any(l => l is
                {
                    Source: HpLoss.ATTACK, Amount: > 0,
                }
            ))
        {
            return (attacks[outcome.Loss switch
            {
                < 5 => 0,
                < 10 => 1,
                < 20 => 2,
                < 40 => 3,
                _ => 4,
            }], new Vector2(30f, 38f));
        }

        string? largest = outcome.HpLosses.GroupBy(l => l.Source).MaxBy(g => g.Sum(l => l.Amount))?.Key;
        return (IconOf(largest), new Vector2(28f, 28f));
    }

    /// <summary>
    ///     Returns the game's own symbol for the model that <see cref="HpLoss.Source"/> names, or
    ///     <see langword="null"/> when it has none.
    /// </summary>
    private static Texture2D? IconOf(string? source)
    {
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

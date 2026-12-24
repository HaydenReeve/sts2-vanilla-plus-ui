using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Display;

/// <summary>
///     One of the game's pictures, and where in it the drawing is without its clear margin, as parts
///     of its size.
/// </summary>
internal readonly record struct Icon(Texture2D Texture, Rect2 Ink)
{
    /// <summary>
    ///     Whether it is drawn as in a mirror, which turns an enemy's sword towards your heart.
    /// </summary>
    public bool Mirrored { get; init; }

    /// <summary>
    ///     Returns how large to draw the picture so that the drawing in it is <paramref name="height"/>
    ///     tall.
    /// </summary>
    public Vector2 SizeFor(float height)
    {
        return Texture.GetSize() * (height / (Ink.Size.Y * Texture.GetHeight()));
    }
}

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

    /// <summary>
    ///     The outline of the game's power amounts.
    /// </summary>
    public static readonly Color Dark = new(0.12f, 0.10208f, 0.0816f);

    /// <summary>
    ///     The outline of the game's own green numbers.
    /// </summary>
    public static readonly Color DarkGreen = new("0F2600");

    public static readonly Texture2D Skull = Load("ui/emote/skull.png");
    public static readonly Texture2D Unknown = Load("atlases/intent_atlas.sprites/intent_unknown.tres");

    /// <summary>
    ///     Where the drawing is in the game's power icons, which fill nearly all of their pictures.
    /// </summary>
    private static readonly Rect2 powerInk = new(0.035f, 0.025f, 0.93f, 0.95f);

    /// <summary>
    ///     The game's attack intents, with the least damage that shows each. Their margins differ.
    /// </summary>
    private static readonly (int From, Icon Icon)[] swords =
    [
        (40, Sword(5, 9, 11, 63, 65)), (20, Sword(4, 12, 14, 61, 64)), (10, Sword(3, 12, 15, 59, 62)),
        (5, Sword(2, 14, 15, 57, 62)), (0, Sword(1, 16, 18, 54, 58)),
    ];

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
    ///     Returns the game's own icon for <paramref name="term"/>, or <see langword="null"/> when it has
    ///     none. An attack has the sword that the game's intent shows for that much damage, and so has a
    ///     card.
    /// </summary>
    public static Icon? IconOf(Term term)
    {
        if (term.Source == HpLoss.ATTACK)
            return SwordFor(-term.Amount);

        if (term.Source?.Split('.') is not [{ } category, { } entry])
            return null;

        return ModelDb.GetByIdOrNull<AbstractModel>(new ModelId(category, entry)) switch
        {
            PowerModel power => new Icon(power.Icon, powerInk),
            OrbModel orb => new Icon(orb.Icon, new Rect2(0.06f, 0.06f, 0.89f, 0.9f)),
            RelicModel relic => new Icon(relic.Icon, powerInk),
            CardModel => SwordFor(-term.Amount),
            _ => null,
        };
    }

    /// <summary>
    ///     Whether the modifier that <paramref name="source"/> names has a term of its own. A debuff such
    ///     as Vulnerable or Weak has, because a card gave it. An enemy's own Strength is part of its
    ///     attack.
    /// </summary>
    public static bool StandsApart(string source)
    {
        return ModelDb.GetByIdOrNull<AbstractModel>(ModelId.Deserialize(source)) is PowerModel
        {
            Type: PowerType.Debuff,
        };
    }

    public static Texture2D Load(string path)
    {
        return ResourceLoader.Load<Texture2D>(ImageHelper.GetImagePath(path));
    }

    private static Icon SwordFor(int damage)
    {
        return swords.First(s => damage >= s.From || s.From == 0).Icon;
    }

    private static Icon Sword(int size, int left, int top, int right, int bottom)
    {
        const float SIDE = 72f;
        return new Icon(
            Load($"atlases/intent_atlas.sprites/attack/intent_attack_{size}.tres"),
            new Rect2(new Vector2(left, top) / SIDE, new Vector2(right - left, bottom - top) / SIDE)
        ) { Mirrored = true };
    }
}

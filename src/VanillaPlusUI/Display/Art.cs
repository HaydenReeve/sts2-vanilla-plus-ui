using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Forecast.Fights;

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
    ///     What draws the picture, or <see langword="null"/> when it is drawn as it is.
    /// </summary>
    public Material? Paint { get; init; }

    /// <summary>The colour that tints the picture.</summary>
    public Color Tint { get; init; } = Colors.White;

    /// <summary>
    ///     The size of the drawing, whose shape <see cref="DrawOn"/> keeps, or <see langword="null"/> when
    ///     it is the picture's own.
    /// </summary>
    public Vector2? Size { get; init; }

    /// <summary>
    ///     How wide the drawing is for each pixel of its height.
    /// </summary>
    public float Shape
    {
        get
        {
            Vector2 drawn = Ink.Size * (Size ?? Texture.GetSize());
            return drawn.X / drawn.Y;
        }
    }

    /// <summary>
    ///     Puts the picture on <paramref name="node"/> so that the drawing in it is
    ///     <paramref name="height"/> tall. Returns where the drawing is on the node.
    /// </summary>
    public Rect2 DrawOn(TextureRect node, float height)
    {
        Vector2 full = new Vector2(height * Shape, height) / Ink.Size;
        node.Texture = Texture;
        node.Material = Paint;
        node.Modulate = Tint;
        node.FlipH = Mirrored;
        node.Size = full;
        Rect2 ink = new(Ink.Position * full, Ink.Size * full);
        return Mirrored ? ink with { Position = ink.Position with { X = full.X - ink.End.X } } : ink;
    }

    /// <summary>
    ///     Returns where a node goes for the drawing at <paramref name="ink"/> on it to start at
    ///     <paramref name="left"/>, with its middle at <paramref name="middle"/>.
    /// </summary>
    public static Vector2 PlaceOf(Rect2 ink, float left, float middle)
    {
        return new Vector2(left, middle - (ink.Size.Y / 2f)) - ink.Position;
    }
}

/// <summary>
///     The game's art that the display draws with.
/// </summary>
internal static class Art
{
    /// <summary>
    ///     The outline of the game's power amounts.
    /// </summary>
    public static readonly Color Dark = new(0.12f, 0.10208f, 0.0816f);

    /// <summary>
    ///     The outline of the game's own green numbers.
    /// </summary>
    public static readonly Color DarkGreen = new("0F2600");

    /// <summary>
    ///     The outline of the number on the game's shield.
    /// </summary>
    public static readonly Color DarkBlue = new(0.042f, 0.3318f, 0.42f);

    /// <summary>
    ///     The game's heart, shield, and small arrow, as the tooltip draws them.
    /// </summary>
    public static readonly Icon HeartIcon = new(
        Load("packed/common_ui/top_bar/top_bar_heart.png"),
        new Rect2(0.08f, 0.05f, 0.85f, 0.8625f)
    );

    /// <summary>
    ///     The game's pale skull, as red as the one at the end of a line.
    /// </summary>
    public static readonly Icon SkullIcon = new(Load("ui/emote/skull.png"), new Rect2(0.042f, 0.014f, 0.93f, 0.944f))
    {
        Tint = new Color(0.988f, 0.322f, 0.314f),
    };

    /// <inheritdoc cref="HeartIcon"/>
    public static readonly Icon ShieldIcon = new(Load("ui/combat/block.png"), new Rect2(0.148f, 0.164f, 0.711f, 0.75f));

    /// <inheritdoc cref="HeartIcon"/>
    public static readonly Icon ArrowIcon = new(
        Load("atlases/ui_atlas.sprites/settings_tiny_right_arrow.tres"),
        new Rect2(0.102f, 0.047f, 0.82f, 0.906f)
    );

    /// <summary>The question mark on an icon.</summary>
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
    ///     Returns the game's own icon for <paramref name="term"/>, or <see langword="null"/> when it has
    ///     none. An attack has the sword that the game's intent shows for that much damage. Of the
    ///     cards, one that hurts your side is a small card, and one that hurts an enemy has the
    ///     sword.
    /// </summary>
    public static Icon? IconOf(Term term)
    {
        if (term.DeathOdds is not null)
            return SkullIcon;

        if (term.Source == HpLoss.ATTACK)
            return SwordFor(-term.Amount);

        return ModelOf(term.Source) switch
        {
            PowerModel power => new Icon(power.Icon, powerInk),
            OrbModel orb => new Icon(orb.Icon, new Rect2(0.06f, 0.06f, 0.89f, 0.9f)),
            RelicModel relic => new Icon(relic.Icon, powerInk),
            CardModel card when term.ShowsCard => CardPicture.Of(card),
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
        return ModelOf(source) is PowerModel
        {
            Type: PowerType.Debuff,
        };
    }

    /// <summary>
    ///     Returns the icon of what <paramref name="cause"/> names in the tooltip. It is as
    ///     <see cref="IconOf"/> gives it, but a sword points as it does in the game, and every card is a
    ///     small card.
    /// </summary>
    public static Icon? TipIconOf(Term cause)
    {
        return IconOf(cause with { ShowsCard = true }) is
            { } icon
            ? icon with { Mirrored = false }
            : null;
    }

    /// <summary>
    ///     Returns the name that the player sees for what <paramref name="source"/> names, or the
    ///     identifier when it has none.
    /// </summary>
    public static string NameOf(string? source)
    {
        return TitleOf(source) ?? source?.Split('.')[^1].Capitalize() ?? "?";
    }

    /// <summary>
    ///     Returns the name that the player sees for what <paramref name="source"/> names, or the name of
    ///     its mod when that gives it none. Returns <see langword="null"/> when there is neither, as for
    ///     code that a mod changes.
    /// </summary>
    public static string? TitleOf(string? source)
    {
        AbstractModel? model = ModelOf(source);
        LocString? name = model switch
        {
            PowerModel power => power.Title,
            RelicModel relic => relic.Title,
            OrbModel orb => orb.Title,
            CardModel card => card.TitleLocString,
            PotionModel potion => potion.Title,
            EnchantmentModel enchantment => enchantment.Title,
            AfflictionModel affliction => affliction.Title,
            MonsterModel monster => monster.Title,
            ModifierModel modifier => modifier.Title,
            _ => null,
        };
        if (name?.Exists() == true)
            return name.GetFormattedText();

        return model is null || model.GetType().Assembly == typeof(AbstractModel).Assembly
            ? null
            : GameplayMods.NameOf(model.GetType().Assembly);
    }

    private static Texture2D Load(string path)
    {
        return ResourceLoader.Load<Texture2D>(ImageHelper.GetImagePath(path));
    }

    private static AbstractModel? ModelOf(string? source)
    {
        return source?.Split('.') is [{ } category, { } entry]
            ? ModelDb.GetByIdOrNull<AbstractModel>(new ModelId(category, entry))
            : null;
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

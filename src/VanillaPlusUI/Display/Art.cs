using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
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
    ///     The 1×1 transparent fallback texture that <see cref="Load"/> and <see cref="HeartShader"/>
    ///     return when a texture is missing, invalid, or too small.
    /// </summary>
    internal static ImageTexture Missing => Fallback.Texture;

    /// <summary>
    ///     The game's heart, shield, and small arrow, as the tooltip draws them.
    /// </summary>
    public static Icon HeartIcon => BuiltIn.Heart;

    /// <summary>
    ///     The game's pale skull, as red as the one at the end of a line.
    /// </summary>
    public static Icon SkullIcon => BuiltIn.Skull;

    /// <inheritdoc cref="HeartIcon"/>
    public static Icon ShieldIcon => BuiltIn.Shield;

    /// <inheritdoc cref="HeartIcon"/>
    public static Icon ArrowIcon => BuiltIn.Arrow;

    /// <summary>The question mark on an icon.</summary>
    public static Texture2D Unknown => BuiltIn.UnknownIcon;

    /// <summary>
    ///     Power, orb, and relic model IDs whose icons failed to load. Lookups skip these IDs so each
    ///     failure logs once.
    /// </summary>
    private static readonly HashSet<string> brokenModels = [];

    /// <summary>
    ///     Where the drawing is in the game's power icons, which fill nearly all of their pictures.
    /// </summary>
    private static readonly Rect2 powerInk = new(0.035f, 0.025f, 0.93f, 0.95f);

    /// <summary>
    ///     Returns whether <paramref name="texture"/> is a valid Godot instance with positive dimensions.
    ///     For an <see cref="AtlasTexture"/>, this also checks its backing atlas.
    /// </summary>
    internal static bool IsUsable([NotNullWhen(true)] Texture2D? texture)
    {
        if (texture is null || !GodotObject.IsInstanceValid(texture))
            return false;

        return texture is AtlasTexture atlas
            ? IsUsable(atlas.Atlas)
            : texture.GetSize() is
            {
                X: > 0f, Y: > 0f
            };
    }

    /// <summary>
    ///     Loads a game image outside Godot's shared cache. When the image is missing or unusable, logs a
    ///     warning and returns <see cref="Missing"/>.
    /// </summary>
    internal static Texture2D Load(string path)
    {
        string fullPath = ImageHelper.GetImagePath(path);

        if (!ResourceLoader.Exists(fullPath))
        {
            Log.Warn($"[VanillaPlusUI] Missing texture: {fullPath}");
            return Missing;
        }

        try
        {
            // CacheMode.Ignore keeps standalone PNG textures out of AssetCache.UnloadMissedCacheAssets.
            Texture2D? texture = ResourceLoader.Load<Texture2D>(fullPath, null, ResourceLoader.CacheMode.Ignore);
            if (IsUsable(texture))
                return texture;

            Log.Warn($"[VanillaPlusUI] Unusable texture: {fullPath}");
        }
        catch (Exception ex)
        {
            Log.Warn($"[VanillaPlusUI] Failed to load texture {fullPath}: {ex.Message}");
            ModEntry.Reports.Tell(ex);
        }

        return Missing;
    }

    /// <summary>
    ///     Returns the game's own icon for <paramref name="term"/>, or <see langword="null"/> when it has
    ///     none. An attack has the sword that the game's intent shows for that much damage. Of the
    ///     cards, one that hurts your side is a small card, and one that hurts an enemy has the
    ///     sword. The heal intent stands for a monster that heals itself. A total has that one, the sword,
    ///     or the shield.
    /// </summary>
    public static Icon? IconOf(Term term)
    {
        if (term.IsTotal)
            return term.Kind switch
            {
                TermKind.Block => BuiltIn.Shield,
                TermKind.Healing => BuiltIn.Heal,
                _ => SwordFor(-term.Amount),
            };

        if (term.Source == HpLoss.ATTACK)
            return SwordFor(-term.Amount);

        if (term.Source is not
            { } source)
            return null;

        return ModelOf(source) switch
        {
            PowerModel power => ModelIcon(source, () => power.Icon, powerInk),
            OrbModel orb => ModelIcon(source, () => orb.Icon, new Rect2(0.06f, 0.06f, 0.89f, 0.9f)),
            RelicModel relic => ModelIcon(source, () => relic.Icon, powerInk),
            CardModel card when term.ShowsCard => CardPicture.Of(card),
            CardModel => SwordFor(-term.Amount),
            MonsterModel when term.Amount > 0 => BuiltIn.Heal,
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

    private static Icon? ModelIcon(string source, Func<Texture2D?> load, Rect2 ink)
    {
        if (brokenModels.Contains(source))
            return null;

        try
        {
            Texture2D? texture = load();
            if (IsUsable(texture))
                return new Icon(texture, ink);

            Log.Warn($"[VanillaPlusUI] Missing or invalid icon for {source}");
        }
        catch (Exception ex)
        {
            Log.Warn($"[VanillaPlusUI] Failed to load icon for {source}: {ex.Message}");
            ModEntry.Reports.Tell(ex);
        }

        _ = brokenModels.Add(source);
        return null;
    }

    private static AbstractModel? ModelOf(string? source)
    {
        return source?.Split('.') is [{ } category, { } entry]
            ? ModelDb.GetByIdOrNull<AbstractModel>(new ModelId(category, entry))
            : null;
    }

    private static Icon SwordFor(int damage)
    {
        return BuiltIn.Swords.First(s => damage >= s.From || s.From == 0).Icon;
    }

    private static Icon Sword(int size, int left, int top, int right, int bottom)
    {
        const float SIDE = 72f;
        return new Icon(
            Load($"atlases/intent_atlas.sprites/attack/intent_attack_{size}.tres"),
            new Rect2(new Vector2(left, top) / SIDE, new Vector2(right - left, bottom - top) / SIDE)
        ) { Mirrored = true };
    }

    /// <summary>
    ///     Holds <see cref="Texture"/> in its own lazy type, separate from <see cref="BuiltIn"/>.
    ///     Reordering fields in <see cref="BuiltIn"/> leaves <see cref="Texture"/> available before
    ///     <see cref="Load"/> runs.
    /// </summary>
    private static class Fallback
    {
        public static readonly ImageTexture Texture = ImageTexture.CreateFromImage(
            Image.CreateEmpty(1, 1, false, Image.Format.Rgba8)
        );
    }

    /// <summary>
    ///     Loads built-in textures on first access. Headless callers of <see cref="TitleOf"/> and
    ///     <see cref="StandsApart"/> avoid loading Godot resources.
    /// </summary>
    private static class BuiltIn
    {
        public static readonly Icon Heart = new(
            Load("packed/common_ui/top_bar/top_bar_heart.png"),
            new Rect2(0.08f, 0.05f, 0.85f, 0.8625f)
        );

        public static readonly Icon Skull = new(Load("ui/emote/skull.png"), new Rect2(0.042f, 0.014f, 0.93f, 0.944f))
        {
            Tint = new Color(0.988f, 0.322f, 0.314f),
        };

        public static readonly Icon Shield = new(Load("ui/combat/block.png"), new Rect2(0.148f, 0.164f, 0.711f, 0.75f));

        public static readonly Icon Arrow = new(
            Load("atlases/ui_atlas.sprites/settings_tiny_right_arrow.tres"),
            new Rect2(0.102f, 0.047f, 0.82f, 0.906f)
        );

        public static readonly Icon Heal = new(
            Load("packed/intents/intent_heal.png"),
            new Rect2(0.236f, 0.222f, 0.542f, 0.569f)
        );

        public static readonly Texture2D UnknownIcon = Load("atlases/intent_atlas.sprites/intent_unknown.tres");

        /// <summary>
        ///     The game's attack intents, with the least damage that shows each. Their margins differ.
        /// </summary>
        public static readonly (int From, Icon Icon)[] Swords =
        [
            (40, Sword(5, 9, 11, 63, 65)), (20, Sword(4, 12, 14, 61, 64)), (10, Sword(3, 12, 15, 59, 62)),
            (5, Sword(2, 14, 15, 57, 62)), (0, Sword(1, 16, 18, 54, 58)),
        ];
    }
}

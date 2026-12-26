using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;

namespace VanillaPlusUI.Display;

/// <summary>
///     Numbers in the style of the game's power amounts, as labels of the game's own kind, so each
///     player gets the font of their language.
/// </summary>
internal static class Digits
{
    /// <summary>
    ///     How far the middle of a digit is above the line it stands on, for each pixel of font size.
    /// </summary>
    private const float MIDDLE = 0.34375f;

    /// <summary>
    ///     Adds a label to <paramref name="parent"/> with the font of <paramref name="like"/>.
    ///     <paramref name="outline"/> is how wide its outline is for each pixel of font size, and a
    ///     power's amount has the default.
    /// </summary>
    public static MegaLabel Add(Node parent, MegaLabel like, int size, float outline = 10f / 18f)
    {
        MegaLabel label = (MegaLabel)like.Duplicate();
        label.AutoSizeEnabled = false;
        label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.VerticalAlignment = VerticalAlignment.Top;
        label.Modulate = Colors.White;
        label.ZIndex = 0;
        label.Material = null;
        label.Visible = true;
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        label.Text = "";
        SetSize(label, size, outline);
        label.AddThemeConstantOverride("shadow_offset_x", size / 6);
        label.AddThemeConstantOverride("shadow_offset_y", size / 6);
        label.AddThemeConstantOverride("shadow_outline_size", 1);
        label.AddThemeColorOverride(ThemeConstants.Label.FontShadowColor, new Color(0f, 0f, 0f, 0.188f));
        SetColor(label, StsColors.cream);
        parent.AddChild(label);
        return label;
    }

    /// <summary>
    ///     Adds a question mark for something that may not happen, which bobs. It is turned a little to
    ///     the left or, when <paramref name="right"/> is set, to the right.
    /// </summary>
    public static MegaLabel AddMark(Node parent, MegaLabel like, int size, bool right = false)
    {
        MegaLabel mark = Add(parent, like, size);
        mark.Text = "?";
        mark.Material = Bob.NewMaterial(
            new Vector2(WidthOf(mark, "?", size) / 2f, MiddleOf(mark, size)),
            size,
            right
        );
        SetColor(mark, StsColors.gold);
        return mark;
    }

    /// <summary>
    ///     Gives a number its font size, and an outline that is <paramref name="outline"/> wide for each
    ///     pixel of it.
    /// </summary>
    public static void SetSize(Label label, int size, float outline)
    {
        label.AddThemeFontSizeOverride(ThemeConstants.Label.FontSize, size);
        label.AddThemeConstantOverride(ThemeConstants.Label.OutlineSize, Mathf.RoundToInt(size * outline));
    }

    /// <summary>
    ///     Gives a number its colour, and the outline that the game gives that colour.
    /// </summary>
    public static void SetColor(Label label, Color color)
    {
        label.AddThemeColorOverride(ThemeConstants.Label.FontColor, color);
        label.AddThemeColorOverride(
            ThemeConstants.Label.FontOutlineColor,
            color == StsColors.green ? Art.DarkGreen : Art.Dark
        );
    }

    /// <summary>
    ///     How wide <paramref name="text"/> is. The font puts a pixel after each letter, and the last
    ///     one's doesn't count.
    /// </summary>
    public static float WidthOf(Label label, string text, int size)
    {
        return label.GetThemeFont(ThemeConstants.Label.Font).GetStringSize(text, fontSize: size).X - 1f;
    }

    /// <summary>
    ///     How far below the top of a line of text the middle of its digits is.
    /// </summary>
    public static float MiddleOf(Label label, int size)
    {
        return label.GetThemeFont(ThemeConstants.Label.Font).GetAscent(size) - (MIDDLE * size);
    }

    /// <summary>
    ///     Starts a number at <paramref name="x"/>, with the middle of its digits at
    ///     <paramref name="middle"/>.
    /// </summary>
    public static void Place(Label label, float x, float middle, int size)
    {
        label.Position = new Vector2(x, middle - MiddleOf(label, size));
    }

    /// <summary>
    ///     Turns a number white and larger for a moment, because it has just changed to
    ///     <paramref name="color"/>.
    /// </summary>
    public static Tween? Pop(Label label, Color color, Vector2 pivot)
    {
        const double UP = 0.05;
        const double BACK = 0.4;

        if (!Motion.Plays || !label.IsVisibleInTree())
            return null;

        label.PivotOffset = pivot;
        Tween tween = label.CreateTween();
        tween.TweenProperty(label, "scale", Vector2.One * 1.12f, UP);
        tween.Parallel().TweenProperty(label, "theme_override_colors/font_color", Colors.White, UP);
        tween.TweenProperty(label, "scale", Vector2.One, BACK);
        tween.Parallel().TweenProperty(label, "theme_override_colors/font_color", color, BACK);
        return tween;
    }
}

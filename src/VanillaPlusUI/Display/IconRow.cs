using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;

namespace VanillaPlusUI.Display;

/// <summary>One icon, one number, or both.</summary>
internal readonly record struct Cell(Texture2D? Icon, string Text = "")
{
    /// <summary>
    ///     The room the icon takes. A texture of another shape fills it and loses what is outside, which
    ///     trims a clear margin.
    /// </summary>
    public Vector2 IconSize { get; init; }

    public Color IconColor { get; init; } = Colors.White;
    public int FontSize { get; init; } = 24;
    public Color TextColor { get; init; } = StsColors.cream;
    public Color OutlineColor { get; init; } = new("1F1A15");
}

/// <summary>
///     A row of icons and numbers in the style of the game's HP number. The layout places
///     <see cref="Node"/> and calls <see cref="Show"/> as often as it likes, because
///     the row keeps its nodes and redraws only when the cells change.
/// </summary>
internal sealed class IconRow
{
    private const int CELL_GAP = 8;
    private const int ICON_GAP = 2;

    private readonly List<(HBoxContainer Box, TextureRect Icon, MegaLabel Text)> boxes = new();
    private readonly MegaLabel style;
    private IReadOnlyList<Cell> shown = [];

    public HBoxContainer Node { get; } = NewBox(CELL_GAP);

    /// <summary>
    ///     Creates an empty row whose numbers copy the font and shadow of <paramref name="style"/>.
    /// </summary>
    public IconRow(MegaLabel style)
    {
        this.style = style;
    }

    public void Show(IReadOnlyList<Cell> cells)
    {
        if (cells.SequenceEqual(shown))
            return;

        shown = cells;
        while (boxes.Count < cells.Count)
            boxes.Add(NewCell());

        for (int i = 0; i < boxes.Count; i++)
        {
            (HBoxContainer box, TextureRect icon, MegaLabel text) = boxes[i];
            box.Visible = i < cells.Count;
            if (!box.Visible)
                continue;

            Cell cell = cells[i];
            icon.Visible = cell.Icon is not null;
            icon.Texture = cell.Icon;
            icon.SelfModulate = cell.IconColor;
            icon.CustomMinimumSize = cell.IconSize;
            text.Visible = cell.Text.Length > 0;
            text.Text = cell.Text;
            text.AddThemeFontSizeOverride(ThemeConstants.Label.FontSize, cell.FontSize);
            text.AddThemeConstantOverride(ThemeConstants.Label.OutlineSize, (cell.FontSize * 2) / 3);
            text.AddThemeColorOverride(ThemeConstants.Label.FontColor, cell.TextColor);
            text.AddThemeColorOverride(ThemeConstants.Label.FontOutlineColor, cell.OutlineColor);
        }
    }

    /// <summary>
    ///     How wide the row is with <paramref name="cells"/> in it.
    /// </summary>
    public float WidthOf(IReadOnlyList<Cell> cells)
    {
        Font font = style.GetThemeFont(ThemeConstants.Label.Font);
        return cells.Sum(
                c => (c.Icon is null ? 0f : c.IconSize.X)
                    + (c.Icon is null || c.Text.Length == 0 ? 0f : ICON_GAP)
                    + (c.Text.Length == 0 ? 0f : font.GetStringSize(c.Text, fontSize: c.FontSize).X)
            )
            + (CELL_GAP * (cells.Count - 1));
    }

    private (HBoxContainer Box, TextureRect Icon, MegaLabel Text) NewCell()
    {
        HBoxContainer box = NewBox(ICON_GAP);
        TextureRect icon = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        MegaLabel text = (MegaLabel)style.Duplicate();
        text.AutoSizeEnabled = false;
        text.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        text.Modulate = Colors.White;

        box.AddChild(icon);
        box.AddChild(text);
        Node.AddChild(box);
        return (box, icon, text);
    }

    private static HBoxContainer NewBox(int separation)
    {
        HBoxContainer box = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", separation);
        return box;
    }
}

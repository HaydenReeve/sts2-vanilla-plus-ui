using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace VanillaPlusUI.Display;

/// <summary>
///     The game's own hover tip, filled with a <see cref="TipText"/>. There is one for every creature,
///     and nothing happens in it while it is closed or says the same.
/// </summary>
internal sealed class ForecastTip
{
    private const string SCENE = "ui/hover_tip";

    /// <summary>The game's one text size in a tooltip.</summary>
    private const int FONT = 22;

    /// <summary>
    ///     The room for text in a tip as wide as the game's own.
    /// </summary>
    private const float WIDTH = 301f;

    private const float HEADING = 28f;
    private const float ROW = 30f;
    private const float NAME = 26f;
    private const float NAME_GAP = 4f;

    /// <summary>
    ///     The heights of the icon of an effect, of one that changes an effect, of the shield, and of the
    ///     heart and the skull.
    /// </summary>
    private const float ICON = 25f, SMALL_ICON = 21f, SHIELD = 25f, HEART = 23f;

    /// <summary>The most room an icon takes on a row.</summary>
    private const float WIDEST_ICON = 30f;

    /// <summary>
    ///     The gaps between two effects, and between an effect and what changes it.
    /// </summary>
    private const float GAP = 18f, TIGHT = 6f;

    /// <summary>
    ///     How far the figure beside a shield, a heart, and a skull starts from it.
    /// </summary>
    private const float PAST_SHIELD = 28f, PAST_HEART = 32f, PAST_SKULL = 27f;

    private const float COLUMN_GAP = 10f;

    private static readonly Color grey = new("A9B4BA");

    /// <summary>
    ///     Turns the game's pale skull red, as the skull on the line is.
    /// </summary>
    private static readonly Color skullRed = new(0.988f, 0.322f, 0.314f);

    private readonly Font plain;
    private readonly Control root;
    private readonly MegaLabel title;
    private Control? body;

    public ForecastTip()
    {
        root = ResourceLoader.Load<PackedScene>(SceneHelper.GetScenePath(SCENE)).Instantiate<Control>();
        root.Visible = false;
        title = root.GetNode<MegaLabel>("%Title");
        title.GetParent<Control>().Visible = false;
        RichTextLabel description = root.GetNode<RichTextLabel>("%Description");
        description.Visible = false;
        plain = description.GetThemeFont("normal_font");
        NGame.Instance!.HoverTipsContainer!.AddChild(root);
    }

    /// <summary>
    ///     Shows <paramref name="text"/>, or nothing when it is <see langword="null"/>.
    ///     <paramref name="change"/> is what the hovered card does to the HP it ends on.
    ///     <paramref name="placeFor"/> gives the corner of a tip of the size it is given.
    /// </summary>
    public void Show(TipText? text, Change change, Func<Vector2, Vector2> placeFor)
    {
        root.Visible = text is not null;
        if (text is null)
            return;

        Fill(text, change);
        root.GlobalPosition = placeFor(root.Size);
    }

    /// <summary>
    ///     Moves the game's own tips for <paramref name="owner"/> beside this one, when both are open and
    ///     one lies over the other.
    /// </summary>
    public void MakeRoom(Control owner)
    {
        const float SPACE = 5f;

        if (!root.Visible
            || !AccessTools
                .StaticFieldRefAccess<Dictionary<Control, NHoverTipSet>>(typeof(NHoverTipSet), "_activeHoverTips")
                .TryGetValue(owner, out NHoverTipSet? tips))
            return;

        Rect2 area = root.GetGlobalRect();
        List<Rect2> columns = tips
            .GetChildren()
            .OfType<Control>()
            .Where(c => c.GetChildCount() > 0)
            .Select(c => c.GetGlobalRect())
            .ToList();
        if (!columns.Exists(c => c.Intersects(area)))
            return;

        Rect2 taken = columns.Aggregate((all, next) => all.Merge(next));

        float right = area.End.X + SPACE;
        float left = area.Position.X - SPACE - taken.Size.X;
        bool goesRight = right + taken.Size.X <= root.GetViewportRect().Size.X;
        tips.GlobalPosition += new Vector2((goesRight ? right : Math.Max(0f, left)) - taken.Position.X, 0f);
    }

    /// <summary>
    ///     Sets out effects of <paramref name="widths"/> in rows, and returns the index of the first one
    ///     in each. The last row keeps <paramref name="right"/> clear for its figures, which take a row of
    ///     their own when one effect alone leaves too little room.
    /// </summary>
    public static List<int> RowsOf(IReadOnlyList<float> widths, float right)
    {
        List<int> rows = [0];
        float x = 0f;

        for (int i = 0; i < widths.Count; i++)
        {
            if (i > rows[^1] && x + widths[i] > WIDTH)
            {
                rows.Add(i);
                x = 0f;
            }

            x += widths[i] + GAP;
        }

        if (x + right <= WIDTH)
            return rows;

        // The last effect goes down beside the figures, if it fits there.
        bool moves = widths.Count - rows[^1] > 1 && widths[^1] + GAP + right <= WIDTH;
        rows.Add(moves ? widths.Count - 1 : widths.Count);
        return rows;
    }

    private void Fill(TipText text, Change change)
    {
        if (body is not null)
        {
            body.GetParent().RemoveChild(body);
            body.QueueFree();
        }

        body = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        title.GetParent().GetParent().AddChild(body);
        WriteHeading(text, change);
        body.CustomMinimumSize = new Vector2(WIDTH, WriteNotCounted(text, WriteMoments(text, HEADING)));
        root.ResetSize();
    }

    /// <summary>
    ///     Writes the HP before and after, such as 80 to 71, or to a skull with its odds and the HP of
    ///     every other way it can go.
    /// </summary>
    private void WriteHeading(TipText text, Change change)
    {
        const float MIDDLE = HEADING / 2f;
        const float SPACE = 9f;
        const float PICTURE = HEART + 1f;
        Color color = change switch
        {
            Change.Better => StsColors.green,
            Change.Worse => StsColors.red,
            _ => StsColors.cream,
        };

        Draw(Art.HeartIcon, 0f, MIDDLE, PICTURE);
        float x = PAST_HEART + 1f;
        x += Write($"{text.Hp}", x, MIDDLE, StsColors.cream, true) + SPACE;
        Draw(Art.ArrowIcon, x, MIDDLE, 15f);
        x += 21f;

        if (text.Worst > 0)
            x += Write($"{text.Worst}", x, MIDDLE, color, true);
        else
        {
            x += Draw(Art.SkullIcon, x, MIDDLE, PICTURE, skullRed);
            if (text.Odds is not null)
                x += 5f + Write(text.Odds, x + 5f, MIDDLE, StsColors.red, true);
        }

        if (text.Others is var (least, most))
        {
            x += SPACE;
            x += Write("or", x, MIDDLE, grey) + SPACE;
            Draw(Art.HeartIcon, x, MIDDLE, PICTURE);
            x += PAST_HEART + 1f;
            x += Write(least == most ? $"{most}" : $"{least}\u2013{most}", x, MIDDLE, StsColors.cream, true);
        }

        if (text.NotCounted.Count > 0)
            Write("?", x + (text.Worst > 0 ? 0f : 5f), MIDDLE, StsColors.gold, true);
    }

    /// <summary>
    ///     Writes every moment from <paramref name="y"/> down, and returns where they end. The block and
    ///     the HP after a moment are on the right of its last row, each in a column of its own.
    /// </summary>
    private float WriteMoments(TipText text, float y)
    {
        float hpColumn = text.Moments.Select(HpWidth).Prepend(0f).Max();
        float blockColumn = PAST_SHIELD + text.Moments.Select(m => WidthOf($"{m.Block}")).Prepend(0f).Max();

        foreach (TipMoment moment in text.Moments)
        {
            if (moment.Name is not null)
                y = WriteName(moment.Name, y);

            float right = hpColumn + (moment.Block > 0 ? blockColumn + COLUMN_GAP : 0f);
            List<int> rows = RowsOf(moment.Effects.Select(WidthOf).ToList(), right);

            for (int row = 0; row < rows.Count; row++)
            {
                float x = 0f;
                int next = row + 1 < rows.Count ? rows[row + 1] : moment.Effects.Count;
                for (int i = rows[row]; i < next; i++)
                    x += WriteEffect(moment.Effects[i], x, y + (ROW / 2f)) + GAP;

                y += ROW;
            }

            WriteFigures(moment, WIDTH - hpColumn, WIDTH - hpColumn - COLUMN_GAP - blockColumn, y - (ROW / 2f));
        }

        return y;

        float HpWidth(TipMoment moment)
        {
            return moment.Hp > 0
                ? PAST_HEART + WidthOf($"{moment.Hp}")
                : PAST_SKULL + (moment.Missing > 0 ? WidthOf(TipText.Signed(-moment.Missing)) : 0f);
        }
    }

    private void WriteFigures(TipMoment moment, float hpColumn, float blockColumn, float middle)
    {
        if (moment.Hp > 0)
        {
            Draw(Art.HeartIcon, hpColumn, middle, HEART);
            Write($"{moment.Hp}", hpColumn + PAST_HEART, middle, StsColors.cream);
        }
        else
        {
            Draw(Art.SkullIcon, hpColumn, middle, HEART, skullRed);
            if (moment.Missing > 0)
                Write(TipText.Signed(-moment.Missing), hpColumn + PAST_SKULL, middle, StsColors.cream);
        }

        if (moment.Block == 0)
            return;

        Draw(Art.ShieldIcon, blockColumn, middle, SHIELD);
        Write($"{moment.Block}", blockColumn + PAST_SHIELD, middle, StsColors.cream);
    }

    /// <summary>
    ///     Writes the name of each thing that the forecast leaves out, and returns where they end.
    /// </summary>
    private float WriteNotCounted(TipText text, float y)
    {
        const float SPACE = 7f;

        if (text.NotCounted.Count == 0)
            return y;

        y = WriteName("Not counted", y);
        float x = 0f;

        foreach (string name in text.NotCounted.Select(Art.NameOf))
        {
            float wide = WidthOf(name) + SPACE + WidthOf("?");

            if (x > 0f && x + wide > WIDTH)
            {
                x = 0f;
                y += ROW;
            }

            Write(name, x, y + (ROW / 2f), StsColors.gold);
            Write("?", x + WidthOf(name) + SPACE, y + (ROW / 2f), StsColors.gold);
            x += wide + GAP;
        }

        return y + ROW;
    }

    /// <summary>
    ///     Writes the name of a moment, and returns where its rows start.
    /// </summary>
    private float WriteName(string name, float y)
    {
        // The heading has no gap under it.
        if (y > HEADING)
            y += NAME_GAP;

        Write(name, 0f, y + (NAME / 2f) + 1f, grey);
        return y + NAME;
    }

    private float WidthOf(IReadOnlyList<TipPart> effect)
    {
        return WriteEffect(effect, null, 0f);
    }

    /// <summary>
    ///     Writes one effect from <paramref name="left"/>, or only measures it when that is
    ///     <see langword="null"/>. Returns how wide it is.
    /// </summary>
    private float WriteEffect(IReadOnlyList<TipPart> effect, float? left, float middle)
    {
        float x = 0f;

        for (int i = 0; i < effect.Count; i++)
        {
            (Term? cause, string figure, TipColor tone) = effect[i];
            if (i > 0)
                x += TIGHT;

            x += WriteCause(cause, i == 0 ? ICON : SMALL_ICON, left + x, middle);
            Color color = tone switch
            {
                TipColor.Loss => StsColors.red,
                TipColor.Gain => StsColors.green,
                _ => StsColors.blue,
            };
            x += left is null ? WidthOf(figure) : Write(figure, left.Value + x, middle, color);
        }

        return x;
    }

    /// <summary>
    ///     Draws the icon of <paramref name="cause"/>, or writes its name in gold when it has none.
    ///     Returns how far from <paramref name="left"/> its figure starts.
    /// </summary>
    private float WriteCause(Term? cause, float height, float? left, float middle)
    {
        const float PAST_ICON = 4f;
        const float PAST_NAME = 7f;

        if (cause is not
            { } named)
        {
            DrawEmptyShield(left, middle);
            return PAST_SHIELD;
        }

        if (Art.TipIconOf(named) is not
            { } icon)
        {
            string name = Art.NameOf(named.Source);
            if (left is not null)
                Write(name, left.Value, middle, StsColors.gold);

            return WidthOf(name) + PAST_NAME;
        }

        Vector2 ink = icon.Ink.Size * icon.Texture.GetSize();
        height = Math.Min(height, (WIDEST_ICON * ink.Y) / ink.X);
        if (left is not null)
            Draw(icon, left.Value, middle, height);

        return ((height * ink.X) / ink.Y) + PAST_ICON;
    }

    /// <summary>
    ///     Draws a dark shield inside the rim of a whole one.
    /// </summary>
    private void DrawEmptyShield(float? left, float middle)
    {
        const float RIM = 3f;

        if (left is null)
            return;

        Draw(Art.ShieldIcon, left.Value, middle, SHIELD);
        Draw(Art.ShieldIcon, left.Value + RIM, middle, SHIELD - (2f * RIM), new Color(0.22f, 0.25f, 0.3f));
    }

    /// <summary>
    ///     Draws <paramref name="icon"/> with its left edge at <paramref name="left"/>, and returns how
    ///     wide it is.
    /// </summary>
    private float Draw(Icon icon, float left, float middle, float height, Color? tint = null)
    {
        TextureRect node = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Modulate = tint ?? Colors.White,
        };
        body!.AddChild(node);
        Rect2 ink = icon.DrawOn(node, height);
        node.Position = Icon.PlaceOf(ink, left, middle);
        return ink.Size.X;
    }

    /// <summary>
    ///     Writes <paramref name="text"/> from <paramref name="left"/>, and returns how wide it is.
    /// </summary>
    private float Write(string text, float left, float middle, Color color, bool bold = false)
    {
        MegaLabel label = (MegaLabel)title.Duplicate();
        label.Visible = true;
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        label.AddThemeColorOverride(ThemeConstants.Label.FontColor, color);
        if (!bold)
            label.AddThemeFontOverride(ThemeConstants.Label.Font, plain);

        label.Text = text;
        body!.AddChild(label);
        label.Position = new Vector2(left, middle - (ROW / 2f));
        label.Size = new Vector2(0f, ROW);
        return WidthOf(text, bold);
    }

    private float WidthOf(string text, bool bold = false)
    {
        Font font = bold ? title.GetThemeFont(ThemeConstants.Label.Font) : plain;
        return font.GetStringSize(text, fontSize: FONT).X;
    }
}

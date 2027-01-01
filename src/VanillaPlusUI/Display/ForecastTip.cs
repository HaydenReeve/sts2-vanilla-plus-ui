using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

using VanillaPlusUI.Core.Display;

namespace VanillaPlusUI.Display;

/// <summary>
///     The game's own hover tip, filled with a <see cref="TipText"/>. There is one for every creature,
///     and it keeps its labels and pictures. The engine draws one again only when it is set to
///     something else, so a tooltip that says nearly the same costs little more than one that stays.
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

    /// <summary>
    ///     The gap before the arrow in the first two rows, the height of a heart there, and how far the
    ///     figure beside that starts from it.
    /// </summary>
    private const float ARROW_GAP = 9f, PICTURE = HEART + 1f, PAST_PICTURE = PAST_HEART + 1f;

    private static readonly Color grey = new("A9B4BA");

    private static readonly AccessTools.FieldRef<Dictionary<Control, NHoverTipSet>> gameTips
        = AccessTools.StaticFieldRefAccess<Dictionary<Control, NHoverTipSet>>(
            AccessTools.Field(typeof(NHoverTipSet), "_activeHoverTips")
        );

    private readonly Control body = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

    private readonly Font bold;
    private readonly Reused<MegaLabel> boldWords;
    private readonly Dictionary<string, List<int>> breaks = [];
    private readonly string language = LocManager.Instance.Language;
    private readonly TipLines lines;

    /// <summary>
    ///     The effects of a moment with a name for whatever changes them. None is ever broken, because
    ///     they are used only when each fits in a row.
    /// </summary>
    private readonly TipLines named;

    /// <summary>
    ///     Breaks a text where the game's own tooltips do. It is too narrow for any word, so it breaks at
    ///     every place that it can.
    /// </summary>
    private readonly TextParagraph narrow = new()
    {
        Width = 1f, BreakFlags = TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound,
    };

    private readonly TipPhrases phrases = TipPhrases.In(LocManager.Instance.Language);
    private readonly Reused<TextureRect> pictures;
    private readonly Font plain;
    private readonly Control root;
    private readonly MegaLabel title;
    private readonly Reused<MegaLabel> words;

    /// <summary>
    ///     Whether its fonts are those of the language that the game is in now.
    /// </summary>
    public bool IsCurrent => language == LocManager.Instance.Language;

    /// <summary>
    ///     Loads the game's tip, and makes the labels and pictures of a usual round. That takes longer
    ///     than a frame, so do it while a room loads.
    /// </summary>
    public ForecastTip()
    {
        root = ResourceLoader.Load<PackedScene>(SceneHelper.GetScenePath(SCENE)).Instantiate<Control>();
        root.Visible = false;
        title = root.GetNode<MegaLabel>("%Title");
        title.GetParent<Control>().Visible = false;
        RichTextLabel description = root.GetNode<RichTextLabel>("%Description");
        description.Visible = false;
        title.GetParent().GetParent().AddChild(body);

        // On the screen, the labels have the fonts of the player's language.
        NGame.Instance!.HoverTipsContainer!.AddChild(root);
        bold = title.GetThemeFont(ThemeConstants.Label.Font);
        plain = description.GetThemeFont("normal_font");
        boldWords = new Reused<MegaLabel>(() => MakeWord(bold), 4);
        words = new Reused<MegaLabel>(() => MakeWord(plain), 16);
        pictures = new Reused<TextureRect>(MakePicture, 16);
        lines = new TipLines(WIDTH, text => WidthOf(text), BreaksOf);
        named = new TipLines(float.PositiveInfinity, text => WidthOf(text), BreaksOf);

        // This is wider than a row, so the code that breaks one is compiled now.
        AddInDoubt(phrases.AnotherMod);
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

    /// <summary>Takes it off the screen for good.</summary>
    public void Free()
    {
        root.QueueFree();
    }

    /// <summary>
    ///     Moves the game's own tips for <paramref name="owner"/> beside this one, when both are open and
    ///     one lies over the other.
    /// </summary>
    public void MakeRoom(Control owner)
    {
        const float SPACE = 5f;

        if (!root.Visible || !gameTips().TryGetValue(owner, out NHoverTipSet? tips))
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

        if (right <= 0f || x + right <= WIDTH)
            return rows;

        // The last effect goes down beside the figures, if it fits there.
        bool moves = widths.Count - rows[^1] > 1 && widths[^1] + GAP + right <= WIDTH;
        rows.Add(moves ? widths.Count - 1 : widths.Count);
        return rows;
    }

    /// <summary>
    ///     Sets out effects as above, and says whether what changes them has names too. It does when the
    ///     effects, which are then <paramref name="named"/> wide, take no more rows than without, when
    ///     they are <paramref name="plain"/> wide.
    /// </summary>
    public static (List<int> Rows, bool NamesAll) RowsOf(
        IReadOnlyList<float> plain,
        IReadOnlyList<float> named,
        float right
    )
    {
        List<int> rows = RowsOf(plain, right);
        List<int> all = RowsOf(named, right);
        return all.Count <= rows.Count && named.All(w => w <= WIDTH) ? (all, true) : (rows, false);
    }

    private void Fill(TipText text, Change change)
    {
        boldWords.Restart();
        words.Restart();
        pictures.Restart();
        float top = WriteToLive(text, WriteHeading(text, change));
        float end = WriteNotCounted(text, WriteNext(text, WriteMoments(text, top)), top);
        body.CustomMinimumSize = new Vector2(WIDTH, end);
        foreach (Control left in boldWords.Spare.Concat<Control>(words.Spare).Concat(pictures.Spare))
            left.Visible = false;

        root.ResetSize();
    }

    /// <summary>
    ///     Writes the HP before and after, such as 80 to 71, or to a skull with its odds and the HP of
    ///     every other way it can go. Returns where it ends.
    /// </summary>
    private float WriteHeading(TipText text, Change change)
    {
        lines.Clear();
        lines.Add(PictureOf(Art.HeartIcon, PICTURE, PAST_PICTURE));
        lines.Add(TextOf($"{text.Hp}", StsColors.cream, isBold: true));
        AddArrow();

        if (text.Worst > 0)
            lines.Add(TextOf($"{text.Worst}", Line.ColorOf(change), isBold: true));
        else
        {
            lines.Add(PictureOf(Art.SkullIcon, PICTURE, PICTURE * Art.SkullIcon.Shape));
            if (text.Odds is not null)
                lines.Add(TextOf(text.Odds, StsColors.red, 5f, true));
        }

        if (text.Others is var (least, most))
        {
            string others = least == most ? $"{most}" : $"{least}\u2013{most}";
            lines.Add(TextOf(phrases.Or, grey, ARROW_GAP) with { CanStart = true });
            lines.Add(PictureOf(Art.HeartIcon, PICTURE, PAST_PICTURE) with { Before = ARROW_GAP });
            lines.Add(TextOf(others, StsColors.cream, isBold: true));
        }

        if (text.NotCounted.Count > 0)
            lines.Add(TextOf("?", StsColors.gold, text.Worst > 0 ? 0f : 5f, true));

        lines.EndEffect();
        return WriteRows(0f, HEADING);
    }

    /// <summary>
    ///     Writes the Block that would save a player who dies, and the HP it leaves, such as +11 to 1.
    ///     Returns where it ends.
    /// </summary>
    private float WriteToLive(TipText text, float y)
    {
        if (text.ToLive is not var (block, hp))
            return y;

        lines.Clear();
        lines.Add(PictureOf(Art.ShieldIcon, SHIELD, PAST_SHIELD));
        lines.Add(TextOf(TipText.Signed(block), StsColors.cream, isBold: true));
        AddArrow();
        lines.Add(PictureOf(Art.HeartIcon, PICTURE, PAST_PICTURE));
        lines.Add(TextOf($"{hp}", StsColors.cream, isBold: true));

        if (text.NotCounted.Count > 0)
            lines.Add(TextOf("?", StsColors.gold, 0f, true));

        lines.EndEffect();
        return WriteRows(y, ROW);
    }

    private void AddArrow()
    {
        lines.Add(PictureOf(Art.ArrowIcon, 15f, 21f) with { Before = ARROW_GAP, CanStart = true });
    }

    /// <summary>
    ///     Writes every moment from <paramref name="top"/> down, and returns where they end. The block and
    ///     the HP after a moment are on the right of its last row, each in a column of its own.
    /// </summary>
    private float WriteMoments(TipText text, float top)
    {
        float hpColumn = text.Moments.Select(HpWidth).Prepend(0f).Max();
        float blockColumn = PAST_SHIELD + text.Moments.Select(m => WidthOf($"{m.Block}")).Prepend(0f).Max();
        float y = top;

        foreach (TipMoment moment in text.Moments)
        {
            if (moment.Name is not null)
                y = WriteName(moment.Name, y, top);

            // Words alone leave the figures of the moment before as they are.
            bool hasFigures = moment.Effects.Any(e => e[0].Color != TipColor.None);
            float right = !hasFigures ? 0f : hpColumn + (moment.Block > 0 ? blockColumn + COLUMN_GAP : 0f);

            lines.Clear();
            named.Clear();

            foreach (IReadOnlyList<TipPart> effect in moment.Effects)
            {
                AddEffect(lines, effect, false);
                AddEffect(named, effect, true);
            }

            (List<int> rows, bool namesAll) = RowsOf(lines.Widths, named.Widths, right);
            y = WriteRows(namesAll ? named : lines, rows, y, ROW);

            if (hasFigures)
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
            Draw(Art.SkullIcon, hpColumn, middle, HEART);
            if (moment.Missing > 0)
                Write(TipText.Signed(-moment.Missing), hpColumn + PAST_SKULL, middle, StsColors.cream);
        }

        if (moment.Block == 0)
            return;

        Draw(Art.ShieldIcon, blockColumn, middle, SHIELD);
        Write($"{moment.Block}", blockColumn + PAST_SHIELD, middle, StsColors.cream);
    }

    /// <summary>
    ///     Writes what comes in the next round, and returns where it ends.
    /// </summary>
    private float WriteNext(TipText text, float y)
    {
        if (text.Next is null)
            return y;

        lines.Clear();
        AddPart(lines, text.Next, true, ICON, 0f);
        lines.EndEffect();
        return WriteRows(y + NAME_GAP, ROW);
    }

    /// <summary>
    ///     Writes the name of each thing that the forecast leaves out, and returns where they end.
    /// </summary>
    private float WriteNotCounted(TipText text, float y, float top)
    {
        List<string?> titles = text.NotCounted.Select(Art.TitleOf).Distinct().ToList();

        if (titles.Exists(t => t is not null))
        {
            y = WriteName(phrases.NotCounted, y, top);
            lines.Clear();
            foreach (string name in titles.OfType<string>())
                AddInDoubt(name);

            y = WriteRows(y, ROW);
        }

        if (!titles.Contains(null))
            return y;

        lines.Clear();
        AddInDoubt(phrases.AnotherMod);
        return WriteRows(y + NAME_GAP, ROW);
    }

    /// <summary>
    ///     Writes the name of a moment, and returns where its rows start. <paramref name="top"/> is where
    ///     the heading ends, which has no gap under it.
    /// </summary>
    private float WriteName(string name, float y, float top)
    {
        if (y > top)
            y += NAME_GAP;

        lines.Clear();
        lines.Add(TextOf(name, grey) with { IsWords = true });
        lines.EndEffect();
        return WriteRows(y + 1f, NAME) - 1f;
    }

    /// <summary>
    ///     Adds <paramref name="name"/> in gold with a question mark.
    /// </summary>
    private void AddInDoubt(string name)
    {
        lines.Add(TextOf(name, StsColors.gold) with { IsWords = true });
        lines.Add(TextOf("?", StsColors.gold, 7f));
        lines.EndEffect();
    }

    /// <summary>
    ///     Adds one effect to <paramref name="to"/>. <paramref name="namesAll"/> gives a name to what
    ///     changes the effect too.
    /// </summary>
    private void AddEffect(TipLines to, IReadOnlyList<TipPart> effect, bool namesAll)
    {
        AddPart(to, effect[0], effect[0].Count > 0, ICON, 0f);
        for (int i = 1; i < effect.Count; i++)
            AddPart(to, effect[i], namesAll, SMALL_ICON, TIGHT);

        to.EndEffect();
    }

    /// <summary>
    ///     Adds one part of an effect: its picture, its name in gold when it is <paramref name="isNamed"/>
    ///     or has no picture, how many there are when it is more than one, and its figure.
    /// </summary>
    private void AddPart(TipLines to, TipPart part, bool isNamed, float height, float before)
    {
        const float PAST_ICON = 4f;
        const float PAST_NAME = 5f;
        const float PAST_LAST = 9f;

        (Term? cause, string figure, TipColor tone) = part;
        Icon? icon = cause is null ? null : Art.TipIconOf(cause.Value);

        if (cause is null)
            AddEmptyShield(to, before);
        else if (icon is not null)
        {
            height = Math.Min(height, WIDEST_ICON / icon.Value.Shape);
            float width = (height * icon.Value.Shape) + PAST_ICON;
            to.Add(PictureOf(icon.Value, height, width) with { Before = before, CanStart = true });
        }

        bool hasName = cause is not null && (isNamed || icon is null);

        if (hasName)
        {
            TipPiece name = TextOf(Art.NameOf(cause!.Value.Source), StsColors.gold) with { IsWords = true };
            to.Add(icon is null ? name with { Before = before, CanStart = true } : name);
            if (part.Count > 1)
                to.Add(TextOf($"x{part.Count}", StsColors.cream, PAST_NAME));
        }

        Color color = tone switch
        {
            TipColor.Loss => StsColors.red,
            TipColor.Gain => StsColors.green,
            TipColor.None => StsColors.cream,
            _ => StsColors.blue,
        };
        to.Add(TextOf(figure, color, hasName ? PAST_LAST : 0f) with { IsWords = tone == TipColor.None });
    }

    /// <summary>
    ///     Adds a dark shield inside the rim of a whole one, for block that goes.
    /// </summary>
    private static void AddEmptyShield(TipLines to, float before)
    {
        const float RIM = 3f;
        Icon dark = Art.ShieldIcon with { Tint = new Color(0.22f, 0.25f, 0.3f) };
        to.Add(PictureOf(Art.ShieldIcon, SHIELD, RIM) with { Before = before, CanStart = true });
        to.Add(PictureOf(dark, SHIELD - (2f * RIM), PAST_SHIELD - RIM));
    }

    private static TipPiece PictureOf(Icon icon, float height, float width)
    {
        return new TipPiece(width) { Picture = icon, Height = height };
    }

    private TipPiece TextOf(string text, Color color, float before = 0f, bool isBold = false)
    {
        return new TipPiece(WidthOf(text, isBold)) { Text = text, Color = color, Before = before, IsBold = isBold };
    }

    /// <summary>
    ///     Writes <see cref="lines"/> with no figures beside them, and returns where they end.
    /// </summary>
    private float WriteRows(float y, float height)
    {
        return WriteRows(lines, RowsOf(lines.Widths, 0f), y, height);
    }

    /// <summary>
    ///     Writes <paramref name="from"/> in rows from <paramref name="y"/> down, each of which starts
    ///     with the line that <paramref name="rows"/> gives. Returns where they end.
    /// </summary>
    private float WriteRows(TipLines from, List<int> rows, float y, float height)
    {
        for (int row = 0; row < rows.Count; row++)
        {
            float left = 0f;
            int next = row + 1 < rows.Count ? rows[row + 1] : from.Widths.Count;

            for (int i = rows[row]; i < next; i++)
            {
                WriteLine(from[i], left, y + (height / 2f));
                left += from.Widths[i] + GAP;
            }

            y += height;
        }

        return y;
    }

    private void WriteLine(ReadOnlySpan<TipPiece> line, float left, float middle)
    {
        float x = left - line[0].Before;

        foreach (TipPiece piece in line)
        {
            x += piece.Before;
            if (piece.Picture is
                { } icon)
                Draw(icon, x, middle, piece.Height);
            else
                Write(piece.Text, x, middle, piece.Color, piece.IsBold);

            x += piece.Width;
        }
    }

    /// <summary>
    ///     Draws <paramref name="icon"/> with its left edge at <paramref name="left"/>.
    /// </summary>
    private void Draw(Icon icon, float left, float middle, float height)
    {
        TextureRect node = pictures.Take();
        node.Visible = true;
        node.Position = Icon.PlaceOf(icon.DrawOn(node, height), left, middle);
    }

    /// <summary>
    ///     Writes <paramref name="text"/> from <paramref name="left"/>.
    /// </summary>
    private void Write(string text, float left, float middle, Color color, bool isBold = false)
    {
        MegaLabel label = (isBold ? boldWords : words).Take();
        label.Visible = true;
        label.Text = text;
        label.SelfModulate = color;
        label.Position = new Vector2(left, middle - (ROW / 2f));
    }

    /// <summary>
    ///     Returns where in <paramref name="text"/> each word after the first one starts. In a language
    ///     without spaces, that is wherever the engine can start a new line.
    /// </summary>
    private List<int> BreaksOf(string text)
    {
        if (breaks.TryGetValue(text, out List<int>? known))
            return known;

        narrow.Clear();
        narrow.AddString(text, plain, FONT);
        List<int> starts = [];
        int start = 0;
        int counted = 0;

        for (int line = 1; line < narrow.GetLineCount(); line++)
        {
            // The engine counts a character such as an emoji as 1, and a string has 2 for it.
            for (int first = narrow.GetLineRange(line).X; counted < first; counted++)
                start += char.IsSurrogatePair(text, start) ? 2 : 1;

            starts.Add(start);
        }

        breaks[text] = starts;
        return starts;
    }

    private float WidthOf(string text, bool isBold = false)
    {
        return (isBold ? bold : plain).GetStringSize(text, fontSize: FONT).X;
    }

    /// <summary>
    ///     Makes a label in <paramref name="font"/>. It is white and takes its colour from
    ///     <see cref="CanvasItem.SelfModulate"/>, because a new font colour sets the text out again.
    /// </summary>
    private MegaLabel MakeWord(Font font)
    {
        MegaLabel label = (MegaLabel)title.Duplicate();
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        label.Text = "";
        label.AddThemeColorOverride(ThemeConstants.Label.FontColor, Colors.White);
        label.AddThemeFontOverride(ThemeConstants.Label.Font, font);
        body.AddChild(label);
        label.Size = new Vector2(0f, ROW);
        return label;
    }

    private TextureRect MakePicture()
    {
        TextureRect picture = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        body.AddChild(picture);
        return picture;
    }
}

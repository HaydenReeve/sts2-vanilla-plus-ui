using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;

namespace VanillaPlusUI.Display;

/// <summary>
///     Which way a number moves for the player when they play the card they hover. More damage to an
///     enemy is better, and less to the player.
/// </summary>
internal enum Change
{
    /// <summary>It stays, or no card is hovered.</summary>
    None,

    /// <summary>It moves in the player's favour.</summary>
    Better,

    /// <summary>It moves against the player.</summary>
    Worse,
}

/// <summary>What a line says.</summary>
/// <param name="Terms">
///     What the change in HP is made of, each with what the hovered card does to it.
/// </param>
/// <param name="Loss">
///     The HP lost. It is below zero for a creature that ends with more. It is 0 when the line has
///     only its terms.
/// </param>
/// <param name="ResultChange">
///     What the hovered card does. This applies to the number that the line ends in.
/// </param>
/// <param name="InDoubt">Whether that number may be another.</param>
/// <param name="Heart">What the heart shows.</param>
internal sealed record LineText
    (IReadOnlyList<(Term Term, Change Change)> Terms, int Loss, Change ResultChange, bool InDoubt, HeartState Heart)
{
    /// <summary>
    ///     The block left once it has stopped every hit, which a shield then has in place of the heart, or
    ///     <see langword="null"/> when the line doesn't end in it.
    /// </summary>
    public int? BlockLeft { get; init; }

    /// <summary>
    ///     Whether the line ends in a number, and not in its terms.
    /// </summary>
    public bool HasResult => HasHeart || BlockLeft is not null;

    /// <summary>
    ///     Whether the line ends in the heart or the skull. The shield never shares their place.
    /// </summary>
    public bool HasHeart => Loss != 0 && BlockLeft is null;

    /// <summary>
    ///     The HP that chance is likely to take, as in <c>5–10</c>, which the heart then has in place of
    ///     <see cref="Loss"/>.
    /// </summary>
    public string? Range { get; init; }

    /// <summary>
    ///     Compares every term, so that a new forecast that says the same is no change.
    /// </summary>
    public bool Equals(LineText? other)
    {
        return other is not null
            && (Loss, BlockLeft, ResultChange, InDoubt, Heart, Range)
            == (other.Loss, other.BlockLeft, other.ResultChange, other.InDoubt, other.Heart, other.Range)
            && Terms.SequenceEqual(other.Terms);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return HashCode.Combine(Terms.Count, Loss, BlockLeft, ResultChange, InDoubt, Heart, Range);
    }
}

/// <summary>
///     The line beside a health bar. It shows each term as the game draws a power, then an equals
///     sign. After that comes the heart with the change in HP in it, the skull, or a shield with the
///     block left. The line keeps its nodes, and touches them only when what they show changes.
/// </summary>
internal sealed class Line
{
    private const float ICON = 36f;

    /// <summary>
    ///     How far below the middle of an icon the middle of its number is.
    /// </summary>
    private const float NUMBER_DOWN = 16f;

    /// <summary>
    ///     The outline of the number in the heart or the skull, which is thinner than a power's so that
    ///     more of the picture shows.
    /// </summary>
    private const float HEART_OUTLINE = 0.42f;

    /// <summary>
    ///     The size of two numbers in the heart, which are longer than one.
    /// </summary>
    private const int RANGE_FONT = 20;

    /// <summary>
    ///     The outline of the number in the shield, which is as wide as in the game's own.
    /// </summary>
    private const float SHIELD_OUTLINE = 14f / 24f;

    /// <summary>
    ///     How many terms a new line has the nodes for. It gets them with its bar, so that few cards need
    ///     more as they are hovered.
    /// </summary>
    private const int READY = 2;

    private static readonly Color stopped = new(1f, 1f, 1f, 0.4f);

    private readonly List<TermNodes> cells = new();
    private readonly MegaLabel equals;
    private readonly Heart heart;
    private readonly MegaLabel like;
    private readonly MegaLabel mark;
    private readonly MegaLabel result;
    private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private readonly TextureRect shield = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    private readonly LineSize size;
    private (bool HasShield, float Room) place;
    private Tween? popTween;
    private bool rowsFaded;
    private LineText? shown;

    private int ResultFont => shown?.Range is null ? size.ResultFont : RANGE_FONT;

    /// <summary>
    ///     The area that the line covers, from the bar's right end and its middle line. It is empty when
    ///     there is no line.
    /// </summary>
    public Rect2 Area { get; private set; }

    /// <summary>
    ///     Adds an empty line to <paramref name="bar"/>, in the font of <paramref name="like"/>.
    /// </summary>
    public Line(Control bar, MegaLabel like, LineSize size)
    {
        this.like = like;
        this.size = size;
        bar.AddChild(root);
        heart = new Heart(root);
        root.AddChild(shield);
        equals = Digits.Add(root, like, size.ResultFont);
        equals.Text = "=";
        result = Digits.Add(root, like, size.ResultFont, HEART_OUTLINE);
        mark = Digits.AddMark(root, like, size.ResultFont);
        AddCells(READY);
        CardPicture.Prepare();
    }

    /// <summary>
    ///     Returns the colour of a number that moves by <paramref name="change"/>.
    /// </summary>
    public static Color ColorOf(Change change)
    {
        return change switch
        {
            Change.Better => StsColors.green,
            Change.Worse => StsColors.red,
            _ => StsColors.cream,
        };
    }

    /// <summary>
    ///     Shows <paramref name="next"/> beside a bar whose end is at <paramref name="end"/>, or nothing
    ///     when it is <see langword="null"/>. <paramref name="room"/> is how far past the bar's end the
    ///     line can reach.
    /// </summary>
    public void Show(LineText? next, Vector2 end, bool hasShield, float room)
    {
        root.Position = end;
        if (next == shown && place == (hasShield, room))
            return;

        LineText? last = shown;
        shown = next;
        place = (hasShield, room);
        root.Visible = next is not null;

        if (next is null)
        {
            Area = default(Rect2);
            heart.Clear();
            return;
        }

        if (next != last)
            Fill(next);

        Arrange(next, hasShield, room);
        if (!next.HasHeart)
            heart.Clear();

        if (!next.HasResult || next == last)
            return;

        bool changes = !next.HasHeart || heart.Show(next.Heart);
        if (changes && (last?.Loss, last?.BlockLeft) != (next.Loss, next.BlockLeft))
        {
            Vector2 middle = new(
                Digits.WidthOf(result, result.Text, ResultFont) / 2f,
                Digits.MiddleOf(result, ResultFont)
            );
            popTween = Digits.Pop(result, ColorOf(next.ResultChange), middle);
        }
    }

    /// <summary>
    ///     Shows the icon of every term again, after <see cref="TakeIcon"/> hid some.
    /// </summary>
    public void ShowIcons()
    {
        foreach (TermNodes cell in cells)
            cell.ShowIcon();
    }

    /// <summary>
    ///     Keeps every icon of the line clear while the game fades its own power icons, as it does when it
    ///     shows a creature's name.
    /// </summary>
    public void FadeRows(bool faded)
    {
        rowsFaded = faded;
        foreach (TermNodes cell in cells)
            cell.CoverIcon(faded);
    }

    /// <summary>
    ///     Hides the icon of the term for <paramref name="source"/>, so that the game's own can lie there.
    ///     Returns its place from the corner of the bar, or <see langword="null"/> when the line shows no
    ///     icon for it.
    /// </summary>
    public Rect2? TakeIcon(string source)
    {
        int index = shown?.Terms.ToList().FindIndex(t => t.Term.Source == source) ?? -1;
        if (index < 0 || !cells[index].Icon.Visible)
            return null;

        cells[index].GiveIcon(rowsFaded);
        return new Rect2(root.Position + cells[index].Icon.Position, cells[index].Icon.Size);
    }

    private void AddCells(int count)
    {
        while (cells.Count < count)
            cells.Add(new TermNodes(root, like, size));
    }

    private void Fill(LineText text)
    {
        AddCells(text.Terms.Count);

        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].Root.Visible = i < text.Terms.Count;
            if (cells[i].Root.Visible)
                cells[i].Show(text.Terms[i].Term, ColorOf(text.Terms[i].Change));
        }

        popTween?.Kill();
        bool isBlock = text.BlockLeft is not null;
        result.Scale = Vector2.One;
        result.Visible = text.HasResult;
        shield.Visible = isBlock;
        equals.Visible = HasEquals(text);
        result.Text = text.Range ?? (isBlock ? $"{text.BlockLeft}" : TipText.Signed(-text.Loss));
        Digits.SetSize(result, ResultFont, isBlock ? SHIELD_OUTLINE : HEART_OUTLINE);
        Digits.SetColor(result, ColorOf(text.ResultChange));
        if (isBlock)
            result.AddThemeColorOverride(ThemeConstants.Label.FontOutlineColor, Art.DarkBlue);
        result.AddThemeColorOverride(
            ThemeConstants.Label.FontShadowColor,
            isBlock ? new Color(0f, 0f, 0f, 0.25f) : Colors.Transparent
        );
        mark.Visible = text.InDoubt;
    }

    /// <summary>
    ///     Whether there is a sum to write. A range with no terms before it stands alone.
    /// </summary>
    private static bool HasEquals(LineText text)
    {
        return text.HasResult && (text.Range is null || text.Terms.Count > 0);
    }

    private void Arrange(LineText text, bool hasShield, float room)
    {
        int font = size.ResultFont;
        LineLayout layout = LineLayout.Of(
            cells.Take(text.Terms.Count).Select(c => c.Width).ToList(),
            new ResultWidth(
                Digits.WidthOf(result, result.Text, ResultFont),
                text.InDoubt ? Digits.WidthOf(mark, "?", font) : 0f,
                !text.HasResult || HasEquals(text),
                text.BlockLeft is null ? LineLayout.HEART_SHAPE : Art.ShieldIcon.Shape
            ),
            hasShield,
            room,
            size
        );

        for (int i = 0; i < layout.Terms.Count; i++)
            cells[i].Place(layout.Terms[i], -layout.TermsUp);

        Digits.Place(equals, layout.EqualsSign, -layout.ResultUp, font);
        Digits.Place(result, layout.Number, -layout.ResultUp, ResultFont);
        Digits.Place(mark, text.HasResult ? layout.Mark : layout.EqualsSign, -layout.ResultUp, font);
        heart.Place(layout);
        Rect2 drawn = Art.ShieldIcon.DrawOn(shield, layout.SlotHeight);
        shield.Position = Icon.PlaceOf(drawn, layout.Slot, -layout.ResultUp);

        float half = (ICON * size.Scale) / 2f;
        float low = (NUMBER_DOWN * size.Scale) + (size.TermFont / 2f);
        float end = text.HasResult
            ? Math.Max(layout.TermsEnd, layout.Slot + layout.SlotWidth)
            : Math.Max(layout.TermsEnd, layout.EqualsSign);
        if (text.InDoubt)
            end = Math.Max(end, mark.Position.X + Digits.WidthOf(mark, "?", font));

        float left = Math.Min(0f, layout.Terms.Count > 0 ? layout.Terms[0].Icon : layout.EqualsSign);
        float top = -layout.TermsUp - half;
        float bottom = Math.Max(half - layout.ResultUp, low - layout.TermsUp);
        Area = new Rect2(left, top, end - left, bottom - top);
    }

    /// <summary>The nodes of one term.</summary>
    private sealed class TermNodes
    {
        private readonly MegaLabel like;
        private readonly MegaLabel number;
        private readonly LineSize size;

        private Tween? fade;
        private Rect2 ink;
        private bool isGiven;
        private MegaLabel? mark;
        private (Term, Color)? shown;

        /// <summary>The term's icon.</summary>
        public TextureRect Icon { get; } = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        /// <summary>What holds every node of the term.</summary>
        public Control Root { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

        /// <summary>
        ///     How wide the parts are with what they show now.
        /// </summary>
        public TermWidth Width { get; private set; }

        /// <summary>
        ///     Adds the nodes to <paramref name="parent"/>, in the font of <paramref name="like"/>.
        /// </summary>
        public TermNodes(Node parent, MegaLabel like, LineSize size)
        {
            this.like = like;
            this.size = size;
            parent.AddChild(Root);
            Root.AddChild(Icon);
            number = Digits.Add(Root, like, size.TermFont);
        }

        /// <summary>
        ///     Shows <paramref name="term"/>, with its number in <paramref name="color"/>.
        /// </summary>
        public void Show(Term term, Color color)
        {
            if (shown == (term, color))
                return;

            shown = (term, color);
            Icon? art = Art.IconOf(term);
            Icon.Visible = art is not null;
            ink = default(Rect2);

            if (art is
                { } drawing)
                ink = drawing.DrawOn(Icon, ICON * size.Scale);

            number.Text = term.DeathOdds ?? TipText.Signed(term.Amount);
            Digits.SetColor(number, color);
            // Few terms are ever in doubt.
            if (term.InDoubt)
                mark ??= Digits.AddMark(Root, like, size.TermFont);
            if (mark is not null)
                mark.Visible = term.InDoubt;

            Root.Modulate = term.Stopped ? stopped : Colors.White;
            Width = new TermWidth(
                ink.Size.X,
                Digits.WidthOf(number, number.Text, size.TermFont),
                term.InDoubt ? Digits.WidthOf(mark!, "?", size.TermFont) : 0f
            );
        }

        /// <summary>Shows the term's own icon.</summary>
        public void ShowIcon()
        {
            isGiven = false;
            CoverIcon(true);
        }

        /// <summary>
        ///     Leaves the icon's place to the game's own, and covers that one while it is faded.
        /// </summary>
        public void GiveIcon(bool covered)
        {
            isGiven = true;
            fade?.Kill();
            Icon.SelfModulate = covered ? Colors.White : Colors.Transparent;
        }

        /// <summary>
        ///     Shows the term's icon over the game's, or lets the game's come through as it comes back.
        /// </summary>
        public void CoverIcon(bool covered)
        {
            // The game's rows take as long to come back.
            const double BACK = 0.2;

            fade?.Kill();
            if (covered)
                Icon.SelfModulate = Colors.White;

            if (covered || !isGiven)
                return;

            fade = Icon.CreateTween();
            fade.TweenProperty(Icon, "self_modulate", Colors.Transparent, BACK);
        }

        /// <summary>
        ///     Puts the parts at <paramref name="place"/>, with the middle of the icon at
        ///     <paramref name="middle"/>.
        /// </summary>
        public void Place(TermPlace place, float middle)
        {
            Icon.Position = Display.Icon.PlaceOf(ink, place.Icon, middle);
            float low = middle + (NUMBER_DOWN * size.Scale);
            Digits.Place(number, place.Number, low, size.TermFont);
            if (mark is not null)
                Digits.Place(mark, place.Mark, low, size.TermFont);
        }
    }
}

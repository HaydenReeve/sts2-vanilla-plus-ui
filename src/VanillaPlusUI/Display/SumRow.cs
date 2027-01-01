using System;
using System.Collections.Generic;

using Godot;

using MegaCrit.Sts2.addons.mega_text;

namespace VanillaPlusUI.Display;

/// <summary>
///     Writes what a round does to a creature in a row: for each cause its icon, with its number small
///     in the lower right corner. It keeps its nodes, and a cause that stays the same is left alone.
/// </summary>
internal sealed class SumRow
{
    /// <summary>
    ///     How many causes a new row has the nodes for. It gets them with its bar, so that few cards need
    ///     more as they are hovered.
    /// </summary>
    private const int READY = 2;

    /// <summary>
    ///     How far one cause is from the next, and the last one from the equals sign.
    /// </summary>
    private const float GAP = 8f;

    private readonly List<Cell> cells = new();
    private readonly MegaLabel like;
    private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly LineSize size;
    private bool rowsFaded;

    /// <summary>
    ///     Adds an empty row to <paramref name="parent"/>, in the font of <paramref name="like"/>.
    /// </summary>
    public SumRow(Control parent, MegaLabel like, LineSize size)
    {
        this.like = like;
        this.size = size;
        parent.AddChild(root);
        AddCells(READY);
        CardPicture.Prepare();
    }

    /// <summary>
    ///     Writes <paramref name="terms"/>, and returns how far they reach, with the gap after them.
    /// </summary>
    public float Write(IReadOnlyList<(Term Term, Change Change)> terms)
    {
        float x = 0f;
        AddCells(terms.Count);

        for (int i = 0; i < cells.Count; i++)
        {
            if (i < terms.Count)
                x += cells[i].Show(terms[i].Term, Line.ColorOf(terms[i].Change), x) + (GAP * size.Scale);
            else
                cells[i].Hide();
        }

        return x;
    }

    /// <summary>
    ///     Starts the row at <paramref name="left"/>, with its middle at <paramref name="middle"/>.
    /// </summary>
    public void Place(float left, float middle)
    {
        root.Position = new Vector2(left, middle);
    }

    /// <inheritdoc cref="Line.ShowIcons"/>
    public void ShowIcons()
    {
        foreach (Cell cell in cells)
            cell.ShowIcon();
    }

    /// <inheritdoc cref="Line.FadeRows"/>
    public void FadeRows(bool faded)
    {
        rowsFaded = faded;
        foreach (Cell cell in cells)
            cell.CoverIcon(faded);
    }

    /// <summary>
    ///     Hides the icon of the cause at <paramref name="index"/>, so that the game's own can lie there.
    ///     Returns its place from the start of the line, or <see langword="null"/> when it has no icon.
    /// </summary>
    public Rect2? TakeIcon(int index)
    {
        return cells[index].GiveIcon(rowsFaded) is
            { } place
            ? new Rect2(root.Position + place.Position, place.Size)
            : null;
    }

    private void AddCells(int count)
    {
        while (cells.Count < count)
            cells.Add(new Cell(root, like, size));
    }

    /// <summary>The nodes of one cause.</summary>
    private sealed class Cell
    {
        private const float ICON = 36f;
        private const float PAST_NUMBER = 1f;

        private static readonly Color stopped = new(1f, 1f, 1f, 0.4f);

        private readonly TextureRect icon = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        private readonly MegaLabel like;
        private readonly MegaLabel number;
        private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        private readonly LineSize size;
        private Tween? fade;
        private bool isGiven;
        private MegaLabel? mark;
        private (Term, Color)? shown;
        private float width;

        /// <summary>
        ///     Adds the nodes to <paramref name="parent"/>, in the font of <paramref name="like"/>.
        /// </summary>
        public Cell(Node parent, MegaLabel like, LineSize size)
        {
            this.like = like;
            this.size = size;
            parent.AddChild(root);
            root.AddChild(icon);
            number = Digits.Add(root, like, size.CauseFont);
        }

        /// <summary>Hides the cell until it is used again.</summary>
        public void Hide()
        {
            root.Visible = false;
        }

        /// <summary>
        ///     Shows <paramref name="term"/> at <paramref name="left"/>, with its number in
        ///     <paramref name="color"/>. Returns how wide it is.
        /// </summary>
        public float Show(Term term, Color color, float left)
        {
            root.Visible = true;
            root.Position = new Vector2(left, 0f);
            if (shown == (term, color))
                return width;

            shown = (term, color);
            root.Modulate = term.Stopped ? stopped : Colors.White;
            float iconWidth = DrawIcon(term);
            number.Text = TipText.Signed(term.Amount);
            Digits.SetColor(number, color);
            float numberWidth = Digits.WidthOf(number, number.Text, size.CauseFont);
            float start = LineLayout.NumberFrom(iconWidth, numberWidth, size.Scale);
            Digits.Place(number, start, LineLayout.NUMBER_DOWN * size.Scale, size.CauseFont);
            width = Mark(term.InDoubt, Math.Max(iconWidth, start + numberWidth));
            return width;
        }

        /// <summary>Shows the cause's own icon.</summary>
        public void ShowIcon()
        {
            isGiven = false;
            CoverIcon(true);
        }

        /// <summary>
        ///     Leaves the icon's place to the game's own, and covers that one while it is faded. Returns the
        ///     place, or <see langword="null"/> when the cause has no icon.
        /// </summary>
        public Rect2? GiveIcon(bool covered)
        {
            if (!icon.Visible)
                return null;

            isGiven = true;
            fade?.Kill();
            icon.SelfModulate = covered ? Colors.White : Colors.Transparent;
            return new Rect2(root.Position + icon.Position, icon.Size);
        }

        /// <summary>
        ///     Shows the cause's icon over the game's, or lets the game's come through as it comes back.
        /// </summary>
        public void CoverIcon(bool covered)
        {
            // The game's rows take as long to come back.
            const double BACK = 0.2;

            fade?.Kill();
            if (covered)
                icon.SelfModulate = Colors.White;

            if (covered || !isGiven)
                return;

            fade = icon.CreateTween();
            _ = fade.TweenProperty(icon, "self_modulate", Colors.Transparent, BACK);
        }

        /// <summary>
        ///     Draws the icon of <paramref name="term"/>. Returns how wide it is.
        /// </summary>
        private float DrawIcon(Term term)
        {
            Icon? art = Art.IconOf(term);
            icon.Visible = art is not null;
            if (art is not
                { } drawing)
                return 0f;

            Rect2 ink = drawing.DrawOn(icon, ICON * size.Scale);
            icon.Position = Icon.PlaceOf(ink, 0f, 0f);
            return ink.Size.X;
        }

        /// <summary>
        ///     Puts a question mark after the number that ends at <paramref name="end"/>, if it is
        ///     <paramref name="inDoubt"/>. Returns where the cell ends. Few causes ever need the mark, so it
        ///     is made for the first one.
        /// </summary>
        private float Mark(bool inDoubt, float end)
        {
            if (inDoubt)
                mark ??= Digits.AddMark(root, like, size.CauseFont);
            if (mark is not null)
                mark.Visible = inDoubt;
            if (!inDoubt)
                return end;

            float left = end + (PAST_NUMBER * size.Scale);
            Digits.Place(mark!, left, LineLayout.NUMBER_DOWN * size.Scale, size.CauseFont);
            return left + Digits.WidthOf(mark!, "?", size.CauseFont);
        }
    }
}

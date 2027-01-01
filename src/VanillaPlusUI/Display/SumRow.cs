using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.addons.mega_text;

namespace VanillaPlusUI.Display;

/// <summary>
///     Writes what a round does to a creature: for each cause or total its icon, with its number small
///     in the lower right corner. It keeps its nodes, and one that stays the same is left alone.
/// </summary>
internal sealed class SumRow
{
    /// <summary>
    ///     How many causes a new row has the nodes for. It gets them with its bar, so that few cards need
    ///     more as they are hovered.
    /// </summary>
    private const int READY = 2;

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
    ///     Returns how wide <see cref="Write"/> makes each of <paramref name="terms"/>, without a change
    ///     to any node.
    /// </summary>
    public IReadOnlyList<float> WidthsOf(IReadOnlyList<(Term Term, Change Change)> terms)
    {
        return terms.Select(t => Parts.Of(t.Term, like, size).End).ToList();
    }

    /// <summary>
    ///     Writes each of <paramref name="terms"/> at its place in <paramref name="places"/>.
    /// </summary>
    public void Write(IReadOnlyList<(Term Term, Change Change)> terms, IReadOnlyList<Vector2> places)
    {
        AddCells(terms.Count);

        for (int i = 0; i < cells.Count; i++)
        {
            if (i < terms.Count)
                cells[i].Show(terms[i].Term, Line.ColorOf(terms[i].Change), places[i]);
            else
                cells[i].Hide();
        }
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
    ///     Returns its place from the bar's right end, or <see langword="null"/> when it has no icon.
    /// </summary>
    public Rect2? TakeIcon(int index)
    {
        return cells[index].GiveIcon(rowsFaded);
    }

    private void AddCells(int count)
    {
        while (cells.Count < count)
            cells.Add(new Cell(root, like, size));
    }

    /// <summary>
    ///     Where the parts of one cause are, from the left edge of its icon.
    /// </summary>
    /// <param name="Number">Where its number starts.</param>
    /// <param name="Mark">Where its question mark starts.</param>
    /// <param name="End">Where the last of them ends.</param>
    private readonly record struct Parts(float Number, float Mark, float End)
    {
        private const float PAST_NUMBER = 1f;

        /// <summary>
        ///     Measures <paramref name="term"/> in the font of <paramref name="like"/>.
        /// </summary>
        public static Parts Of(Term term, MegaLabel like, LineSize size)
        {
            float icon = (Art.IconOf(term)?.Shape ?? 0f) * LineLayout.ICON * size.Scale;
            float number = Digits.WidthOf(like, TipText.Signed(term.Amount), size.CauseFont);
            float start = LineLayout.NumberFrom(icon, number, size.Scale);
            float end = Math.Max(icon, start + number);
            float mark = end + (PAST_NUMBER * size.Scale);
            return new Parts(start, mark, term.InDoubt ? mark + Digits.WidthOf(like, "?", size.CauseFont) : end);
        }
    }

    /// <summary>The nodes of one cause.</summary>
    private sealed class Cell
    {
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
        ///     Shows <paramref name="term"/> at <paramref name="place"/>, with its number in
        ///     <paramref name="color"/>. Few causes ever need the question mark, so it is made for the first
        ///     one.
        /// </summary>
        public void Show(Term term, Color color, Vector2 place)
        {
            root.Visible = true;
            root.Position = place;
            if (shown == (term, color))
                return;

            shown = (term, color);
            root.Modulate = term.Stopped ? stopped : Colors.White;
            DrawIcon(term);
            Parts parts = Parts.Of(term, like, size);
            float low = LineLayout.NUMBER_DOWN * size.Scale;
            number.Text = TipText.Signed(term.Amount);
            Digits.SetColor(number, color);
            Digits.Place(number, parts.Number, low, size.CauseFont);

            if (term.InDoubt)
                mark ??= Digits.AddMark(root, like, size.CauseFont);
            if (mark is null)
                return;

            mark.Visible = term.InDoubt;
            Digits.Place(mark, parts.Mark, low, size.CauseFont);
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
        ///     Draws the icon of <paramref name="term"/>, if it has one.
        /// </summary>
        private void DrawIcon(Term term)
        {
            Icon? art = Art.IconOf(term);
            icon.Visible = art is not null;
            if (art is
                { } drawing)
                icon.Position = Icon.PlaceOf(drawing.DrawOn(icon, LineLayout.ICON * size.Scale), 0f, 0f);
        }
    }
}

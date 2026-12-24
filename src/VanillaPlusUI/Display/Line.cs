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
    None,
    Better,
    Worse,
}

/// <summary>What a line says.</summary>
/// <param name="Terms">
///     What the loss is made of, each with what the hovered card does to it.
/// </param>
/// <param name="Loss">
///     The HP lost, or 0 when the line has only its terms and no result.
/// </param>
/// <param name="LossChange">What the hovered card does to it.</param>
/// <param name="InDoubt">Whether the loss may be another.</param>
/// <param name="Heart">What the heart shows.</param>
internal sealed record LineText
    (IReadOnlyList<(Term Term, Change Change)> Terms, int Loss, Change LossChange, bool InDoubt, HeartState Heart)
{
    /// <summary>
    ///     Compares every term, so that a new forecast that says the same is no change.
    /// </summary>
    public bool Equals(LineText? other)
    {
        return other is not null
            && (Loss, LossChange, InDoubt, Heart) == (other.Loss, other.LossChange, other.InDoubt, other.Heart)
            && Terms.SequenceEqual(other.Terms);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Terms.Count, Loss, LossChange, InDoubt, Heart);
    }
}

/// <summary>
///     The line beside a health bar: each term as the game draws a power, an equals sign, and the
///     heart with the loss in it, or the skull. It keeps its nodes, and touches them only when what
///     they show changes.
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

    private static readonly Color stopped = new(1f, 1f, 1f, 0.4f);

    private readonly List<TermNodes> cells = new();
    private readonly MegaLabel equals;
    private readonly Heart heart;
    private readonly MegaLabel like;
    private readonly MegaLabel loss;
    private readonly MegaLabel mark;
    private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private readonly LineSize size;
    private (bool HasShield, float Room) place;
    private Tween? popTween;
    private LineText? shown;

    /// <summary>
    ///     Adds an empty line to <paramref name="bar"/>, in the font of <paramref name="like"/>.
    /// </summary>
    public Line(Control bar, MegaLabel like, LineSize size)
    {
        this.like = like;
        this.size = size;
        bar.AddChild(root);
        heart = new Heart(root);
        equals = Digits.Add(root, like, size.ResultFont);
        equals.Text = "=";
        loss = Digits.Add(root, like, size.ResultFont, HEART_OUTLINE);
        loss.AddThemeColorOverride(ThemeConstants.Label.FontShadowColor, Colors.Transparent);
        mark = Digits.AddMark(root, like, size.ResultFont);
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
            heart.Clear();
            return;
        }

        if (next != last)
            Fill(next);

        Arrange(next, hasShield, room);
        if (next.Loss == 0)
            heart.Clear();

        if (next.Loss == 0 || next == last)
            return;

        if (heart.Show(next.Heart) && last?.Loss != next.Loss)
        {
            Vector2 middle = new(
                Digits.WidthOf(loss, loss.Text, size.ResultFont) / 2f,
                Digits.MiddleOf(loss, size.ResultFont)
            );
            popTween = Digits.Pop(loss, ColorOf(next.LossChange), middle);
        }
    }

    /// <summary>
    ///     Shows the icon of every term again, after <see cref="TakeIcon"/> hid some.
    /// </summary>
    public void ShowIcons()
    {
        foreach (TermNodes cell in cells)
            cell.HasIcon = true;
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

        cells[index].HasIcon = false;
        return new Rect2(root.Position + cells[index].Icon.Position, cells[index].Icon.Size);
    }

    private static string Signed(int amount)
    {
        return amount < 0 ? $"\u2212{-amount}" : $"+{amount}";
    }

    private static Color ColorOf(Change change)
    {
        return change switch
        {
            Change.Better => StsColors.green,
            Change.Worse => StsColors.red,
            _ => StsColors.cream,
        };
    }

    private void Fill(LineText text)
    {
        while (cells.Count < text.Terms.Count)
            cells.Add(new TermNodes(root, like, size));

        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].Root.Visible = i < text.Terms.Count;
            if (cells[i].Root.Visible)
                cells[i].Show(text.Terms[i].Term, ColorOf(text.Terms[i].Change));
        }

        popTween?.Kill();
        loss.Scale = Vector2.One;
        equals.Visible = loss.Visible = text.Loss > 0;
        loss.Text = Signed(-text.Loss);
        Digits.SetColor(loss, ColorOf(text.LossChange));
        mark.Visible = text.InDoubt;
    }

    private void Arrange(LineText text, bool hasShield, float room)
    {
        int font = size.ResultFont;
        LineLayout layout = LineLayout.Of(
            cells.Take(text.Terms.Count).Select(c => c.Width).ToList(),
            new ResultWidth(Digits.WidthOf(loss, loss.Text, font), text.InDoubt ? Digits.WidthOf(mark, "?", font) : 0f),
            hasShield,
            room,
            size
        );

        for (int i = 0; i < layout.Terms.Count; i++)
            cells[i].Place(layout.Terms[i], -layout.TermsUp);

        Digits.Place(equals, layout.EqualsSign, 0f, font);
        Digits.Place(loss, layout.Number, 0f, font);
        Digits.Place(mark, text.Loss > 0 ? layout.Mark : layout.EqualsSign, 0f, font);
        heart.Place(layout);
    }

    /// <summary>The nodes of one term.</summary>
    private sealed class TermNodes
    {
        private readonly MegaLabel mark;
        private readonly MegaLabel number;
        private readonly LineSize size;

        private Rect2 ink;

        /// <summary>
        ///     Whether the term's own icon is on show, and not the game's in its place.
        /// </summary>
        public bool HasIcon
        {
            set => Icon.SelfModulate = value ? Colors.White : Colors.Transparent;
        }

        public TextureRect Icon { get; } = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        public Control Root { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

        public TermWidth Width { get; private set; }

        public TermNodes(Node parent, MegaLabel like, LineSize size)
        {
            this.size = size;
            parent.AddChild(Root);
            Root.AddChild(Icon);
            number = Digits.Add(Root, like, size.TermFont);
            mark = Digits.AddMark(Root, like, size.TermFont);
        }

        public void Show(Term term, Color color)
        {
            Icon? art = Art.IconOf(term);
            Icon.Visible = art is not null;
            ink = default(Rect2);

            if (art is
                { } drawing)
            {
                Vector2 full = drawing.SizeFor(ICON * size.Scale);
                Icon.Texture = drawing.Texture;
                Icon.FlipH = drawing.Mirrored;
                Icon.Size = full;
                ink = new Rect2(drawing.Ink.Position * full, drawing.Ink.Size * full);
                if (drawing.Mirrored)
                    ink.Position = ink.Position with { X = full.X - ink.End.X };
            }

            number.Text = Signed(term.Amount);
            Digits.SetColor(number, color);
            mark.Visible = term.InDoubt;
            Root.Modulate = term.Stopped ? stopped : Colors.White;
            Width = new TermWidth(
                ink.Size.X,
                Digits.WidthOf(number, number.Text, size.TermFont),
                term.InDoubt ? Digits.WidthOf(mark, "?", size.TermFont) : 0f
            );
        }

        public void Place(TermPlace place, float middle)
        {
            Icon.Position = new Vector2(place.Icon, middle) - ink.Position - new Vector2(0f, ink.Size.Y / 2f);
            float low = middle + (NUMBER_DOWN * size.Scale);
            Digits.Place(number, place.Number, low, size.TermFont);
            Digits.Place(mark, place.Mark, low, size.TermFont);
        }
    }
}

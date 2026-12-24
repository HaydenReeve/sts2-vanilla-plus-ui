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
/// <param name="Loss">The HP lost.</param>
/// <param name="LossChange">What the hovered card does to it.</param>
/// <param name="InDoubt">Whether the loss may be another.</param>
/// <param name="Heart">What the heart shows.</param>
internal sealed record LineText
    (IReadOnlyList<(Term Term, Change Change)> Terms, int Loss, Change LossChange, bool InDoubt, HeartState Heart)
{
    /// <summary>
    ///     Nothing the forecast knows of costs HP, but it can't tell what one of the creature's effects
    ///     does.
    /// </summary>
    public static readonly LineText Unknown = new([], 0, Change.None, true, default(HeartState));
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
    ///     The outline of the number in the heart, which is thinner than a power's so that more of the
    ///     heart shows.
    /// </summary>
    private const float HEART_OUTLINE = 0.42f;

    private const float POWER_OUTLINE = 10f / 18f;

    private static readonly Color stopped = new(1f, 1f, 1f, 0.4f);

    private readonly List<TermNodes> cells = new();
    private readonly MegaLabel equals;
    private readonly Heart heart;
    private readonly MegaLabel like;
    private readonly MegaLabel loss;
    private readonly MegaLabel mark;
    private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private readonly LineSize size;
    private readonly List<Tween?> tweens = new();
    private (bool HasShield, float Room) place;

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
        loss = Digits.Add(root, like, size.ResultFont);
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
        if (ReferenceEquals(next, shown) && place == (hasShield, room))
            return;

        LineText? last = shown;
        shown = next;
        place = (hasShield, room);
        root.Visible = next is not null;
        StopMotion();

        if (next is null)
        {
            heart.Clear();
            return;
        }

        if (!ReferenceEquals(next, last))
            Fill(next);

        if (next.Loss == 0)
        {
            // Only the question mark is left, where the first term would be.
            heart.Clear();
            Digits.Place(mark, hasShield ? size.PastShield : size.PastBar, 0f, size.ResultFont);
            return;
        }

        LineLayout layout = Arrange(next, hasShield, room);
        if (ReferenceEquals(next, last))
            return;

        bool changes = heart.Show(next.Heart);
        if (changes)
            Slide(layout, last?.Heart.Dead > 0.5f, next.Heart.Dead > 0.5f);

        if (changes && last?.Loss != next.Loss)
        {
            Vector2 middle = new(
                Digits.WidthOf(loss, loss.Text, size.ResultFont) / 2f,
                Digits.MiddleOf(loss, size.ResultFont)
            );
            tweens.Add(Digits.Pop(loss, ColorOf(next.Heart.Dead > 0f ? Change.None : next.LossChange), middle));
        }
    }

    /// <summary>
    ///     Ends every movement at once, where it was going.
    /// </summary>
    public void StopMotion()
    {
        foreach (Tween? tween in tweens)
            tween?.Kill();

        tweens.Clear();
        loss.Scale = Vector2.One;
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

        equals.Visible = loss.Visible = text.Loss > 0;
        bool dies = text.Heart.Dead > 0f;
        loss.Text = Signed(-text.Loss);
        // Green on a skull reads as good news.
        Digits.SetColor(loss, ColorOf(dies ? Change.None : text.LossChange));
        Digits.SetOutline(loss, size.ResultFont, dies ? POWER_OUTLINE : HEART_OUTLINE);
        loss.AddThemeColorOverride(ThemeConstants.Label.FontShadowColor, new Color(0f, 0f, 0f, dies ? 0.188f : 0f));
        mark.Visible = text.InDoubt;
    }

    private LineLayout Arrange(LineText text, bool hasShield, float room)
    {
        int font = size.ResultFont;
        LineLayout layout = LineLayout.Of(
            cells.Take(text.Terms.Count).Select(c => c.Width).ToList(),
            new ResultWidth(
                Digits.WidthOf(loss, loss.Text, font),
                text.InDoubt ? Digits.WidthOf(mark, "?", font) : 0f,
                text.Heart.Dead > 0f
            ),
            hasShield,
            room,
            size
        );

        for (int i = 0; i < layout.Terms.Count; i++)
            cells[i].Place(layout.Terms[i], -layout.TermsUp);

        float down = (layout.Skull?.NumberDown ?? 0f) * layout.SlotScale;
        Digits.Place(equals, layout.EqualsSign, 0f, font);
        Digits.Place(loss, layout.Number, down, font);
        Digits.Place(mark, layout.Mark, down, font);
        heart.Place(layout);
        return layout;
    }

    /// <summary>
    ///     Moves the number from the heart to its place by the skull, or back. The number is already where
    ///     it ends up.
    /// </summary>
    private void Slide(LineLayout layout, bool died, bool dies)
    {
        if (died == dies || !Motion.Plays || !root.IsVisibleInTree())
            return;

        float width = Digits.WidthOf(loss, loss.Text, size.ResultFont);
        float inHeart = layout.Slot + ((layout.SlotWidth - width) / 2f);
        float bySkull = layout.Slot + Skull.Beside.NumberLeft(layout.SlotWidth, width, layout.SlotScale);
        Vector2 back = new((dies ? inHeart : bySkull) - layout.Number, 0f);
        if (dies)
            back.Y = -layout.Skull!.NumberDown * layout.SlotScale;

        (double from, double to) = dies ? Skull.Out : Skull.Back;

        foreach (Label label in (Label[])[loss, mark])
        {
            Vector2 rest = label.Position;
            label.Position = rest + back;
            Tween tween = label.CreateTween();
            tween
                .TweenProperty(label, "position", rest, to - from)
                .SetDelay(from)
                .SetTrans(Tween.TransitionType.Sine)
                .SetEase(Tween.EaseType.InOut);
            tweens.Add(tween);
        }
    }

    /// <summary>The nodes of one term.</summary>
    private sealed class TermNodes
    {
        private readonly TextureRect icon = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        private readonly MegaLabel mark;
        private readonly MegaLabel number;
        private readonly LineSize size;

        private Rect2 ink;

        public Control Root { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

        public TermWidth Width { get; private set; }

        public TermNodes(Node parent, MegaLabel like, LineSize size)
        {
            this.size = size;
            parent.AddChild(Root);
            Root.AddChild(icon);
            number = Digits.Add(Root, like, size.TermFont);
            mark = Digits.AddMark(Root, like, size.TermFont);
        }

        public void Show(Term term, Color color)
        {
            Icon? art = Art.IconOf(term);
            icon.Visible = art is not null;
            ink = default(Rect2);

            if (art is
                { } drawing)
            {
                Vector2 full = drawing.SizeFor(ICON * size.Scale);
                icon.Texture = drawing.Texture;
                icon.FlipH = drawing.Mirrored;
                icon.Size = full;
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
            icon.Position = new Vector2(place.Icon, middle) - ink.Position - new Vector2(0f, ink.Size.Y / 2f);
            float low = middle + (NUMBER_DOWN * size.Scale);
            Digits.Place(number, place.Number, low, size.TermFont);
            Digits.Place(mark, place.Mark, low, size.TermFont);
        }
    }
}

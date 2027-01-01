using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;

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
///     What comes before the equals sign, each with what the hovered card does to it.
/// </param>
/// <param name="Loss">
///     The HP lost. It is below zero for a creature that ends with more.
/// </param>
/// <param name="BlockLeft">
///     The block left as the next turn starts, or <see langword="null"/> when the line doesn't say.
/// </param>
/// <param name="InDoubt">Whether a number may be another.</param>
/// <param name="Heart">What the heart shows.</param>
internal sealed record LineText
    (IReadOnlyList<(Term Term, Change Change)> Terms, int Loss, int? BlockLeft, bool InDoubt, HeartState Heart)
{
    /// <summary>
    ///     What stands in for <see cref="Terms"/> when those don't fit beside the bar: one term for all
    ///     block, one for all damage, and one for all healing. The tooltip has every cause.
    /// </summary>
    public IReadOnlyList<(Term Term, Change Change)> Totals { get; init; } = Terms;

    /// <summary>
    ///     What the hovered card does to the number in the heart.
    /// </summary>
    public Change HpChange { get; init; }

    /// <summary>
    ///     What the hovered card does to the number in the shield.
    /// </summary>
    public Change BlockChange { get; init; }

    /// <summary>
    ///     What the heart or the skull has in place of <see cref="Loss"/> when chance decides: the HP that
    ///     is likely to go, as in <c>5–10</c>, or the odds of a death.
    /// </summary>
    public string? Odds { get; init; }

    /// <summary>The HP that the creature ends with.</summary>
    public int HpLeft { get; init; }

    /// <summary>
    ///     The powers whose icons lie on the line, because it says all that they do. Equality leaves
    ///     them out.
    /// </summary>
    public IReadOnlySet<PowerModel> Said { get; init; } = new HashSet<PowerModel>();

    /// <summary>
    ///     Whether the line has the heart or the skull.
    /// </summary>
    public bool HasHeart => Loss != 0 || Odds is not null;

    /// <summary>
    ///     Compares every term, so that a new forecast that says the same is no change.
    /// </summary>
    public bool Equals(LineText? other)
    {
        return other is not null
            && (Loss, BlockLeft, InDoubt, Heart, HpChange, BlockChange, Odds)
            == (other.Loss, other.BlockLeft, other.InDoubt, other.Heart, other.HpChange, other.BlockChange, other.Odds)
            && HpLeft == other.HpLeft
            && Terms.SequenceEqual(other.Terms)
            && Totals.SequenceEqual(other.Totals);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return HashCode.Combine(Terms.Count, Loss, BlockLeft, InDoubt, Heart, HpChange, BlockChange, Odds);
    }
}

/// <summary>
///     The line beside a health bar, or under it when there is no room: what the round does to the
///     creature, an equals sign, and then how the round ends. The heart has the change in HP in it,
///     the skull stands in for it at a death, and the shield has the block left. When a creature has
///     both, the heart is on the shield's corner. The line keeps its nodes, and touches them only when
///     what they show changes.
/// </summary>
internal sealed class Line
{
    /// <summary>
    ///     The outline of the number in the heart or the skull, which is thinner than a power's so that
    ///     more of the picture shows.
    /// </summary>
    public const float HEART_OUTLINE = 0.42f;

    /// <summary>
    ///     The outline of the number in the shield, which is as wide as in the game's own.
    /// </summary>
    private const float SHIELD_OUTLINE = 14f / 24f;

    private readonly MegaLabel block;
    private readonly Divider divider;
    private readonly MegaLabel equals;
    private readonly Heart heart;
    private readonly MegaLabel hp;
    private readonly MegaLabel mark;
    private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };

    private readonly TextureRect shield = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    private readonly LineSize size;
    private readonly SumRow sum;
    private Tween? blockPop;
    private Tween? hpPop;
    private LineLayout? layout;
    private (float Bar, bool PastShield, float Room) place;
    private LineText? shown;

    /// <summary>
    ///     The causes or the totals, whichever the line shows.
    /// </summary>
    private IReadOnlyList<(Term Term, Change Change)> terms = [];

    /// <summary>
    ///     The area that the line covers, from the bar's right end and its middle line. It is empty when
    ///     there is no line.
    /// </summary>
    public Rect2 Area => layout?.Area ?? default(Rect2);

    /// <inheritdoc cref="LineLayout.Under"/>
    public float Under => layout?.Under ?? 0f;

    /// <summary>
    ///     Adds an empty line to <paramref name="bar"/>, in the font of <paramref name="like"/>.
    /// </summary>
    public Line(Control bar, MegaLabel like, LineSize size)
    {
        this.size = size;
        bar.AddChild(root);
        root.AddChild(shield);
        block = Digits.Add(root, like, size.Font);
        Digits.SetSize(block, size.Font, SHIELD_OUTLINE);
        block.AddThemeColorOverride(ThemeConstants.Label.FontShadowColor, new Color(0f, 0f, 0f, 0.25f));
        heart = new Heart(root);
        hp = Digits.Add(root, like, size.Font);
        Digits.SetSize(hp, size.Font, HEART_OUTLINE);
        hp.AddThemeColorOverride(ThemeConstants.Label.FontShadowColor, Colors.Transparent);
        equals = Digits.Add(root, like, size.Font);
        equals.Text = "=";
        mark = Digits.AddMark(root, like, size.Font);
        sum = new SumRow(root, like, size);
        divider = new Divider(root);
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
    ///     Shows <paramref name="next"/> for a bar whose end is at <paramref name="end"/>, or nothing
    ///     when it is <see langword="null"/>. <paramref name="pastShield"/> says that the bar's shield is
    ///     there, and <paramref name="room"/> is how far past the bar's end the line can reach.
    /// </summary>
    public void Show(LineText? next, Vector2 end, bool pastShield, float room)
    {
        root.Position = end;
        if (next == shown && place == (end.X, pastShield, room))
            return;

        LineText? last = shown;
        shown = next;
        place = (end.X, pastShield, room);
        root.Visible = next is not null;

        if (next is null)
        {
            layout = null;
            terms = [];
            heart.Clear();
            return;
        }

        Arrange(next);
        if (next == last)
            return;

        if (next.HasHeart)
            heart.Show(next.Heart);
        else
            heart.Clear();

        hp.Visible = next.HasHeart;
        hp.Material = next.Loss < 0 ? Pulse.Number : null;
        shield.Visible = block.Visible = next.BlockLeft is not null;
        mark.Visible = next.InDoubt;
        Tint(hp, size.Font, next.HpChange, ref hpPop, (last?.Loss, last?.Odds) != (next.Loss, next.Odds));
        Tint(block, size.Font, next.BlockChange, ref blockPop, last?.BlockLeft != next.BlockLeft);
        block.AddThemeColorOverride(ThemeConstants.Label.FontOutlineColor, Art.DarkBlue);
    }

    /// <summary>
    ///     Shows the icon of every cause again, after <see cref="TakeIcon"/> hid some.
    /// </summary>
    public void ShowIcons()
    {
        sum.ShowIcons();
    }

    /// <summary>
    ///     Keeps every icon of the line clear while the game fades its own power icons, as it does when it
    ///     shows a creature's name.
    /// </summary>
    public void FadeRows(bool faded)
    {
        sum.FadeRows(faded);
    }

    /// <summary>
    ///     Hides the icon of the cause that <paramref name="source"/> names, so that the game's own can lie
    ///     there. Returns its place from the corner of the bar, or <see langword="null"/> when it has
    ///     none on the line.
    /// </summary>
    public Rect2? TakeIcon(string source)
    {
        int index = terms.ToList().FindIndex(t => t.Term.Source == source);
        return index < 0 || sum.TakeIcon(index) is not
            { } slot
            ? null
            : new Rect2(root.Position + slot.Position, slot.Size);
    }

    /// <summary>
    ///     Separates a line under the bar from the power icons below it, if it
    ///     <paramref name="hasPowers"/>.
    /// </summary>
    public void Divide(bool hasPowers)
    {
        if (hasPowers && layout is { Under: > 0f } under)
            divider.Show(new Vector2(-place.Bar, under.Under), place.Bar);
        else
            divider.Hide();
    }

    /// <summary>
    ///     Gives <paramref name="number"/> the colour of <paramref name="change"/>, and pops it when it
    ///     <paramref name="isNew"/>.
    /// </summary>
    public static void Tint(MegaLabel number, int font, Change change, ref Tween? pop, bool isNew)
    {
        pop?.Kill();
        number.Scale = Vector2.One;
        Digits.SetColor(number, ColorOf(change));
        if (!isNew)
            return;

        Vector2 middle = new(Digits.WidthOf(number, number.Text, font) / 2f, Digits.MiddleOf(number, font));
        pop = Digits.Pop(number, ColorOf(change), middle);
    }

    /// <summary>
    ///     Writes <paramref name="text"/> in <paramref name="number"/>, with its middle at
    ///     <paramref name="middle"/>.
    /// </summary>
    private void Write(MegaLabel number, string text, Vector2 middle)
    {
        number.Text = text;
        Digits.Place(number, middle.X - (Digits.WidthOf(number, text, size.Font) / 2f), middle.Y, size.Font);
    }

    /// <summary>
    ///     Puts every part of <paramref name="text"/> in its place. A heart covers a corner of the shield.
    ///     The shield's number moves clear of it.
    /// </summary>
    private void Arrange(LineText text)
    {
        string change = text.Odds ?? TipText.Signed(-text.Loss);
        layout = LineLayout.Of(
            sum.WidthsOf(text.Terms),
            sum.WidthsOf(text.Totals),
            text.HasHeart ? Digits.WidthOf(hp, change, size.Font) : null,
            text.BlockLeft is null ? null : Digits.WidthOf(block, $"{text.BlockLeft}", size.Font),
            text.InDoubt ? Digits.WidthOf(mark, "?", size.Font) : 0f,
            place.PastShield,
            place.Bar,
            place.Room,
            size
        );

        terms = layout.HasTotals ? text.Totals : text.Terms;
        sum.Write(terms, layout.Terms);
        Digits.Place(equals, layout.EqualsSign.X, layout.EqualsSign.Y, size.Font);
        Digits.Place(mark, layout.Mark, layout.EqualsSign.Y, size.Font);

        if (text.HasHeart)
        {
            heart.Place(layout.Heart);
            Write(hp, change, layout.Heart.GetCenter());
        }

        if (text.BlockLeft is not
            { } left)
            return;

        Icon art = Art.ShieldIcon with { Paint = left > 0 ? null : Shield.Spent };
        shield.Position = layout.Shield.Position - art.DrawOn(shield, layout.Shield.Size.Y).Position;
        Vector2 clear = text.HasHeart ? new Vector2(2f, 3.5f) * size.Scale : new Vector2(0f, -0.5f);
        Write(block, $"{left}", layout.Shield.GetCenter() + clear);
    }
}

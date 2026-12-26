using System;
using System.Collections.Generic;

namespace VanillaPlusUI.Display;

/// <summary>
///     The sizes of a line, in the bar's own pixels. The bar's parent makes a creature smaller, and
///     its line with it, so these fit every creature.
/// </summary>
internal sealed record LineSize
{
    /// <summary>Beside a creature.</summary>
    public static readonly LineSize Beside = new();

    /// <summary>
    ///     In the co-op list, where the rows are close together.
    /// </summary>
    public static readonly LineSize Listed = new()
    {
        Scale = 0.72f,
        ResultFont = 16,
        TermFont = 16,
        ShieldOut = 2f,
        PastShield = 26f,
        PastBar = 8f,
        PastEquals = 13f,
    };

    /// <summary>
    ///     How large icons and gaps are, next to those beside a creature.
    /// </summary>
    public float Scale { get; private init; } = 1f;

    /// <summary>
    ///     The size of the number that the line ends in.
    /// </summary>
    public int ResultFont { get; private init; } = 24;

    /// <summary>The size of the number under each icon.</summary>
    public int TermFont { get; private init; } = 18;

    /// <summary>
    ///     How far past the bar's end the middle of the shield is.
    /// </summary>
    public float ShieldOut { get; private init; } = 7f;

    /// <summary>
    ///     How far past the bar's end the first term starts, when there is a shield.
    /// </summary>
    public float PastShield { get; private init; } = 38f;

    /// <summary>
    ///     How far past the bar's end the first term starts, without a shield.
    /// </summary>
    public float PastBar { get; private init; } = 7f;

    /// <summary>
    ///     How far the heart's left edge is from that of the equals sign.
    /// </summary>
    public float PastEquals { get; private init; } = 17f;
}

/// <summary>How wide the parts of one term are.</summary>
/// <param name="Icon">The width of its icon.</param>
/// <param name="Number">The width of its number.</param>
/// <param name="Mark">
///     The width of its question mark. It is 0 when it has none.
/// </param>
internal readonly record struct TermWidth(float Icon, float Number, float Mark);

/// <summary>
///     Where the parts of one term start, from the bar's right end.
/// </summary>
/// <param name="Icon">Where its icon starts.</param>
/// <param name="Number">Where its number starts.</param>
/// <param name="Mark">Where its question mark starts.</param>
internal readonly record struct TermPlace(float Icon, float Number, float Mark);

/// <summary>
///     How wide the parts of the result that a line ends in are.
/// </summary>
/// <param name="Number">The width of the number.</param>
/// <param name="Mark">
///     The width of its question mark. It is 0 when it has none.
/// </param>
/// <param name="HasEquals">
///     Whether an equals sign stands before it.
/// </param>
/// <param name="Shape">
///     How wide the picture behind the number is for each pixel of its height.
/// </param>
internal readonly record struct ResultWidth
    (float Number, float Mark, bool HasEquals = true, float Shape = LineLayout.HEART_SHAPE);

/// <summary>
///     Where everything on a line is, from the bar's right end and its middle line.
/// </summary>
/// <param name="Terms">Each term, from left to right.</param>
/// <param name="TermsUp">
///     How far above the middle line the terms are, which is 0 when they are on it.
/// </param>
/// <param name="ResultUp">
///     How far above it everything after them is.
/// </param>
/// <param name="TermsEnd">Where the last term ends.</param>
/// <param name="EqualsSign">Where the equals sign starts.</param>
/// <param name="Slot">Where the heart, the skull, or the shield starts.</param>
/// <param name="SlotWidth">Its width.</param>
/// <param name="SlotHeight">Its height.</param>
/// <param name="Number">Where the number starts.</param>
/// <param name="Mark">Where its question mark starts.</param>
internal sealed record LineLayout
(
    IReadOnlyList<TermPlace> Terms,
    float TermsUp,
    float ResultUp,
    float TermsEnd,
    float EqualsSign,
    float Slot,
    float SlotWidth,
    float SlotHeight,
    float Number,
    float Mark
)
{
    /// <summary>
    ///     How far a line stays from the next creature's bar. At 1, readers paused over whose skull it
    ///     was.
    /// </summary>
    public const float CLEARANCE = 8f;

    /// <summary>
    ///     How wide the heart is for each pixel of its height, which is the same for the skull.
    /// </summary>
    public const float HEART_SHAPE = 85f / 69f;

    /// <summary>
    ///     How far above the middle line the terms go when the line has no room for them.
    /// </summary>
    private const float RISE = 42f;

    /// <summary>
    ///     How far above the middle line all of it goes, which clears the HP number over the bar.
    /// </summary>
    private const float RISE_OVER_BAR = 56f;

    /// <summary>
    ///     The heart's height on a line at full size.
    /// </summary>
    private const float HEART = 38f;

    /// <summary>
    ///     How far past the bar's end, or the shield, a heart is that no equals sign stands before.
    /// </summary>
    private const float ALONE = 6f;

    private const float GAP = 8f;
    private const float MARK_GAP = 1f;

    /// <summary>
    ///     How wide an icon can count as when its number tucks under it.
    /// </summary>
    private const float TUCK = 38f;

    /// <summary>
    ///     How large the heart or the skull is, next to one beside a creature.
    /// </summary>
    public float SlotScale => SlotHeight / HEART;

    /// <summary>
    ///     Sets out a line. It goes on one row while it ends within <paramref name="room"/>. Otherwise its
    ///     terms go above, and the equals sign and the result take their place. When the next bar is too
    ///     close for those too, all of it goes above, and back over the creature's own bar.
    /// </summary>
    /// <param name="terms">The widths of each term.</param>
    /// <param name="result">The widths of the result.</param>
    /// <param name="hasShield">Whether the shield is at the bar's end.</param>
    /// <param name="room">
    ///     The distance past the bar's right end. The line can reach that far.
    /// </param>
    /// <param name="size">The line's sizes.</param>
    public static LineLayout Of(
        IReadOnlyList<TermWidth> terms,
        ResultWidth result,
        bool hasShield,
        float room,
        LineSize size
    )
    {
        float start = hasShield ? size.PastShield : size.PastBar;
        TermPlace[] places = new TermPlace[terms.Count];
        float x = start;

        for (int i = 0; i < places.Length; i++)
        {
            (float icon, float number, float mark) = terms[i];
            // The number is at the icon's lower right corner, as a power's is.
            float tucked = Math.Max(icon * 0.42f, (Math.Min(icon, TUCK * size.Scale) + (6f * size.Scale)) - number);
            float end = x + Math.Max(icon, tucked + number);
            places[i] = new TermPlace(x, x + tucked, end + (MARK_GAP * size.Scale));
            x = end + mark + (GAP * size.Scale);
        }

        // A number of three digits widens the picture behind it.
        float height = Math.Max(HEART * size.Scale, (result.Number - (0.02f * HEART * size.Scale)) / result.Shape);
        float width = height * result.Shape;
        LineLayout line = End(x, 0f, 0f);
        if (EndOf(line) <= room)
            return line;

        LineLayout two = End(start, RISE, 0f);
        if (EndOf(two) <= room)
            return two;

        float back = room - EndOf(line);
        for (int i = 0; i < places.Length; i++)
            places[i] = new TermPlace(places[i].Icon + back, places[i].Number + back, places[i].Mark + back);

        x += back;
        return End(x, RISE_OVER_BAR, RISE_OVER_BAR);

        float EndOf(LineLayout set)
        {
            return set.Slot + width + result.Mark;
        }

        LineLayout End(float from, float rise, float resultRise)
        {
            float slot = from + (result.HasEquals ? size.PastEquals : ALONE * size.Scale);
            return new LineLayout(
                places,
                rise * size.Scale,
                resultRise * size.Scale,
                x - (GAP * size.Scale),
                from,
                slot,
                width,
                height,
                slot + ((width - result.Number) / 2f),
                slot + width + (MARK_GAP * size.Scale)
            );
        }
    }
}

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
///     The width of its question mark, or 0 when it has none.
/// </param>
internal readonly record struct TermWidth(float Icon, float Number, float Mark);

/// <summary>
///     Where the parts of one term start, from the bar's right end.
/// </summary>
internal readonly record struct TermPlace(float Icon, float Number, float Mark);

/// <summary>
///     How wide the number that a line ends in is, and its question mark, or 0 when it has none.
/// </summary>
internal readonly record struct ResultWidth(float Number, float Mark, bool Dies);

/// <summary>
///     Where everything on a line is, from the bar's right end and its middle line.
/// </summary>
/// <param name="Terms">Each term, from left to right.</param>
/// <param name="TermsUp">
///     How far above the middle line the terms are, which is 0 when they are on it.
/// </param>
/// <param name="EqualsSign">Where the equals sign starts.</param>
/// <param name="Slot">
///     Where the heart starts, or would start when the skull is in its place.
/// </param>
/// <param name="SlotHeight">The heart's height.</param>
/// <param name="Number">Where the number starts.</param>
/// <param name="Mark">Where its question mark starts.</param>
/// <param name="Skull">
///     How the skull stands, or <see langword="null"/> for a heart.
/// </param>
internal sealed record LineLayout
(
    IReadOnlyList<TermPlace> Terms,
    float TermsUp,
    float EqualsSign,
    float Slot,
    float SlotHeight,
    float Number,
    float Mark,
    Skull? Skull
)
{
    /// <summary>
    ///     How far a line stays from the next creature's bar. At 1, readers paused over whose skull it
    ///     was.
    /// </summary>
    public const float CLEARANCE = 8f;

    /// <summary>
    ///     How far above the middle line the terms go when the line has no room for them.
    /// </summary>
    public const float RISE = 42f;

    /// <summary>
    ///     The heart's height on a line at full size.
    /// </summary>
    private const float HEART = 38f;

    /// <summary>
    ///     How wide the heart is for each pixel of its height.
    /// </summary>
    private const float HEART_SHAPE = 85f / 69f;

    private const float GAP = 8f;
    private const float MARK_GAP = 1f;

    /// <summary>
    ///     How wide an icon can count as when its number tucks under it.
    /// </summary>
    private const float TUCK = 38f;

    /// <summary>
    ///     How wide the slot is, which is the same for a heart and for a skull.
    /// </summary>
    public float SlotWidth => SlotHeight * HEART_SHAPE;

    /// <summary>
    ///     How large the heart or the skull is, next to one beside a creature.
    /// </summary>
    public float SlotScale => SlotHeight / HEART;

    /// <summary>
    ///     Sets out a line. It goes on one row while it ends within <paramref name="room"/>. Otherwise its
    ///     terms go above, and the equals sign and the result take their place. A skull whose number still
    ///     has no room gets it over its corner.
    /// </summary>
    /// <param name="terms">The widths of each term.</param>
    /// <param name="result">The widths of the result.</param>
    /// <param name="hasShield">Whether the shield is at the bar's end.</param>
    /// <param name="room">
    ///     How far past the bar's right end the line can reach.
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

        // A number of three digits widens the heart.
        float height = Math.Max(HEART * size.Scale, (result.Number - (0.02f * HEART * size.Scale)) / HEART_SHAPE);
        Skull? skull = result.Dies ? Skull.Beside : null;
        LineLayout line = End(x, 0f, skull);
        if (Fits(line))
            return line;

        line = End(start, RISE, skull);
        return Fits(line) || skull is null ? line : End(start, Skull.Corner.TermsUp, Skull.Corner);

        LineLayout End(float from, float rise, Skull? look)
        {
            float slot = from + size.PastEquals;
            float width = height * HEART_SHAPE;
            float number = look?.NumberLeft(width, result.Number, height / HEART) ?? (width - result.Number) / 2f;
            float end = slot + Math.Max(width, number + result.Number);
            return new LineLayout(
                places,
                rise * size.Scale,
                from,
                slot,
                height,
                slot + number,
                end + (MARK_GAP * size.Scale),
                look
            );
        }

        bool Fits(LineLayout tried)
        {
            return (tried.Mark - (MARK_GAP * size.Scale)) + result.Mark <= room;
        }
    }
}

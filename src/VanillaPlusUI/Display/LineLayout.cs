using System;

using Godot;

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
        Font = 16,
        CauseFont = 16,
        ShieldOut = 2f,
        PastShield = 26f,
        PastBar = 8f,
        PastEquals = 13f,
    };

    /// <summary>
    ///     How large icons and gaps are, next to those beside a creature.
    /// </summary>
    public float Scale { get; private init; } = 1f;

    /// <summary>The size of a number in the result.</summary>
    public int Font { get; private init; } = 24;

    /// <summary>
    ///     The size of a cause's number, which is that of the amount on a power's icon.
    /// </summary>
    public int CauseFont { get; private init; } = 18;

    /// <summary>
    ///     How far past the bar's end the middle of the shield is.
    /// </summary>
    public float ShieldOut { get; private init; } = 7f;

    /// <summary>
    ///     How far past the bar's end the line starts, when the bar has its own shield.
    /// </summary>
    public float PastShield { get; private init; } = 38f;

    /// <summary>
    ///     How far past the bar's end the line starts, when the bar has no shield.
    /// </summary>
    public float PastBar { get; private init; } = 7f;

    /// <summary>
    ///     How far the icon's left edge is from that of the equals sign.
    /// </summary>
    public float PastEquals { get; private init; } = 17f;
}

/// <summary>
///     Where everything on a line is, from the bar's right end and its middle line.
/// </summary>
/// <param name="EqualsSign">Where the equals sign starts.</param>
/// <param name="Up">
///     How far the line goes up when it has no room.
/// </param>
/// <param name="Heart">
///     The heart or the skull. It is empty when the line has neither.
/// </param>
/// <param name="Shield">
///     The shield. It is empty when the line has none.
/// </param>
/// <param name="Mark">Where the question mark starts.</param>
/// <param name="Area">All that the line covers.</param>
internal sealed record LineLayout(float EqualsSign, float Up, Rect2 Heart, Rect2 Shield, float Mark, Rect2 Area)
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
    ///     The heart's height when it stands alone on a line at full size, and when it is on the corner of
    ///     the shield.
    /// </summary>
    public const float HEART = 38f;

    /// <inheritdoc cref="HEART"/>
    private const float SMALL_HEART = 32f;

    /// <summary>
    ///     The shield's height when it stands alone, and when the heart is on its corner.
    /// </summary>
    private const float SHIELD = 42f;

    /// <inheritdoc cref="SHIELD"/>
    private const float LARGE_SHIELD = 46f;

    /// <summary>
    ///     How wide the shield is for each pixel of its height.
    /// </summary>
    private const float SHIELD_SHAPE = 0.948f;

    /// <summary>
    ///     How wide a number in the shield can be for each pixel of its height.
    /// </summary>
    private const float SHIELD_FITS = 0.86f;

    /// <summary>
    ///     How far above the middle line the heart on the shield's corner is, and how much of its width
    ///     sticks out from the shield.
    /// </summary>
    private const float HEART_UP = 14f;

    /// <inheritdoc cref="HEART_UP"/>
    private const float HEART_OUT = 0.78f;

    /// <summary>
    ///     How far up a line goes when it has no room beside the bar, which clears the bar's HP number.
    /// </summary>
    private const float RISE = 56f;

    /// <summary>
    ///     How far the number in the heart is from the icon's place at least. One of three digits is wider
    ///     than the skull, and would touch the equals sign.
    /// </summary>
    private const float NUMBER_CLEAR = 4f;

    private const float MARK_GAP = 1f;

    /// <summary>
    ///     How far below the middle line the middle of a cause's number is.
    /// </summary>
    public const float NUMBER_DOWN = 16f;

    /// <summary>
    ///     Returns where the number of a cause starts, from the left edge of its icon. A number that is
    ///     <paramref name="number"/> wide ends past the lower right corner of an icon that is
    ///     <paramref name="icon"/> wide. A long one keeps the left part of the icon clear, and ends
    ///     further out.
    /// </summary>
    public static float NumberFrom(float icon, float number, float scale)
    {
        return Math.Max(icon * 0.42f, (Math.Min(icon, 38f * scale) + (6f * scale)) - number);
    }

    /// <summary>
    ///     Sets out a line. When it would end past <paramref name="room"/>, all of it goes above, and back
    ///     over the creature's own bar.
    /// </summary>
    /// <param name="sum">
    ///     How wide everything before the equals sign is, with the gap after it.
    /// </param>
    /// <param name="hp">
    ///     How wide the number in the heart or the skull is, or <see langword="null"/> when the line has
    ///     neither. The heart widens for three digits.
    /// </param>
    /// <param name="block">
    ///     How wide the number in the shield is, or <see langword="null"/> when the line has none.
    /// </param>
    /// <param name="mark">
    ///     How wide the question mark is. It is 0 when there is none.
    /// </param>
    /// <param name="pastShield">
    ///     Whether the bar's own shield is at its end.
    /// </param>
    /// <param name="room">
    ///     The distance past the bar's right end. The line can reach that far.
    /// </param>
    /// <param name="size">The line's sizes.</param>
    public static LineLayout Of(
        float sum,
        float? hp,
        float? block,
        float mark,
        bool pastShield,
        float room,
        LineSize size
    )
    {
        float scale = size.Scale;
        bool both = hp is not null && block is not null;
        float start = pastShield ? size.PastShield : size.PastBar;
        float left = start + sum + size.PastEquals;
        Rect2 heart = default;
        Rect2 shield = default;

        if (hp is
            { } number)
        {
            float least = (both ? SMALL_HEART : HEART) * scale;
            float height = Math.Max(least, (number - (0.02f * least)) / HEART_SHAPE);
            float width = height * HEART_SHAPE;
            left += Math.Max(0f, (NUMBER_CLEAR * scale) - ((width - number) / 2f));
            heart = Slot(left, both ? -HEART_UP * scale : 0f, width, height);
        }

        if (block is
            { } blockNumber)
        {
            float height = Math.Max((both ? LARGE_SHIELD : SHIELD) * scale, blockNumber / SHIELD_FITS);
            shield = Slot(left + (HEART_OUT * heart.Size.X), 0.5f, height * SHIELD_SHAPE, height);
        }

        float markAt = Math.Max(heart.End.X, shield.End.X) + (MARK_GAP * scale);
        float past = Math.Min(0f, room - markAt - mark);
        Vector2 move = new(past, past < 0f ? -RISE * scale : 0f);
        heart.Position += move;
        shield.Position += move;
        Rect2 icon = both ? heart.Merge(shield) : hp is null ? shield : heart;
        float from = Math.Min(0f, start + move.X);
        float low = sum > 0f ? (NUMBER_DOWN * scale) + (size.CauseFont / 2f) + move.Y : icon.End.Y;
        return new LineLayout(
            start + sum + move.X,
            -move.Y,
            heart,
            shield,
            markAt + move.X,
            new Rect2(
                from,
                icon.Position.Y,
                (markAt + move.X + mark) - from,
                Math.Max(low, icon.End.Y) - icon.Position.Y
            )
        );

        static Rect2 Slot(float left, float middle, float width, float height)
        {
            return new Rect2(left, middle - (height / 2f), width, height);
        }
    }
}

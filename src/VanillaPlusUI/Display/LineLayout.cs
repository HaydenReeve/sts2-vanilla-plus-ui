using System;
using System.Collections.Generic;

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
/// <param name="Terms">
///     Where each cause or total starts, and the middle line of its row.
/// </param>
/// <param name="EqualsSign">
///     Where the equals sign starts, and the middle line of its row.
/// </param>
/// <param name="Heart">
///     The heart or the skull. It is empty when the line has neither.
/// </param>
/// <param name="Shield">
///     The shield. It is empty when the line has none.
/// </param>
/// <param name="Mark">Where the question mark starts.</param>
/// <param name="Under">
///     How far the line pushes down what the game has under the bar. It is 0 for a line beside it.
/// </param>
/// <param name="Area">All that the line covers.</param>
internal sealed record LineLayout
    (IReadOnlyList<Vector2> Terms, Vector2 EqualsSign, Rect2 Heart, Rect2 Shield, float Mark, float Under, Rect2 Area)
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
    ///     How far one cause is from the next, and the last one from the equals sign.
    /// </summary>
    private const float GAP = 8f;

    /// <summary>
    ///     How far a row under the bar is from the bar's left end.
    /// </summary>
    private const float INDENT = 4f;

    /// <summary>
    ///     How far below the bar's middle line that of the first row is.
    /// </summary>
    private const float UNDER = 28f;

    /// <summary>
    ///     How far one row under the bar is from the next.
    /// </summary>
    private const float ROW = 44f;

    /// <summary>
    ///     How far below the middle line of a row a result can reach before the divider has to make room.
    ///     It is where the shield under a heart ends.
    /// </summary>
    private const float LOWEST = (LARGE_SHIELD / 2f) + 0.5f;

    /// <summary>
    ///     How far the first row pushes the power icons down, with the divider between them.
    /// </summary>
    private const float PUSH = 40f + Divider.SPACE;

    /// <summary>
    ///     How tall the icon of a cause is, with its middle on the middle line.
    /// </summary>
    public const float ICON = 36f;

    /// <summary>
    ///     How far the number in the heart is from the icon's place at least. One of three digits is wider
    ///     than the skull, and would touch the equals sign.
    /// </summary>
    private const float NUMBER_CLEAR = 4f;

    /// <summary>The gap before the question mark.</summary>
    public const float MARK_GAP = 1f;

    /// <summary>
    ///     How far below the middle line the middle of a cause's number is.
    /// </summary>
    public const float NUMBER_DOWN = 16f;

    /// <summary>
    ///     Whether <see cref="Terms"/> are the totals, because the causes had no room beside the bar.
    /// </summary>
    public bool HasTotals { get; private init; }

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
    ///     Sets out a line beside the bar with every cause, or with the totals when it would end past
    ///     <paramref name="room"/>. When those don't fit either, they go under the bar, in as many rows as
    ///     they need to end before that. The same widths and room always give the same line, so it never
    ///     goes back and forth by itself. A heart on the corner of a shield, or one with a wide number, is
    ///     taller than a row, so everything under the bar is further down then.
    /// </summary>
    /// <param name="causes">How wide each cause is.</param>
    /// <param name="totals">
    ///     How wide each total is, which stand in for the causes.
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
    /// <param name="bar">How wide the bar is.</param>
    /// <param name="room">
    ///     The distance past the bar's right end. The line can reach that far.
    /// </param>
    /// <param name="size">The line's sizes.</param>
    public static LineLayout Of(
        IReadOnlyList<float> causes,
        IReadOnlyList<float> totals,
        float? hp,
        float? block,
        float mark,
        bool pastShield,
        float bar,
        float room,
        LineSize size
    )
    {
        LineLayout result = ResultOf(hp, block, mark, size);
        Vector2 start = new(pastShield ? size.PastShield : size.PastBar, 0f);
        LineLayout beside = result.After(causes, start, float.MaxValue, 0f, size);
        if (beside.Area.End.X <= room)
            return beside;

        LineLayout shorter = result.After(totals, start, float.MaxValue, 0f, size) with { HasTotals = true };
        if (shorter.Area.End.X <= room)
            return shorter;

        float scale = size.Scale;
        float above = Math.Max(0f, -result.Area.Position.Y - ((HEART / 2f) * scale));
        float below = Math.Max(0f, result.Area.End.Y - (LOWEST * scale));
        Vector2 first = new(INDENT - bar, (UNDER * scale) + above);
        LineLayout under = result.After(totals, first, room, (ROW * scale) + above, size);
        return under with
        {
            HasTotals = true, Under = (under.EqualsSign.Y - first.Y) + (PUSH * scale) + above + below,
        };
    }

    /// <summary>
    ///     Sets out the equals sign at 0 and what comes after it.
    /// </summary>
    private static LineLayout ResultOf(float? hp, float? block, float mark, LineSize size)
    {
        float scale = size.Scale;
        bool both = hp is not null && block is not null;
        float left = size.PastEquals;
        Rect2 heart = default;
        Rect2 shield = default;

        if (hp is
            { } number)
        {
            float least = (both ? SMALL_HEART : HEART) * scale;
            heart = HeartAt(left, both ? -HEART_UP * scale : 0f, number, least);
            float clear = Math.Max(0f, (NUMBER_CLEAR * scale) - ((heart.Size.X - number) / 2f));
            heart.Position += new Vector2(clear, 0f);
            left += clear;
        }

        if (block is
            { } blockNumber)
        {
            float height = Math.Max((both ? LARGE_SHIELD : SHIELD) * scale, blockNumber / SHIELD_FITS);
            shield = Slot(left + (HEART_OUT * heart.Size.X), 0.5f, height * SHIELD_SHAPE, height);
        }

        float markAt = Math.Max(heart.End.X, shield.End.X) + (MARK_GAP * scale);
        Rect2 icon = both ? heart.Merge(shield) : hp is null ? shield : heart;
        Rect2 area = new(0f, icon.Position.Y, markAt + mark, icon.Size.Y);
        return new LineLayout([], Vector2.Zero, heart, shield, markAt, 0, area);
    }

    /// <summary>
    ///     Returns the heart that starts at <paramref name="start"/> with its middle at
    ///     <paramref name="middle"/>. It is <paramref name="least"/> high, or more when its
    ///     <paramref name="number"/> has three digits and needs a wider one.
    /// </summary>
    public static Rect2 HeartAt(float start, float middle, float number, float least)
    {
        float height = Math.Max(least, (number - (0.02f * least)) / HEART_SHAPE);
        return Slot(start, middle, height * HEART_SHAPE, height);
    }

    private static Rect2 Slot(float start, float middle, float width, float height)
    {
        return new Rect2(start, middle - (height / 2f), width, height);
    }

    /// <summary>
    ///     Moves this result behind terms that are as wide as <paramref name="widths"/> and begin at
    ///     <paramref name="start"/>. What would end past <paramref name="end"/> begins a new row, which is
    ///     <paramref name="row"/> lower.
    /// </summary>
    private LineLayout After(IReadOnlyList<float> widths, Vector2 start, float end, float row, LineSize size)
    {
        float scale = size.Scale;
        List<Vector2> places = [];
        Vector2 next = start;
        float right = start.X;

        foreach (float width in widths)
        {
            places.Add(Take(width));
            next.X += GAP * scale;
        }

        Vector2 equals = Take(Area.End.X);
        float top = start.Y - ((ICON / 2f) * scale);
        float bottom = places is [.., var last] ? last.Y + (NUMBER_DOWN * scale) + (size.CauseFont / 2f) : top;
        return this with
        {
            Terms = places,
            EqualsSign = equals,
            Heart = new Rect2(Heart.Position + equals, Heart.Size),
            Shield = new Rect2(Shield.Position + equals, Shield.Size),
            Mark = Mark + equals.X,
            Area = new Rect2(Area.Position + equals, Area.Size).Merge(
                new Rect2(start.X, top, right - start.X, bottom - top)
            ),
        };

        Vector2 Take(float width)
        {
            if (next.X > start.X && next.X + width > end)
                next = new Vector2(start.X, next.Y + row);

            Vector2 place = next;
            next.X += width;
            right = Math.Max(right, next.X);
            return place;
        }
    }
}

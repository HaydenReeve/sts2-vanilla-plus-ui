using System;

namespace VanillaPlusUI.Display;

/// <summary>
///     How the game's skull stands in the heart's place, and where the number goes. Another look for a
///     death changes only this. Sizes are for a creature at full size.
/// </summary>
/// <param name="Height">How tall the skull's head is.</param>
/// <param name="Down">
///     How far below the bar's middle line the middle of its head is.
/// </param>
/// <param name="NumberDown">
///     How far below the bar's middle line the middle of its number is.
/// </param>
/// <param name="TermsUp">
///     How far above the middle line the terms go when the line has no room for them.
/// </param>
internal sealed record Skull(float Height, float Down, float NumberDown, float TermsUp)
{
    /// <summary>The skull, and then its number.</summary>
    public static readonly Skull Beside = new(36f, 1.2f, 0f, LineLayout.RISE);

    /// <summary>
    ///     The number over the skull's lower right corner, for a line with no room beside it.
    /// </summary>
    public static readonly Skull Corner = new(40f, -1f, 18f, 45f);

    /// <summary>
    ///     When the number leaves the heart as it becomes the skull, and when it is in its place.
    /// </summary>
    public static readonly (double From, double To) Out = (0.26, 0.52);

    /// <summary>
    ///     The same for the way back into the heart.
    /// </summary>
    public static readonly (double From, double To) Back = (0.02, 0.2);

    /// <summary>
    ///     Returns how far right of the slot's left edge a number of <paramref name="width"/> starts, in a
    ///     slot of <paramref name="slot"/>. <paramref name="scale"/> is the skull's own.
    /// </summary>
    public float NumberLeft(float slot, float width, float scale)
    {
        if (this == Beside)
            return slot + (2f * scale);

        // The number tucks under the head as a power's number tucks under its icon.
        float head = Height * scale * 0.976f;
        return ((slot - head) / 2f) + Math.Max(head * 0.42f, (head + (6f * scale)) - width);
    }
}

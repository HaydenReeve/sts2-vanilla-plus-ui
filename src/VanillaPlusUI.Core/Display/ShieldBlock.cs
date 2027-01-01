using System;

namespace VanillaPlusUI.Core.Display;

/// <summary>
///     The block that a forecast puts on a creature's shield.
/// </summary>
/// <param name="Shown">
///     What the shield says: what the creature had, and what a hovered card gives.
/// </param>
/// <param name="Had">
///     The creature's block as the forecast began.
/// </param>
public readonly record struct ShieldBlock(int Shown, int Had)
{
    /// <summary>
    ///     The least of the shield that keeps its colours while any block is left, so that the whole
    ///     shield is dark only when none is.
    /// </summary>
    private const float LEAST = 0.12f;

    /// <summary>
    ///     How much of the block is left at the end, or <see langword="null"/> when the forecast doesn't
    ///     tell.
    /// </summary>
    public int? Left { get; init; }

    /// <summary>
    ///     The share of the shield that keeps its colours, which is the block left.
    /// </summary>
    public float Share => Left switch
    {
        null => 1f,
        0 => 0f,
        _ => Math.Clamp((float)Left / Shown, LEAST, 1f),
    };

    /// <summary>
    ///     Whether a hovered card changes the block, so the number isn't the game's own.
    /// </summary>
    public bool FromCard => Shown != Had;

    /// <summary>
    ///     Returns what the shield says once the creature has <paramref name="block"/>. While the game
    ///     plays a card, a potion, or the enemies' turn, no new forecast comes, and any change to the
    ///     block makes the game's own number the right one. More block than the shield says is left over
    ///     too, and a hit takes what it was going to.
    /// </summary>
    public ShieldBlock After(int block)
    {
        return block == Had
            ? this
            : new ShieldBlock(block, block)
            {
                Left = block > Shown ? Left + (block - Shown) : Left > block ? block : Left,
            };
    }
}

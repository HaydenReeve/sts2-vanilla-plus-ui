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
    ///     Whether a hovered card changes the block, so the number isn't the game's own.
    /// </summary>
    public bool FromCard => Shown != Had;

    /// <summary>
    ///     Returns what the shield says once the creature has <paramref name="block"/>. While the game
    ///     plays a card, a potion, or the enemies' turn, no new forecast comes, and any change to the
    ///     block makes the game's own number the right one.
    /// </summary>
    public ShieldBlock After(int block)
    {
        return block == Had ? this : new ShieldBlock(block, block);
    }
}

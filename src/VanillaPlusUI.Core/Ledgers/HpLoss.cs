namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     The HP one source costs a creature over the round, after block.
/// </summary>
/// <param name="Source">
///     What took the HP, as the reader that forecast it named it: <see cref="ATTACK"/>, or the game's
///     model identifier for a power, orb, or card, which the display can look up for its symbol.
///     <see langword="null"/> when the reader named none.
/// </param>
/// <param name="Amount">The HP lost.</param>
public readonly record struct HpLoss(string? Source, int Amount)
{
    /// <summary>
    ///     The source of every attack move, whichever creature makes it.
    /// </summary>
    public const string ATTACK = "ATTACK";
}

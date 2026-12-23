using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     What turn effects ask of the game, which the adapter supplies from the game's own hooks. Each
///     answer reads the creatures' state from the ledger it is given and changes nothing.
/// </summary>
public interface ITurnStages
{
    /// <summary>
    ///     Applies the game's block modifiers to <paramref name="amount"/> block that no card gives.
    /// </summary>
    decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger);

    /// <summary>
    ///     Whether an effect that picks its own targets can hit <paramref name="target"/> while it lives.
    /// </summary>
    bool CanBeHit(CreatureId target, Ledger ledger);

    /// <summary>
    ///     Whether the fight continues. Once it doesn't, no effect applies.
    /// </summary>
    bool FightContinues(Ledger ledger);
}

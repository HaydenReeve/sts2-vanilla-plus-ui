namespace VanillaPlusUI.Core.Ledgers
{
    /// <summary>
    /// A change the forecast applied to a creature, which reactive readers can respond to.
    /// </summary>
    public abstract record LedgerEvent(CreatureId Creature);

    /// <summary>The creature lost HP.</summary>
    public sealed record HpLost(CreatureId Creature, int Amount, CreatureId? Dealer) : LedgerEvent(Creature);

    /// <summary>The creature's HP reached zero.</summary>
    public sealed record Died(CreatureId Creature) : LedgerEvent(Creature);

    /// <summary>The creature gained block.</summary>
    public sealed record BlockGained(CreatureId Creature, int Amount) : LedgerEvent(Creature);

    /// <summary>The creature lost block to damage or to clearing.</summary>
    public sealed record BlockLost(CreatureId Creature, int Amount) : LedgerEvent(Creature);

    /// <summary>
    /// A power changed the HP a hit took after the unblocked damage found its receiver, as when Buffer cancels a hit.
    /// The event belongs to the power's owner.
    /// </summary>
    public sealed record HpLossModified(CreatureId Creature, string PowerId) : LedgerEvent(Creature);

    /// <summary>A power's amount changed.</summary>
    public sealed record PowerChanged(CreatureId Creature, string PowerId, int Delta) : LedgerEvent(Creature);
}

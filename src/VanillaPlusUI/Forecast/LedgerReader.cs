using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Copies the live combat into a ledger: every creature's HP, block, owner, and power amounts, in
///     hook order, and the counts of <see cref="TurnLossCaps"/>. It only reads the game.
/// </summary>
internal static class LedgerReader
{
    /// <summary>
    ///     Returns the ledger of <paramref name="combat"/> as it is now, and the creatures it names.
    /// </summary>
    public static (Ledger Ledger, CreatureMap Map) Read(ICombatState combat)
    {
        List<Creature> creatures = combat.Creatures.ToList();
        Ledger ledger = new(creatures.Select(ToState));
        return (ledger, new CreatureMap(creatures));
    }

    private static CreatureState ToState(Creature creature)
    {
        CreatureState state = new(
            CreatureMap.IdOf(creature),
            creature.Side == CombatSide.Enemy ? Side.Enemy : Side.Player,
            creature.CurrentHp,
            creature.MaxHp,
            creature.Block,
            creature.PetOwner is
                { } owner
                ? CreatureMap.IdOf(owner.Creature)
                : null
        ) { Orbs = GameOrbStages.RowOf(creature.Player) };
        foreach (PowerModel power in creature.Powers)
            state = state.WithPowerDelta(PowerKeys.Of(power), power.Amount);

        return TurnLossCaps.WithLiveCounts(state, creature);
    }
}

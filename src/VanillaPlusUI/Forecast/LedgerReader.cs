using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Copies the live combat into a ledger: every creature's HP, block, owner, and power amounts, in hook order.
    /// It only reads the game.
    /// </summary>
    internal static class LedgerReader
    {
        public static (Ledger Ledger, CreatureMap Map) Read(ICombatState combat)
        {
            var creatures = combat.Creatures.ToList();
            var ledger = new Ledger(creatures.Select(ToState));
            return (ledger, new CreatureMap(creatures));
        }

        private static CreatureState ToState(Creature creature)
        {
            var state = new CreatureState(
                CreatureMap.IdOf(creature),
                creature.Side == CombatSide.Enemy ? Side.Enemy : Side.Player,
                creature.CurrentHp,
                creature.MaxHp,
                creature.Block,
                creature.PetOwner is { } owner ? CreatureMap.IdOf(owner.Creature) : null);
            foreach (PowerModel power in creature.Powers)
            {
                state = state.WithPowerDelta(PowerKeys.Of(power), power.Amount);
            }

            return state;
        }
    }
}

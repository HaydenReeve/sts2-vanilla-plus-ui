using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Models.Powers;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers
{
    /// <summary>
    /// Forecasts Poison at the start of its owner's turn: each tick deals the current amount through block,
    /// then lowers it by one. Accelerant on the owner's opponents adds ticks.
    /// </summary>
    internal sealed class PoisonReader : IEffectReader
    {
        private static readonly string Poison = PowerKeys.Of<PoisonPower>();

        private readonly CreatureMap _map;

        public PoisonReader(CreatureMap map)
        {
            _map = map;
        }

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            CreatureState owner = ledger[actor];
            bool ownersTurnStart = step == (owner.Side == Side.Enemy ? RoundStep.EnemyTurnStart : RoundStep.PlayerTurnStart);
            int amount = owner.PowerAmount(Poison);
            if (!ownersTurnStart || !owner.IsAlive || amount <= 0)
            {
                yield break;
            }

            int accelerant = _map[actor].CombatState?.GetOpponentsOf(_map[actor])
                .Where(o => o.IsAlive)
                .Sum(o => o.GetPowerAmount<AccelerantPower>()) ?? 0;
            int ticks = Math.Min(amount, 1 + accelerant);
            for (int tick = 0; tick < ticks; tick++)
            {
                yield return new Deferred(state => Tick(state[actor]));
            }
        }

        private static IReadOnlyList<ForecastEffect> Tick(CreatureState owner)
        {
            int amount = owner.PowerAmount(Poison);
            return owner.IsAlive && amount > 0
                ? [new Hit(new DamageRequest(owner.Id, amount, Flags: DamageFlags.Unblockable | DamageFlags.Unpowered)), new ChangePower(owner.Id, Poison, -1)]
                : [];
        }
    }
}

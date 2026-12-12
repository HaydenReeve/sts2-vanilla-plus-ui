using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers
{
    /// <summary>
    /// Forecasts each monster's attack intents. A monster attack hits every living player, once per repeat,
    /// and a monster that died earlier in the round takes no move.
    /// </summary>
    internal sealed class IntentReader : IEffectReader
    {
        private readonly CreatureMap _map;

        public IntentReader(CreatureMap map)
        {
            _map = map;
        }

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            if (step != RoundStep.EnemyActions || ledger[actor].Side != Side.Enemy || !ledger[actor].IsAlive)
            {
                yield break;
            }

            IEnumerable<AttackIntent> attacks = _map[actor].Monster?.NextMove?.Intents.OfType<AttackIntent>() ?? [];
            foreach (AttackIntent attack in attacks)
            {
                decimal damage = attack.DamageCalc?.Invoke() ?? 0m;
                for (int hit = 0; hit < attack.Repeats; hit++)
                {
                    yield return new Deferred(state => state.Alive(Side.Player)
                        .Where(p => p.OwnerId is null)
                        .Select(p => (ForecastEffect)new Hit(new DamageRequest(p.Id, damage, actor, DamageFlags.Move)))
                        .ToList());
                }
            }
        }
    }
}

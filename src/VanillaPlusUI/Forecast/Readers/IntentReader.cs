using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.MonsterMoves.Intents;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts each monster's attack intents. A monster attack hits every living player, never a
///     summon, once per repeat. A player who dies in the forecast still takes the attacks that follow,
///     so their overkill counts every attack they had to survive. A monster that died earlier in the
///     round takes no move, and one that dies partway through its attack lands no further hits.
/// </summary>
internal sealed class IntentReader : IEffectReader
{
    private readonly CreatureMap map;

    public IntentReader(CreatureMap map)
    {
        this.map = map;
    }

    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        return step == RoundStep.EnemyActions && ledger[actor].Side == Side.Enemy && ledger[actor].IsAlive
            ? Attacks(actor)
            : [];
    }

    private IEnumerable<ForecastEffect> Attacks(CreatureId actor)
    {
        IEnumerable<AttackIntent> attacks = map[actor].Monster?.NextMove?.Intents.OfType<AttackIntent>() ?? [];

        foreach (AttackIntent attack in attacks)
        {
            decimal damage = attack.DamageCalc?.Invoke() ?? 0m;

            for (int hit = 0; hit < attack.Repeats; hit++)
            {
                yield return new Deferred(state => state[actor].IsAlive
                    ? state
                        .Creatures.Where(p => p.Side == Side.Player && p.OwnerId is null && map[p.Id].IsAlive)
                        .Select(p => (ForecastEffect)new Hit(
                                new DamageRequest(p.Id, damage, actor, DamageFlags.Move, HpLoss.ATTACK)
                            )
                        )
                        .ToList()
                    : []
                );
            }
        }
    }
}

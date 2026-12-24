using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Makes every enemy hit every player before and after it dies, which reaches the damage code both
///     with the live hook listeners and with the forecast's own. The enemies have no intents yet while
///     a room loads, so a forecast has no hits of its own to warm up with.
/// </summary>
internal sealed class WarmUpReader : IEffectReader
{
    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        if (step != RoundStep.EnemyActions || ledger[actor].Side != Side.Enemy)
            return [];

        List<ForecastEffect> hits = ledger
            .Alive(Side.Player)
            .Select(p => (ForecastEffect)new Hit(new DamageRequest(p.Id, 1m, actor, DamageFlags.Move, HpLoss.ATTACK)))
            .ToList();
        return [.. hits, new Kill(actor), .. hits];
    }
}

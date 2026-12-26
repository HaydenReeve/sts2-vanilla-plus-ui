using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts Poison at the start of its owner's turn: each tick deals the current amount through
///     block, then lowers it by one. Accelerant on the owner's opponents adds ticks.
/// </summary>
internal sealed class PoisonReader : IEffectReader
{
    private static readonly string poison = PowerKeys.Of<PoisonPower>();
    private static readonly string accelerant = PowerKeys.Of<AccelerantPower>();

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState owner = ledger[actor];
        bool ownersTurnStart
            = step == (owner.Side == Side.Enemy ? RoundStep.EnemyTurnStart : RoundStep.PlayerTurnStart);
        int amount = owner.PowerAmount(poison);
        if (!ownersTurnStart || !owner.IsAlive || amount <= 0)
            return [];

        Side opponents = owner.Side == Side.Enemy ? Side.Player : Side.Enemy;
        int accelerantStacks = ledger.Alive(opponents).Sum(o => o.PowerAmount(accelerant));
        int ticks = Math.Min(amount, 1 + accelerantStacks);
        return Enumerable.Repeat(TickOf(actor), ticks);
    }

    // Apart from Read, where the lambda's captures would be made at every step.
    private static Deferred TickOf(CreatureId actor)
    {
        return new Deferred(state => Tick(state[actor]));
    }

    private static IReadOnlyList<ForecastEffect> Tick(CreatureState owner)
    {
        int amount = owner.PowerAmount(poison);
        return owner.IsAlive && amount > 0
            ?
            [
                new Hit(
                    new DamageRequest(
                        owner.Id,
                        amount,
                        Flags: DamageFlags.Unblockable | DamageFlags.Unpowered,
                        Source: poison
                    )
                ),
                new ChangePower(owner.Id, poison, -1),
            ]
            : [];
    }
}

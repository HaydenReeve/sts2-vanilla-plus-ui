using System.Collections.Generic;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Slippery loses a stack each time its owner takes at least 1 HP from a hit.
/// </summary>
internal sealed class SlipperyReader : IReactiveReader
{
    private static readonly string Slippery = PowerKeys.Of<SlipperyPower>();

    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLost
            {
                Amount: >= 1,
            } lost
            && ledger[lost.Creature].PowerAmount(Slippery) > 0
                ? [new ChangePower(lost.Creature, Slippery, -1)]
                : [];
    }
}

/// <summary>
///     Buffer loses a stack each time it cancels a hit's HP loss.
/// </summary>
internal sealed class BufferReader : IReactiveReader
{
    private static readonly string Buffer = PowerKeys.Of<BufferPower>();

    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLossModified used && used.PowerId == Buffer && ledger[used.Creature].PowerAmount(Buffer) > 0
            ? [new ChangePower(used.Creature, Buffer, -1)]
            : [];
    }
}

/// <summary>
///     Weak, Vulnerable, Frail, and Intangible each lose a stack after the enemies' turn ends, on
///     every creature. Weak, Vulnerable, and Frail skip that tick when the game has marked them to,
///     which it does for a debuff an enemy applies to a player during the enemies' turn.
/// </summary>
internal sealed class DurationReader : IEffectReader
{
    private static readonly string Intangible = PowerKeys.Of<IntangiblePower>();

    private readonly CreatureMap _map;

    public DurationReader(CreatureMap map)
    {
        _map = map;
    }

    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState state = ledger[actor];
        if (step != RoundStep.EnemyAfterTurnEnd || !state.IsAlive)
            yield break;

        Creature creature = _map[actor];

        foreach (PowerModel? power in new PowerModel?[]
                 {
                     creature.GetPower<WeakPower>(), creature.GetPower<VulnerablePower>(),
                     creature.GetPower<FrailPower>(),
                 })
        {
            if (power is
                {
                    SkipNextDurationTick: false,
                }
                && state.PowerAmount(PowerKeys.Of(power)) > 0)
                yield return new ChangePower(actor, PowerKeys.Of(power), -1);
        }

        if (state.PowerAmount(Intangible) > 0)
            yield return new ChangePower(actor, Intangible, -1);
    }
}

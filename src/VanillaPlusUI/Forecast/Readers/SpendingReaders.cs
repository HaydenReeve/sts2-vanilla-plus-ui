using System.Collections.Generic;

using HarmonyLib;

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
    private static readonly string slippery = PowerKeys.Of<SlipperyPower>();

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLost
            {
                Amount: >= 1,
            } lost
            && ledger[lost.Creature].PowerAmount(slippery) > 0
                ? [new ChangePower(lost.Creature, slippery, -1)]
                : [];
    }
}

/// <summary>
///     Buffer loses a stack each time it cancels a hit's HP loss.
/// </summary>
internal sealed class BufferReader : IReactiveReader
{
    private static readonly string buffer = PowerKeys.Of<BufferPower>();

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLossModified used && used.PowerId == buffer && ledger[used.Creature].PowerAmount(buffer) > 0
            ? [new ChangePower(used.Creature, buffer, -1)]
            : [];
    }
}

/// <summary>
///     Weak, Vulnerable, Frail, and Intangible each lose a stack after the enemies' turn ends, on
///     every creature. Nemesis gives its owner an Intangible then, and takes it away a round later.
///     Weak, Vulnerable, and Frail skip that tick when the game has marked them to, which it does for
///     a debuff an enemy applies to a player during the enemies' turn.
/// </summary>
internal sealed class DurationReader : IEffectReader
{
    private static readonly string intangible = PowerKeys.Of<IntangiblePower>();
    private static readonly string nemesis = PowerKeys.Of<NemesisPower>();

    private static readonly AccessTools.FieldRef<NemesisPower, bool> gaveLastRound
        = AccessTools.FieldRefAccess<NemesisPower, bool>("_shouldApplyIntangible");

    private readonly CreatureMap map;

    /// <summary>Creates a reader for one forecast.</summary>
    public DurationReader(CreatureMap map)
    {
        this.map = map;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState state = ledger[actor];
        return step == RoundStep.EnemyAfterTurnEnd && state.IsAlive ? Ticks(actor, state) : [];
    }

    private IEnumerable<ForecastEffect> Ticks(CreatureId actor, CreatureState state)
    {
        Creature creature = map[actor];
        (string Key, PowerModel? Live)[] skippable =
        [
            (PowerKeys.Of<WeakPower>(), creature.GetPower<WeakPower>()),
            (PowerKeys.Of<VulnerablePower>(), creature.GetPower<VulnerablePower>()),
            (PowerKeys.Of<FrailPower>(), creature.GetPower<FrailPower>()),
        ];

        // A debuff the forecast has added has no live power, and nothing marks it to skip.
        foreach ((string key, PowerModel? live) in skippable)
        {
            if (state.PowerAmount(key) > 0 && live?.SkipNextDurationTick != true)
                yield return new ChangePower(actor, key, -1);
        }

        int held = state.PowerAmount(intangible);
        bool gives = state.PowerAmount(nemesis) > 0
            && (creature.GetPower<NemesisPower>() is not
                    { } power
                || !gaveLastRound(power));
        yield return new ChangePower(actor, intangible, (gives ? 1 : 0) - (held > 0 ? 1 : 0))
        {
            Applier = gives ? actor : null,
        };
    }
}

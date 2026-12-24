using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     Counts the HP a creature has lost this turn, for an effect that caps the turn's total, such as
///     Beating Remnant. The count is one of the creature's power amounts, so each branch of the
///     forecast keeps its own.
/// </summary>
public sealed class TurnLossCounter : IEffectReader, IReactiveReader
{
    private readonly Func<CreatureState, bool> counts;
    private readonly string key;
    private readonly RoundStep[] resets;

    /// <summary>
    ///     Creates a counter that holds its count under <paramref name="key"/> on each creature that
    ///     <paramref name="counts"/> picks, and starts again from zero at each of
    ///     <paramref name="resets"/>.
    /// </summary>
    public TurnLossCounter(string key, Func<CreatureState, bool> counts, params RoundStep[] resets)
    {
        this.key = key;
        this.counts = counts;
        this.resets = resets;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        int count = ledger[actor].PowerAmount(key);
        return count != 0 && resets.Contains(step) ? [new ChangePower(actor, key, -count)] : [];
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        // The game leaves out the hit that kills, which matters to one who comes back.
        return change is HitLanded
            {
                HpLost: > 0,
            } hit
            && ledger[hit.Creature] is
            {
                IsAlive: true,
            } target
            && counts(target)
                ? [new ChangePower(hit.Creature, key, hit.HpLost)]
                : [];
    }
}

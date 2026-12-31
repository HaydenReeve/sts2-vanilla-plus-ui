using System.Collections.Generic;

using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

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
///     The game has a debuff skip a turn when a player gains it in the enemies' turn, and notes so on
///     the power. A power that only the forecast has given has its note in the ledger.
/// </summary>
internal sealed class NewDebuffReader : IReactiveReader
{
    private static readonly HashSet<string> debuffs =
    [
        PowerKeys.Of<WeakPower>(), PowerKeys.Of<VulnerablePower>(), PowerKeys.Of<FrailPower>(),
    ];

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is PowerChanged given
            && debuffs.Contains(given.PowerId)
            && step.IsTurnOf(Side.Enemy)
            && ledger[given.Creature] is
            {
                Side: Side.Player,
            } player
            && player.PowerAmount(given.PowerId) == given.Delta
                ? [new ChangePower(given.Creature, SkipOf(given.PowerId), 1)]
                : [];
    }

    /// <summary>
    ///     Returns the ledger's key for whether <paramref name="power"/> skips a turn.
    /// </summary>
    public static string SkipOf(string power)
    {
        return PowerKeys.Note(PowerKeys.ModelOf(power), "_skipNextDurationTick");
    }
}

using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts block clearing at the start of each side's turn, unless something of the game's own,
///     such as Barricade or Blur, retains it.
/// </summary>
internal sealed class BlockClearReader : IEffectReader
{
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    /// <summary>Creates a reader for one forecast.</summary>
    public BlockClearReader(CreatureMap map, LedgerListeners listeners)
    {
        this.map = map;
        this.listeners = listeners;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState creature = ledger[actor];
        RoundStep clearStep = creature.Side == Side.Enemy ? RoundStep.EnemyBlockClear : RoundStep.PlayerBlockClear;
        if (step != clearStep || creature.Block == 0)
            return [];

        return KeeperOf(map[actor], ledger) switch
        {
            null => [new ClearBlock(actor)],
            // Sturdy Clamp keeps only part of the block, and only when nothing before it keeps the whole.
            SturdyClamp clamp => [new ClearBlock(actor, clamp.DynamicVars.Block.IntValue)],
            _ => [],
        };
    }

    /// <summary>
    ///     Returns the first thing that keeps the block of <paramref name="owner"/>.
    /// </summary>
    private AbstractModel? KeeperOf(Creature owner, Ledger ledger)
    {
        return listeners
            .For(ledger)
            .Combat.IterateHookListeners()
            .Where(LedgerListeners.IsFromGame)
            .FirstOrDefault(l => !l.ShouldClearBlock(owner));
    }
}

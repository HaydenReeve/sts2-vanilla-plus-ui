using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Creatures;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts block clearing at the start of each side's turn, unless something of the game's own,
///     such as Barricade or Blur, retains it.
/// </summary>
internal sealed class BlockClearReader : IEffectReader
{
    private readonly CreatureMap map;

    public BlockClearReader(CreatureMap map)
    {
        this.map = map;
    }

    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState creature = ledger[actor];
        RoundStep clearStep = creature.Side == Side.Enemy ? RoundStep.EnemyBlockClear : RoundStep.PlayerBlockClear;
        if (step != clearStep
            || creature.Block == 0
            || map[actor].CombatState is not
                { } combat)
            return [];

        Creature owner = map[actor];
        bool clears = combat
            .IterateHookListeners()
            .Where(ListenerDispatch.IsFromGame)
            .All(l => l.ShouldClearBlock(owner));
        return clears ? [new ClearBlock(actor)] : [];
    }
}

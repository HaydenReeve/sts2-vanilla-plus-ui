using System.Collections.Generic;
using MegaCrit.Sts2.Core.Hooks;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers
{
    /// <summary>
    /// Forecasts block clearing at the start of each side's turn, unless the game's hooks say something,
    /// such as Barricade or Blur, retains it.
    /// </summary>
    internal sealed class BlockClearReader : IEffectReader
    {
        private readonly CreatureMap _map;

        public BlockClearReader(CreatureMap map)
        {
            _map = map;
        }

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            CreatureState creature = ledger[actor];
            RoundStep clearStep = creature.Side == Side.Enemy ? RoundStep.EnemyBlockClear : RoundStep.PlayerBlockClear;
            if (step != clearStep || creature.Block == 0 || _map[actor].CombatState is not { } combat)
            {
                return [];
            }

            return Hook.ShouldClearBlock(combat, _map[actor], out _) ? [new ClearBlock(actor)] : [];
        }
    }
}

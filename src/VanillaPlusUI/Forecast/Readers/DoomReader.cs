using System.Collections.Generic;
using MegaCrit.Sts2.Core.Models.Powers;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers
{
    /// <summary>
    /// Forecasts Doom, which kills its owner when the owner's HP is at or below the Doom amount: at the end of
    /// the enemies' turn for enemies, and after the players' turn ends for players.
    /// </summary>
    internal sealed class DoomReader : IEffectReader
    {
        private static readonly string Doom = PowerKeys.Of<DoomPower>();

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            CreatureState owner = ledger[actor];
            RoundStep doomStep = owner.Side == Side.Enemy ? RoundStep.EnemyTurnEnd : RoundStep.PlayerAfterTurnEnd;
            return step == doomStep && owner.IsAlive && LethalCountdown.DoomKills(owner.Hp, owner.PowerAmount(Doom))
                ? [new Kill(actor)]
                : [];
        }
    }
}

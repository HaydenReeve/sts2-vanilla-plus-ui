using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Models.Powers;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers
{
    /// <summary>
    /// Forecasts Doom, which kills its owner when the owner's HP is at or below the Doom amount: at the end of
    /// the enemies' turn for enemies, and after the players' turn ends for players. Doom triggers only for a
    /// creature whose side is ending its turn, so a doomed summon dies only when a doomed player on its side
    /// triggers Doom for the whole side.
    /// </summary>
    internal sealed class DoomReader : IEffectReader
    {
        private static readonly string Doom = PowerKeys.Of<DoomPower>();

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            CreatureState owner = ledger[actor];
            RoundStep doomStep = owner.Side == Side.Enemy ? RoundStep.EnemyTurnEnd : RoundStep.PlayerAfterTurnEnd;
            bool triggers = owner.OwnerId is null || ledger.Alive(owner.Side).Any(c => c.OwnerId is null && Doomed(c));
            return step == doomStep && owner.IsAlive && Doomed(owner) && triggers ? [new Kill(actor)] : [];
        }

        private static bool Doomed(CreatureState creature) => LethalCountdown.DoomKills(creature.Hp, creature.PowerAmount(Doom));
    }
}

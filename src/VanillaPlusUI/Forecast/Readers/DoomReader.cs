using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts Doom, which kills its owner when the owner's HP is at or below the Doom amount: at
///     the end of the enemies' turn for enemies, and after the players' turn ends for players. Doom
///     triggers only for a creature whose side is ending its turn, so a doomed summon dies only when a
///     doomed player on its side triggers Doom for the whole side. Each enemy it kills heals the
///     players with a Book Repair Knife, unless that enemy is a minion.
/// </summary>
internal sealed class DoomReader : IEffectReader
{
    private static readonly string doom = PowerKeys.Of<DoomPower>();

    private readonly ICombatState combat;
    private readonly CreatureMap map;

    public DoomReader(ICombatState combat, CreatureMap map)
    {
        this.combat = combat;
        this.map = map;
    }

    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState owner = ledger[actor];
        RoundStep doomStep = owner.Side == Side.Enemy ? RoundStep.EnemyTurnEnd : RoundStep.PlayerAfterTurnEnd;
        bool triggers = owner.OwnerId is null || ledger.Alive(owner.Side).Any(c => c.OwnerId is null && Doomed(c));
        return step == doomStep && owner.IsAlive && Doomed(owner) && triggers
            ? [new Kill(actor, doom), .. Heals(owner)]
            : [];
    }

    private IEnumerable<Heal> Heals(CreatureState doomed)
    {
        return doomed.Side == Side.Enemy && map[doomed.Id].Powers.All(p => p.ShouldOwnerDeathTriggerFatal())
            ? combat
                .IterateHookListeners()
                .OfType<BookRepairKnife>()
                .Select(r => new Heal(CreatureMap.IdOf(r.Owner.Creature), r.DynamicVars.Heal.IntValue, r.Id.ToString()))
            : [];
    }

    private static bool Doomed(CreatureState creature)
    {
        return LethalCountdown.DoomKills(creature.Hp, creature.PowerAmount(doom));
    }
}

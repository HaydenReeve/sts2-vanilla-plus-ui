using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts what follows a death: the last primary enemy takes its secondary enemies with it. A
///     card isn't previewed when it kills a creature and something prevents the death or keeps the
///     creature in the fight.
/// </summary>
internal sealed class DeathReader : IReactiveReader
{
    private static readonly string[] hooks =
    [
        nameof(AbstractModel.BeforeDeath), nameof(AbstractModel.ShouldDie), nameof(AbstractModel.ShouldDieLate),
        nameof(AbstractModel.ShouldStopCombatFromEnding),
    ];

    private readonly string? card;
    private readonly ICombatState combat;
    private readonly CreatureMap map;
    private readonly IRunState run;

    /// <summary>
    ///     Creates a reader. <paramref name="card"/> names the card being previewed, if there is one.
    /// </summary>
    public DeathReader(string? card, IRunState run, ICombatState combat, CreatureMap map)
    {
        this.card = card;
        this.run = run;
        this.combat = combat;
        this.map = map;
    }

    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        if (change is not Died died)
            return [];

        Creature creature = map[died.Creature];
        if (card is not null
            && ((step == RoundStep.CardPlay && IsAnswered(creature)) || !Hook.ShouldDie(run, combat, creature, out _)))
            return [new NotPreviewed(card)];

        List<CreatureId> others = ledger.Alive(Side.Enemy).Select(e => e.Id).ToList();
        return creature.IsPrimaryEnemy && others.All(o => map[o].IsSecondaryEnemy)
            ? others.Select(o => new Kill(o))
            : [];
    }

    private bool IsAnswered(Creature creature)
    {
        return run.IterateHookListeners(combat).Any(l => ModelCode.ReactionsOf(l.GetType()).Keys.Any(hooks.Contains))
            || !Hook.ShouldCreatureBeRemovedFromCombatAfterDeath(combat, creature)
            || creature.Powers.Any(p => ModelCode.ReactionsOf(p.GetType()).ContainsKey(nameof(PowerModel.AfterRemoved))
            );
    }
}

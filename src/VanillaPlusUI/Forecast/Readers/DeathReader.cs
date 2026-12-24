using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts what follows a death: the last primary enemy takes its secondary enemies with it, and
///     what a creature keeps on others ends with it. A card isn't previewed when it kills a creature
///     and something else answers the death or prevents it.
/// </summary>
internal sealed class DeathReader : IReactiveReader
{
    private static readonly string[] hooks =
    [
        nameof(AbstractModel.BeforeDeath), nameof(AbstractModel.ShouldDie), nameof(AbstractModel.ShouldDieLate),
        nameof(AbstractModel.AfterDeath), nameof(AbstractModel.ShouldStopCombatFromEnding),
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
        // Osty's death in the enemies' turn changes nothing more.
        bool decides = card is not null && (step == RoundStep.CardPlay || creature.Side == CombatSide.Enemy);
        if (decides && (IsAnswered(creature) || !Hook.ShouldDie(run, combat, creature, out _)))
            return [new NotPreviewed(card!)];

        // The forecast knows what these do to HP, so it takes them off itself.
        IEnumerable<ForecastEffect> lifted = combat
            .Creatures.SelectMany(c => c.Powers)
            .Where(p => p is ConstrictPower or MagicBombPower && p.Applier == creature)
            .Select(p => new ChangePower(CreatureMap.IdOf(p.Owner), PowerKeys.Of(p), -p.Amount));
        List<CreatureId> others = ledger.Alive(Side.Enemy).Select(e => e.Id).ToList();
        return creature.IsPrimaryEnemy && others.All(o => map[o].IsSecondaryEnemy)
            ? lifted.Concat(others.Select(o => new Kill(o)))
            : lifted;
    }

    private bool IsAnswered(Creature creature)
    {
        return run.IterateHookListeners(combat).Any(l => ModelCode.ReactionsOf(l.GetType()).Keys.Any(hooks.Contains))
            || !Hook.ShouldCreatureBeRemovedFromCombatAfterDeath(combat, creature)
            || creature.Powers.Any(p => ModelCode.ReactionsOf(p.GetType()).ContainsKey(nameof(PowerModel.AfterRemoved))
            );
    }
}

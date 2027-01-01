using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts what follows a death, from the code of whatever answers it. Something can bring the
///     creature back, as Fairy in a Bottle does. Otherwise a player takes their Osty with them, and
///     the last primary enemy takes its secondary enemies. A card isn't previewed when it kills a
///     creature and something acts before the death, prevents it, or keeps the creature in the fight.
/// </summary>
internal sealed class DeathReader : IReactiveReader
{
    /// <summary>
    ///     The hooks that prevent a death, in the order the game asks them.
    /// </summary>
    private static readonly string[] saves = [nameof(AbstractModel.ShouldDie), nameof(AbstractModel.ShouldDieLate)];

    private static readonly OverrideFinder potionAnswers = new(
        typeof(AbstractModel).Assembly,
        [nameof(AbstractModel.BeforePotionUsed), nameof(AbstractModel.AfterPotionUsed)],
        UnreadEffects.ChangesHpOrBlock
    );

    private readonly string? card;
    private readonly FightCode code;
    private readonly ICombatState combat;
    private readonly CreatureMap map;
    private readonly ReactionReader reactions;
    private readonly IRunState run;
    private readonly IReadOnlyList<(string Hook, AbstractModel Model, Creature Holder)> savers;

    /// <summary>
    ///     Creates a reader. <paramref name="card"/> names the card being previewed, if there is one.
    /// </summary>
    public DeathReader(
        string? card,
        IRunState run,
        ICombatState combat,
        CreatureMap map,
        FightCode code,
        ReactionReader reactions
    )
    {
        this.card = card;
        this.run = run;
        this.combat = combat;
        this.map = map;
        this.code = code;
        this.reactions = reactions;
        savers = saves
            .SelectMany(h =>
                reactions.Held.Where(l => ModelCode.Answers(l.Model.GetType(), h)).Select(l => (h, l.Model, l.Holder))
            )
            .ToList();
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        if (change is not Died died)
            return [];

        if (step != RoundStep.CardPlay)
            return [new Deferred(l => Follow(died, step, l))];

        return IsAnswered(map[died.Creature])
            || SaverOf(died, step, ledger, out AbstractModel? doubt) is not null
            || doubt is not null
                ? [new NotPreviewed(card!)]
                : [.. reactions.BeforeDeathInACard(died.Creature, ledger), .. Follow(died, step, ledger)];
    }

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        potionAnswers.Matches(type);
    }

    /// <summary>
    ///     Returns the first thing that prevents the death. <paramref name="doubt"/> names one that might
    ///     have, whose code can't be read.
    /// </summary>
    private (AbstractModel Model, Creature Holder)? SaverOf(
        Died died,
        RoundStep step,
        Ledger ledger,
        out AbstractModel? doubt
    )
    {
        doubt = null;

        foreach ((string hook, AbstractModel model, Creature holder) in died.Forced ? [] : savers)
        {
            if (!MayAct(model, holder, map[died.Creature], ledger))
                continue;

            object? dies = code.Ask(model, hook, [map[died.Creature]], step, ledger);
            if (dies is 0)
                return (model, holder);

            if (dies is not 1 || DecidesLate(model, map[died.Creature], step, ledger))
                doubt = model;
        }

        return null;
    }

    /// <summary>
    ///     Whether <paramref name="model"/>, which another mod adds, does something before the game asks
    ///     it about the death of <paramref name="creature"/>, which may change what it says.
    /// </summary>
    private bool DecidesLate(AbstractModel model, Creature creature, RoundStep step, Ledger ledger)
    {
        const string hook = nameof(AbstractModel.BeforeDeath);
        return !LedgerListeners.IsFromGame(model)
            && ModelCode.Answers(model.GetType(), hook)
            && code.React(
                    model,
                    hook,
                    step,
                    new Dictionary<string, object?> { ["creature"] = creature },
                    ledger,
                    _ => [new LeaveOut(CreatureMap.IdOf(creature), model.Id.ToString())]
                )
                .Count
            > 0;
    }

    /// <summary>
    ///     Returns what comes of a death. Only other mods are asked what they do before it, because
    ///     nothing of the game's own changes HP or block then.
    /// </summary>
    private IReadOnlyList<ForecastEffect> Follow(Died died, RoundStep step, Ledger ledger)
    {
        Creature creature = map[died.Creature];
        List<ForecastEffect> effects = [];
        (AbstractModel Model, Creature Holder)? saver = SaverOf(died, step, ledger, out AbstractModel? doubt);

        if (doubt is not null)
        {
            effects.Add(new LeaveOut(died.Creature, doubt.Id.ToString()));
            effects.AddRange(reactions.Unknown(doubt, nameof(AbstractModel.AfterPreventingDeath), step, ledger));
        }

        IReadOnlyList<(AbstractModel Model, Creature)> answering = reactions.OnDeath(ledger).ToList();
        effects.AddRange(
            Answers(answering.Where(l => !LedgerListeners.IsFromGame(l.Model)), nameof(AbstractModel.BeforeDeath))
        );
        effects.AddRange(Answers(answering, nameof(AbstractModel.AfterDeath)));

        if (saver is
            { } found)
        {
            List<(AbstractModel, Creature)> asked = found.Model is PotionModel
                ? reactions.Held.Where(l => potionAnswers.Matches(l.Model.GetType())).ToList()
                : [];
            effects.AddRange(Answers(asked, nameof(AbstractModel.BeforePotionUsed)));
            effects.AddRange(Answers([found], nameof(AbstractModel.AfterPreventingDeath)));
            effects.AddRange(Answers(asked, nameof(AbstractModel.AfterPotionUsed)));
        }
        else
        {
            effects.AddRange(reactions.OnLoss(creature, step, ledger));
            effects.AddRange(Others(creature, ledger).Select(o => new Kill(o, null, died.Forced)));
        }

        return effects;

        IEnumerable<ForecastEffect> Answers(IEnumerable<(AbstractModel, Creature)> listeners, string hook)
        {
            return reactions.Answers(
                listeners,
                hook,
                died.Creature,
                step,
                new Dictionary<string, object?>
                {
                    ["creature"] = creature,
                    ["target"] = creature,
                    ["wasRemovalPrevented"] = saver is null ? 0 : 1,
                    ["potion"] = saver?.Model,
                }
            );
        }
    }

    /// <summary>
    ///     Whether <paramref name="model"/> can still save <paramref name="creature"/>: its holder lives
    ///     or is the one dying, and hasn't used it up.
    /// </summary>
    private static bool MayAct(AbstractModel model, Creature holder, Creature creature, Ledger ledger)
    {
        CreatureState state = ledger[CreatureMap.IdOf(holder)];
        return (state.IsAlive || holder == creature)
            && (model is not PotionModel potion || state.PowerAmount(FightVocabulary.Used(potion).PowerId) == 0);
    }

    /// <summary>
    ///     Returns the creatures that die because <paramref name="creature"/> did.
    /// </summary>
    private IEnumerable<CreatureId> Others(Creature creature, Ledger ledger)
    {
        if (creature.Player?.Osty is
            { } osty)
            return [CreatureMap.IdOf(osty)];

        List<CreatureId> others = ledger.Alive(Side.Enemy).Select(e => e.Id).ToList();
        return creature.IsPrimaryEnemy && others.All(o => map[o].IsSecondaryEnemy) ? others : [];
    }

    private bool IsAnswered(Creature creature)
    {
        return run
                .IterateHookListeners(combat)
                .Any(l => ModelCode
                    .ReactionsOf(l.GetType())
                    .ContainsKey(nameof(AbstractModel.ShouldStopCombatFromEnding))
                )
            || !Hook.ShouldCreatureBeRemovedFromCombatAfterDeath(combat, creature)
            || creature.Powers.Any(p => ModelCode.ReactionsOf(p.GetType()).ContainsKey(nameof(PowerModel.AfterRemoved))
            );
    }
}

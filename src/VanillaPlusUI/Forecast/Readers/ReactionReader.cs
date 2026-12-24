using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts what a power, a relic, or a monster does when a creature is hit and lives, from its
///     own code, and what it does when <see cref="DeathReader"/> asks. That covers every enemy that
///     Poison or an orb stuns before it acts, and every one that a death makes stronger. The readers
///     for one power leave nothing of it here. Where the code can't be read, anything in the fight may
///     change, so every creature is marked.
/// </summary>
internal sealed class ReactionReader : IEffectReader, IReactiveReader
{
    private static readonly OverrideFinder deaths = new(
        typeof(AbstractModel).Assembly,
        [nameof(AbstractModel.AfterDeath)],
        m => m.DeclaringType == typeof(CreatureCmd)
            || m.DeclaringType == typeof(PowerCmd)
            || m.Name is nameof(MonsterModel.SetMoveImmediate) or nameof(AbstractModel.AssertMutable)
    );

    private static readonly OverrideFinder hits = new(
        typeof(AbstractModel).Assembly,
        [
            nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterDamageGiven),
            nameof(AbstractModel.AfterDamageReceived),
        ],
        m => UnreadEffects.ChangesHpOrBlock(m)
            || m.Name is nameof(CreatureCmd.Stun) or nameof(MonsterModel.SetMoveImmediate)
    );

    private readonly string? card;
    private readonly FightCode code;
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onDeath;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onHit;
    private readonly PlayerTurns turns;

    /// <summary>
    ///     Everything that acts for a creature as the round begins.
    /// </summary>
    public IReadOnlyList<(AbstractModel Model, Creature Holder)> Held { get; }

    /// <summary>
    ///     Creates a reader. <paramref name="card"/> names the card being previewed, if there is one, and
    ///     that card's own code already covers what answers its hits.
    /// </summary>
    public ReactionReader(
        string? card,
        ICombatState combat,
        CreatureMap map,
        LedgerListeners listeners,
        FightCode code,
        PlayerTurns turns
    )
    {
        this.listeners = listeners;
        this.card = card;
        this.turns = turns;
        this.map = map;
        this.code = code;
        Held = combat
            .IterateHookListeners()
            .Select(l => (l, FightCode.HolderOf(l)))
            .Where(l => l.Item2 is not null)
            .Select(l => (l.l, l.Item2!))
            .ToList();
        onDeath = Held.Where(l => deaths.Matches(l.Model.GetType())).ToList();
        onHit = Held.Where(l => AnswersHits(l.Model.GetType())).ToList();
    }

    /// <summary>
    ///     Returns what the models here do as a side's turn starts, which is how one that acts once a turn
    ///     gets ready again.
    /// </summary>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        return step is RoundStep.EnemyTurnStartBefore or RoundStep.PlayerTurnStartBefore
            ? Answers(
                onHit.Concat(onDeath).Where(l => l.Holder == map[actor]),
                nameof(AbstractModel.BeforeSideTurnStart),
                null,
                step,
                new Dictionary<string, object?>
                {
                    ["side"] = (int)SideAt(step), ["participants"] = turns.At(step).ToArray<object?>(),
                }
            )
            : [];
    }

    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change switch
        {
            HitLanded hit when step != RoundStep.CardPlay => AnswerHit(hit, step, ledger),
            _ => [],
        };
    }

    /// <summary>
    ///     Returns what does something when a creature dies.
    /// </summary>
    public IEnumerable<(AbstractModel Model, Creature Holder)> OnDeath(Ledger ledger)
    {
        return onDeath.Concat(Gained(deaths.Matches, ledger));
    }

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        deaths.Matches(type);
        hits.Matches(type);
    }

    private static bool AnswersHits(Type type)
    {
        return hits.Matches(type) && !ModelCode.IsForecast(type);
    }

    /// <summary>
    ///     Returns the powers creatures have gained in the round whose type <paramref name="answers"/>.
    /// </summary>
    private IEnumerable<(AbstractModel Model, Creature Holder)> Gained(Func<Type, bool> answers, Ledger ledger)
    {
        return ledger
            .Creatures.SelectMany(c => listeners.Gained(c, answers).Select(p => ((AbstractModel)p, map[c.Id])));
    }

    private IEnumerable<ForecastEffect> AnswerHit(HitLanded hit, RoundStep step, Ledger ledger)
    {
        CreatureState state = ledger[hit.Creature];
        if (state.PowerAmount(FightVocabulary.UNKNOWN_BLOCK) > 0 && !hit.Flags.HasFlag(DamageFlags.Unblockable))
            yield return new LeaveOut(hit.Creature, map[hit.Creature].ModelId.ToString());

        List<(AbstractModel, Creature)> answering = [.. onHit, .. Gained(AnswersHits, ledger)];
        if (answering.Count == 0)
            yield break;

        Creature target = map[hit.Creature];
        Creature? dealer = hit.Dealer is
            { } id
            ? map[id]
            : null;
        ValueProp props = GameDamageStages.Props(hit.Flags);
        Dictionary<string, object?> arguments = new()
        {
            ["target"] = target,
            ["breaker"] = dealer,
            ["dealer"] = dealer,
            ["cardSource"] = null,
            ["props"] = (int)props,
            ["result"] = new DamageResult(target, props)
            {
                BlockedDamage = hit.Blocked, UnblockedDamage = hit.HpLost,
            },
        };

        if (hit.Blocked > 0 && state.Block == 0)
        {
            foreach (ForecastEffect effect in Answers(
                         answering,
                         nameof(AbstractModel.AfterBlockBroken),
                         null,
                         step,
                         arguments
                     ))
                yield return effect;
        }

        // A monster that Thorns kills keeps its powers until its move is over.
        foreach (ForecastEffect effect in Answers(
                     answering,
                     nameof(AbstractModel.AfterDamageGiven),
                     hit.Dealer,
                     step,
                     arguments
                 ))
            yield return effect;

        if (!state.IsAlive)
            yield break;

        foreach (ForecastEffect effect in Answers(
                     answering,
                     nameof(AbstractModel.AfterDamageReceived),
                     null,
                     step,
                     arguments
                 ))
            yield return effect;
    }

    /// <summary>
    ///     Returns what each listener does once the ones before it are done. The dead answer nothing,
    ///     apart from <paramref name="dead"/>, who may answer what killed them.
    /// </summary>
    public IEnumerable<ForecastEffect> Answers(
        IEnumerable<(AbstractModel Model, Creature Holder)> listeners,
        string hook,
        CreatureId? dead,
        RoundStep step,
        IReadOnlyDictionary<string, object?> arguments
    )
    {
        return listeners
            .Where(l => ModelCode.Answers(l.Model.GetType(), hook))
            .Select(l => new Deferred(ledger =>
                    {
                        CreatureId holder = CreatureMap.IdOf(l.Holder);
                        if (!ledger[holder].IsAlive && holder != dead)
                            return [];

                        if (l.Model is PowerModel power && ledger[holder].PowerAmount(PowerKeys.Of(power)) == 0)
                            return [];

                        return code.React(l.Model, hook, l.Holder, SideAt(step), arguments, ledger)
                            ?? Unknown(l.Model, step, ledger);
                    }
                )
            );
    }

    public static CombatSide SideAt(RoundStep step)
    {
        return step is >= RoundStep.EnemyTurnStartBefore and < RoundStep.PlayerTurnStartBefore
            ? CombatSide.Enemy
            : CombatSide.Player;
    }

    private IReadOnlyList<ForecastEffect> Unknown(AbstractModel listener, RoundStep step, Ledger ledger)
    {
        return step == RoundStep.CardPlay
            ? [new NotPreviewed(card!)]
            : ledger.Creatures.Select(c => new LeaveOut(c.Id, listener.Id.ToString())).ToList();
    }
}

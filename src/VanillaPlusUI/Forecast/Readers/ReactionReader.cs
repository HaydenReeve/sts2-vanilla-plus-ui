using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts what a power, a relic, or a monster does when a creature is hit and lives, from its
///     own code, and what it does when <see cref="DeathReader"/> asks. That covers every enemy that
///     Poison or an orb stuns before it acts, and every one that a death makes stronger. It does the
///     same for a power that the round or a card gives or changes. It also covers whatever gives
///     one at a turn boundary or for a hit, while something in the fight answers that. The readers
///     for one power don't leave anything of it here. Where the code can't be read, anything in the
///     fight may change, so every creature is marked, or the card is refused.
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

    /// <summary>
    ///     What the game runs at each step for everything in the fight.
    /// </summary>
    private static readonly IReadOnlyList<(RoundStep Step, string Hook)> turnHooks =
    [
        (RoundStep.PlayerTurnEndVeryEarly, nameof(AbstractModel.BeforeSideTurnEndVeryEarly)),
        (RoundStep.PlayerTurnEndEarly, nameof(AbstractModel.BeforeSideTurnEndEarly)),
        (RoundStep.PlayerTurnEnd, nameof(AbstractModel.BeforeSideTurnEnd)),
        (RoundStep.PlayerAfterTurnEnd, nameof(AbstractModel.AfterSideTurnEnd)),
        (RoundStep.PlayerAfterTurnEndLate, nameof(AbstractModel.AfterSideTurnEndLate)),
        (RoundStep.EnemyTurnStartBefore, nameof(AbstractModel.BeforeSideTurnStart)),
        (RoundStep.EnemyBlockClear, nameof(AbstractModel.AfterBlockCleared)),
        (RoundStep.EnemyTurnStart, nameof(AbstractModel.AfterSideTurnStart)),
        (RoundStep.EnemyTurnStart, nameof(AbstractModel.AfterSideTurnStartLate)),
        (RoundStep.EnemyTurnEndVeryEarly, nameof(AbstractModel.BeforeSideTurnEndVeryEarly)),
        (RoundStep.EnemyTurnEndEarly, nameof(AbstractModel.BeforeSideTurnEndEarly)),
        (RoundStep.EnemyTurnEnd, nameof(AbstractModel.BeforeSideTurnEnd)),
        (RoundStep.EnemyAfterTurnEnd, nameof(AbstractModel.AfterSideTurnEnd)),
        (RoundStep.EnemyAfterTurnEnd, nameof(AbstractModel.AfterSideTurnEndLate)),
        (RoundStep.PlayerTurnStartBefore, nameof(AbstractModel.BeforeSideTurnStart)),
        (RoundStep.PlayerBlockCleared, nameof(AbstractModel.AfterBlockCleared)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.AfterEnergyReset)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.AfterEnergyResetLate)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.BeforeHandDraw)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.BeforeHandDrawLate)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.AfterPlayerTurnStartEarly)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.AfterPlayerTurnStart)),
        (RoundStep.PlayerSetUp, nameof(AbstractModel.AfterPlayerTurnStartLate)),
        (RoundStep.PlayerTurnStart, nameof(AbstractModel.AfterSideTurnStart)),
        (RoundStep.PlayerTurnStart, nameof(AbstractModel.AfterSideTurnStartLate)),
    ];

    private static readonly OverrideFinder turnGifts = new(typeof(AbstractModel).Assembly, TurnHooks, GivesPower);

    private static readonly OverrideFinder hitGifts = new(
        typeof(AbstractModel).Assembly,
        [
            nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterDamageGiven),
            nameof(AbstractModel.AfterDamageReceived),
        ],
        GivesPower
    );

    private static readonly OverrideFinder powers = new(
        typeof(AbstractModel).Assembly,
        [nameof(AbstractModel.BeforePowerAmountChanged), nameof(AbstractModel.AfterPowerAmountChanged)],
        m => UnreadEffects.ChangesHpOrBlock(m)
            || m.DeclaringType == typeof(PowerCmd)
            || m.Name is nameof(CreatureCmd.Stun) or nameof(MonsterModel.SetMoveImmediate)
    );

    /// <summary>
    ///     What the game runs right before a hit lands, or tells only those that changed its
    ///     damage.
    /// </summary>
    private static readonly string[] beforeHit =
    [
        nameof(AbstractModel.AfterModifyingDamageAmount), nameof(AbstractModel.AfterModifyingHpLostBeforeOsty),
        nameof(AbstractModel.AfterModifyingHpLostAfterOsty), nameof(AbstractModel.BeforeDamageReceived),
    ];

    private static readonly string[] afterHit =
    [
        nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterCurrentHpChanged),
        nameof(AbstractModel.AfterDamageGiven), nameof(AbstractModel.AfterDamageReceived),
        nameof(AbstractModel.AfterDamageReceivedLate),
    ];

    /// <summary>
    ///     What the game runs right before a creature gains block, or tells only those that changed
    ///     it.
    /// </summary>
    private static readonly string[] beforeBlock =
    [
        nameof(AbstractModel.BeforeBlockGained), nameof(AbstractModel.AfterModifyingBlockAmount),
    ];

    /// <summary>
    ///     Everything that the game may run while an answer to the card's powers changes the fight.
    /// </summary>
    private static readonly string[] answerHooks =
    [
        .. beforeHit, .. afterHit, .. beforeBlock, nameof(AbstractModel.AfterBlockGained),
        nameof(AbstractModel.AfterPowerAmountChanged),
    ];

    private readonly string? card;
    private readonly FightCode code;
    private readonly ICombatState combat;
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onDeath;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onHit;

    /// <summary>
    ///     What answers a hit, with what gives a power for one.
    /// </summary>
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onHitWithGifts;

    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onPower;
    private readonly PlayerTurns turns;

    /// <summary>
    ///     Everything that may do something for a hit or for block while a card is played, or
    ///     <see langword="null"/> until something other than the card itself deals or gives any.
    /// </summary>
    private IReadOnlyList<(AbstractModel Model, Creature Holder)>? duringCard;

    /// <summary>
    ///     The hooks at a turn boundary that the readers follow for the powers they give.
    /// </summary>
    public static IEnumerable<string> TurnHooks => turnHooks.Select(h => h.Hook).Distinct();

    /// <summary>
    ///     Everything that acts for a creature as the round begins.
    /// </summary>
    public IReadOnlyList<(AbstractModel Model, Creature Holder)> Held { get; }

    /// <summary>
    ///     Creates a reader. <paramref name="card"/> names the card being previewed, if there is one, and
    ///     that card's own code already covers what answers its own hits and block.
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
        this.combat = combat;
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
        onHitWithGifts = Held.Where(l => AnswersHits(l.Model.GetType()) || GivesForHits(l.Model.GetType())).ToList();
        onPower = Held.Where(l => AnswersPowers(l.Model.GetType())).ToList();
    }

    /// <summary>
    ///     Returns what the models here do as a side's turn starts, and what the powers gained in
    ///     the round give at <paramref name="step"/>. The start of a turn is how a model that acts
    ///     once a turn gets ready again.
    /// </summary>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        IEnumerable<ForecastEffect> ready = step is RoundStep.EnemyTurnStartBefore or RoundStep.PlayerTurnStartBefore
            ? AtTurn(
                onHit.Concat(onDeath).Where(l => l.Holder == map[actor]),
                nameof(AbstractModel.BeforeSideTurnStart),
                step
            )
            : [];
        if (!OnPower(ledger).Any())
            return ready;

        List<(AbstractModel, Creature)> gained = listeners
            .Gained(ledger[actor], TakesPartInPowers)
            .Select(p => ((AbstractModel)p, map[actor]))
            .ToList();
        return ready.Concat(turnHooks.Where(h => h.Step == step).SelectMany(h => AtTurn(gained, h.Hook, step)));
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change switch
        {
            HitLanded hit when step != RoundStep.CardPlay => AnswerHit(hit, step, ledger),
            // The card's own code covers what answers its own hits and block.
            HitLanded hit when hit.Source != card => AnswerHitDuringCard(hit, ledger),
            BlockGained gained when step == RoundStep.CardPlay && gained.Source != card => AnswerBlock(gained, ledger),
            PowerChanged
            {
                Removed: false,
            } changed when !PowerKeys.IsNote(changed.PowerId) => AnswerPower(changed, step, ledger),
            _ => [],
        };
    }

    /// <summary>
    ///     Returns the powers that <paramref name="model"/> gives at a turn boundary, which matter while
    ///     something in the fight answers them. One that gives a power for a hit, or answers one, may take
    ///     itself away there.
    /// </summary>
    public IEnumerable<OwnedEffect> Gifts(AbstractModel model)
    {
        if (!TakesPartInPowers(model.GetType())
            || FightCode.HolderOf(model) is not
                { } holder)
            return [];

        // Read runs this one for whatever answers a hit or a death.
        bool isReady = onHit.Concat(onDeath).Any(l => l.Model == model);
        return turnHooks
            .Where(h => ModelCode.Answers(model.GetType(), h.Hook)
                && !(isReady && h.Hook == nameof(AbstractModel.BeforeSideTurnStart))
            )
            .Select(h => new OwnedEffect(
                    h.Step,
                    CreatureMap.IdOf(holder),
                    ledger => OnPower(ledger).Any() ? AtTurn([(model, holder)], h.Hook, h.Step).ToList() : []
                )
            );
    }

    /// <summary>
    ///     Returns what <paramref name="acting"/> do in a hook that the game runs at
    ///     <paramref name="step"/>, once for the whole side, or once for each creature on it.
    /// </summary>
    private IEnumerable<ForecastEffect> AtTurn(
        IEnumerable<(AbstractModel, Creature)> acting,
        string hook,
        RoundStep step
    )
    {
        IReadOnlyList<Creature> side = turns.At(step);
        return side
            .Take(hook.Contains("Side", StringComparison.Ordinal) ? 1 : side.Count)
            .SelectMany(c => Answers(
                    acting,
                    hook,
                    null,
                    step,
                    new Dictionary<string, object?>
                    {
                        ["side"] = (int)SideAt(step),
                        ["participants"] = side.ToArray<object?>(),
                        ["combatState"] = combat,
                        ["creature"] = c,
                        ["player"] = c.Player,
                    }
                )
            );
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
        hitGifts.Matches(type);
        turnGifts.Matches(type);
        powers.Matches(type);
    }

    private static bool AnswersHits(Type type)
    {
        return hits.Matches(type) && !ModelCode.IsForecast(type);
    }

    private static bool GivesForHits(Type type)
    {
        return hitGifts.Matches(type) && !ModelCode.IsForecast(type);
    }

    private static bool TakesPartInPowers(Type type)
    {
        return (turnGifts.Matches(type) && !ModelCode.IsForecast(type)) || GivesForHits(type) || AnswersPowers(type);
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> may do something to the round when a power changes.
    ///     One that gives another power for a time does it along with its own change.
    /// </summary>
    public static bool AnswersPowers(Type type)
    {
        return powers.Matches(type) && !ModelCode.IsForecast(type) && !type.IsAssignableTo(typeof(ITemporaryPower));
    }

    /// <summary>
    ///     Whether this follows what <paramref name="listener"/> does when a power changes.
    /// </summary>
    public static bool AnswersPowers(AbstractModel listener)
    {
        return AnswersPowers(listener.GetType()) && FightCode.HolderOf(listener) is not null;
    }

    /// <summary>
    ///     Whether <paramref name="field"/> belongs to a model that may write in it while an answer to the
    ///     card's powers changes the fight.
    /// </summary>
    public static bool MayNoteAnAnswer(FieldInfo field)
    {
        Type? model = field.DeclaringType;
        while (model?.IsAssignableTo(typeof(AbstractModel)) == false)
            model = model.DeclaringType;

        // What every power or relic has stays as it is.
        return model is not null
            && model != typeof(AbstractModel)
            && model.BaseType != typeof(AbstractModel)
            && answerHooks.Any(ModelCode.AnswersOf(model).ContainsKey);
    }

    private static bool GivesPower(MethodBase method)
    {
        return method.DeclaringType == typeof(PowerCmd)
            && method.Name is nameof(PowerCmd.Apply) or nameof(PowerCmd.ModifyAmount);
    }

    private IEnumerable<(AbstractModel Model, Creature Holder)> OnPower(Ledger ledger)
    {
        return onPower.Concat(Gained(AnswersPowers, ledger));
    }

    /// <summary>
    ///     Returns the powers creatures have gained in the round whose type <paramref name="answers"/>.
    /// </summary>
    private IEnumerable<(AbstractModel Model, Creature Holder)> Gained(Func<Type, bool> answers, Ledger ledger)
    {
        return ledger.Creatures.SelectMany(c => listeners.Gained(c, answers).Select(p => ((AbstractModel)p, map[c.Id]))
        );
    }

    private IReadOnlyList<ForecastEffect> AnswerHit(HitLanded hit, RoundStep step, Ledger ledger)
    {
        CreatureState state = ledger[hit.Creature];
        IReadOnlyList<ForecastEffect> doubt
            = state.PowerAmount(FightVocabulary.UNKNOWN_BLOCK) > 0 && !hit.Flags.HasFlag(DamageFlags.Unblockable)
                ? [new LeaveOut(hit.Creature, map[hit.Creature].ModelId.ToString())]
                : [];
        bool giving = OnPower(ledger).Any();
        List<(AbstractModel, Creature)> answering =
        [
            .. giving ? onHitWithGifts : onHit,
            .. Gained(t => AnswersHits(t) || (giving && GivesForHits(t)), ledger),
        ];
        if (answering.Count == 0)
            return doubt;

        Dictionary<string, object?> arguments = ArgumentsOf(hit);
        return
        [
            .. doubt, .. hit.Blocked > 0 && state.Block == 0 ? On(nameof(AbstractModel.AfterBlockBroken)) : [],
            // A monster that Thorns kills keeps its powers until its move is over.
            .. On(nameof(AbstractModel.AfterDamageGiven), hit.Dealer),
            .. state.IsAlive ? On(nameof(AbstractModel.AfterDamageReceived)) : [],
        ];

        IEnumerable<ForecastEffect> On(string hook, CreatureId? dead = null)
        {
            return Answers(answering, hook, dead, step, arguments);
        }
    }

    private Dictionary<string, object?> ArgumentsOf(HitLanded hit)
    {
        Creature target = map[hit.Creature];
        Creature? dealer = hit.Dealer is
            { } id
            ? map[id]
            : null;
        ValueProp props = GameDamageStages.Props(hit.Flags);
        return new Dictionary<string, object?>
        {
            ["target"] = target,
            ["creature"] = target,
            ["delta"] = (decimal)-hit.HpLost,
            ["breaker"] = dealer,
            ["dealer"] = dealer,
            ["cardSource"] = null,
            ["props"] = (int)props,
            ["result"] = new DamageResult(target, props)
            {
                BlockedDamage = hit.Blocked, UnblockedDamage = hit.HpLost,
            },
        };
    }

    /// <summary>
    ///     Returns what answers a hit that something other than the card deals while it is played.
    ///     What may act then isn't marked beforehand, so this follows everything that may.
    /// </summary>
    private IEnumerable<ForecastEffect> AnswerHitDuringCard(HitLanded hit, Ledger ledger)
    {
        CreatureState state = ledger[hit.Creature];
        Dictionary<string, object?> arguments = ArgumentsOf(hit);
        return
        [
            .. beforeHit.SelectMany(h => NothingDuringCard(h, arguments, ledger)),
            .. hit.Blocked > 0 && state.Block == 0 ? On(nameof(AbstractModel.AfterBlockBroken)) : [],
            .. hit.HpLost > 0 ? On(nameof(AbstractModel.AfterCurrentHpChanged)) : [],
            .. On(nameof(AbstractModel.AfterDamageGiven), hit.Dealer),
            .. state.IsAlive
                ? On(nameof(AbstractModel.AfterDamageReceived))
                    .Concat(On(nameof(AbstractModel.AfterDamageReceivedLate)))
                : [],
        ];

        IEnumerable<ForecastEffect> On(string hook, CreatureId? dead = null)
        {
            return AnswersDuringCard(hook, arguments, ledger, dead);
        }
    }

    /// <summary>
    ///     Returns what answers block that something other than the card gives while it is played.
    /// </summary>
    private IEnumerable<ForecastEffect> AnswerBlock(BlockGained gained, Ledger ledger)
    {
        Dictionary<string, object?> arguments = new()
        {
            ["creature"] = map[gained.Creature], ["cardSource"] = null, ["cardPlay"] = null,
        };
        return beforeBlock
            .SelectMany(h => NothingDuringCard(h, arguments, ledger))
            .Concat(
                AnswersDuringCard(
                    nameof(AbstractModel.AfterBlockGained),
                    new Dictionary<string, object?>(arguments) { ["amount"] = (decimal)gained.Amount },
                    ledger
                )
            );
    }

    /// <summary>
    ///     Returns what everything in the fight does in <paramref name="hook"/> while a card is played.
    ///     See <see cref="Answers"/>.
    /// </summary>
    private IEnumerable<ForecastEffect> AnswersDuringCard(
        string hook,
        IReadOnlyDictionary<string, object?> arguments,
        Ledger ledger,
        CreatureId? dead = null
    )
    {
        // What belongs to no creature acts for as long as the first player lives.
        duringCard ??= combat
            .RunState.IterateHookListeners(combat)
            .Where(l => answerHooks.Any(ModelCode.AnswersOf(l.GetType()).ContainsKey))
            .Select(l => (l, FightCode.HolderOf(l) ?? combat.PlayerCreatures[0]))
            .ToList();
        return Answers(
            duringCard.Where(l => MayAct(l.Model.GetType())).Concat(Gained(MayAct, ledger)),
            hook,
            dead,
            RoundStep.CardPlay,
            arguments
        );

        bool MayAct(Type type)
        {
            return ModelCode.AnswersOf(type).ContainsKey(hook);
        }
    }

    /// <summary>
    ///     Refuses the card if anything acts in <paramref name="hook"/>, which the game runs before the
    ///     change that is being answered, or only for some listeners.
    /// </summary>
    private IEnumerable<ForecastEffect> NothingDuringCard(
        string hook,
        IReadOnlyDictionary<string, object?> arguments,
        Ledger ledger
    )
    {
        return AnswersDuringCard(hook, arguments, ledger)
            .Cast<Deferred>()
            .Select(a => new Deferred(l => a.Resolve(l).Count == 0 ? [] : [new NotPreviewed(card!)]));
    }

    /// <summary>
    ///     Returns what answers <paramref name="change"/>. The game asks some listeners right
    ///     before it, and none of its own does anything to HP or block then.
    /// </summary>
    private IEnumerable<ForecastEffect> AnswerPower(PowerChanged change, RoundStep step, Ledger ledger)
    {
        List<(AbstractModel Model, Creature Holder)> answering = OnPower(ledger).ToList();
        if (answering.Count == 0)
            return [];

        Creature target = map[change.Creature];
        Creature? applier = change.Applier is
            { } id
            ? map[id]
            : null;
        Dictionary<string, object?> arguments = new()
        {
            ["power"] = LedgerListeners.PowerOf(target, change.PowerId, applier),
            ["amount"] = (decimal)change.Delta,
            ["target"] = target,
            ["applier"] = applier,
            // A change doesn't say whether the card itself made it.
            ["cardSource"] = step == RoundStep.CardPlay ? CodeTracer.Unknown : null,
        };
        return Answers(answering, nameof(AbstractModel.BeforePowerAmountChanged), null, step, arguments)
            .Concat(Answers(answering, nameof(AbstractModel.AfterPowerAmountChanged), null, step, arguments));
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

                        return code.React(
                            l.Model,
                            hook,
                            step,
                            arguments,
                            ledger,
                            now => Unknown(l.Model, hook, step, now)
                        );
                    }
                )
            );
    }

    /// <summary>
    ///     Returns whose turn it is at <paramref name="step"/>.
    /// </summary>
    public static CombatSide SideAt(RoundStep step)
    {
        return step is >= RoundStep.EnemyTurnStartBefore and < RoundStep.PlayerTurnStartBefore
            ? CombatSide.Enemy
            : CombatSide.Player;
    }

    private IReadOnlyList<ForecastEffect> Unknown(AbstractModel listener, string hook, RoundStep step, Ledger ledger)
    {
        if (step != RoundStep.CardPlay)
            return ledger.Creatures.Select(c => new LeaveOut(c.Id, listener.Id.ToString())).ToList();

        ForecastLog.Stops($"the {hook} hook", listener);
        return [new NotPreviewed(card!)];
    }
}

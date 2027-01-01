using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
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
///     one at a turn boundary or for a hit, while something in the fight answers that. It covers
///     whatever channels or evokes an orb at a turn boundary too. The readers for one power don't
///     leave anything of it here. Where the code can't be read, anything in the fight may change,
///     so every creature is marked, or the card is refused.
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
    ///     What the game runs at each step for everything in the fight, and in which
    ///     <see cref="TurnPoints.Pass"/> of the step.
    /// </summary>
    private static readonly IReadOnlyList<(RoundStep Step, int Pass, string Hook)> turnHooks =
    [
        (RoundStep.PlayerTurnEndVeryEarly, 0, nameof(AbstractModel.BeforeSideTurnEndVeryEarly)),
        (RoundStep.PlayerTurnEndEarly, 0, nameof(AbstractModel.BeforeSideTurnEndEarly)),
        (RoundStep.PlayerTurnEnd, 0, nameof(AbstractModel.BeforeSideTurnEnd)),
        (RoundStep.PlayerAfterTurnEnd, 0, nameof(AbstractModel.AfterSideTurnEnd)),
        (RoundStep.PlayerAfterTurnEndLate, 0, nameof(AbstractModel.AfterSideTurnEndLate)),
        (RoundStep.EnemyTurnStartBefore, 0, nameof(AbstractModel.BeforeSideTurnStart)),
        (RoundStep.EnemyBlockClear, 0, nameof(AbstractModel.AfterBlockCleared)),
        (RoundStep.EnemyTurnStart, 0, nameof(AbstractModel.AfterSideTurnStart)),
        (RoundStep.EnemyTurnStart, 1, nameof(AbstractModel.AfterSideTurnStartLate)),
        (RoundStep.EnemyTurnEndVeryEarly, 0, nameof(AbstractModel.BeforeSideTurnEndVeryEarly)),
        (RoundStep.EnemyTurnEndEarly, 0, nameof(AbstractModel.BeforeSideTurnEndEarly)),
        (RoundStep.EnemyTurnEnd, 0, nameof(AbstractModel.BeforeSideTurnEnd)),
        (RoundStep.EnemyAfterTurnEnd, 0, nameof(AbstractModel.AfterSideTurnEnd)),
        (RoundStep.EnemyAfterTurnEnd, 1, nameof(AbstractModel.AfterSideTurnEndLate)),
        (RoundStep.PlayerTurnStartBefore, 0, nameof(AbstractModel.BeforeSideTurnStart)),
        (RoundStep.PlayerBlockCleared, 0, nameof(AbstractModel.AfterBlockCleared)),
        (RoundStep.PlayerSetUp, -5, nameof(AbstractModel.AfterEnergyReset)),
        (RoundStep.PlayerSetUp, -4, nameof(AbstractModel.AfterEnergyResetLate)),
        (RoundStep.PlayerSetUp, -3, nameof(AbstractModel.BeforeHandDraw)),
        (RoundStep.PlayerSetUp, -2, nameof(AbstractModel.BeforeHandDrawLate)),
        (RoundStep.PlayerSetUp, -1, nameof(AbstractModel.AfterPlayerTurnStartEarly)),
        (RoundStep.PlayerSetUp, 0, nameof(AbstractModel.AfterPlayerTurnStart)),
        (RoundStep.PlayerSetUp, 1, nameof(AbstractModel.AfterPlayerTurnStartLate)),
        (RoundStep.PlayerTurnStart, 0, nameof(AbstractModel.AfterSideTurnStart)),
        (RoundStep.PlayerTurnStart, 1, nameof(AbstractModel.AfterSideTurnStartLate)),
    ];

    /// <summary>
    ///     The hooks in which this follows what a mod's relic does to HP and block, and what it writes down
    ///     for later.
    /// </summary>
    private static readonly HashSet<string> followed =
    [
        .. TurnHooks, nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterDamageGiven),
        nameof(AbstractModel.AfterDamageReceived),
    ];

    /// <summary>
    ///     What looks at the powers of a creature in one of the <see cref="followed"/> hooks.
    /// </summary>
    private static readonly OverrideFinder powerCounts = new(
        typeof(AbstractModel).Assembly,
        followed,
        m => m.DeclaringType == typeof(Creature)
            && (m.Name.StartsWith("GetPower", StringComparison.Ordinal) || m.Name is "HasPower" or "get_Powers")
    );

    private static readonly OverrideFinder turnGifts = new(typeof(AbstractModel).Assembly, TurnHooks, GivesPower);

    private static readonly OverrideFinder hitGifts = new(
        typeof(AbstractModel).Assembly,
        [
            nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterDamageGiven),
            nameof(AbstractModel.AfterDamageReceived),
        ],
        GivesPower
    );

    /// <summary>
    ///     What looks back at the damage that creatures have taken.
    /// </summary>
    private static readonly OverrideFinder pastHits = new(
        typeof(AbstractModel).Assembly,
        [.. TurnHooks, nameof(AbstractModel.AfterDamageGiven), nameof(AbstractModel.AfterDamageReceived)],
        m => m.IsGenericMethod && m.GetGenericArguments().Contains(typeof(DamageReceivedEntry))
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

    /// <summary>What the game asks or tells about orbs.</summary>
    private static readonly string[] aboutOrbs =
    [
        nameof(AbstractModel.AfterOrbChanneled), nameof(AbstractModel.AfterOrbEvoked),
        nameof(AbstractModel.ModifyOrbPassiveTriggerCounts),
    ];

    private static readonly OverrideFinder orbGifts = new(typeof(AbstractModel).Assembly, aboutOrbs, GivesPower);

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

    private readonly string? card;
    private readonly FightCode code;
    private readonly ICombatState combat;
    private readonly LedgerListeners listeners;

    /// <summary>
    ///     Whether a mod's relic that this follows goes by the powers that creatures have.
    /// </summary>
    private readonly bool countsPowers;

    /// <summary>
    ///     Whether anything in the fight looks back at the damage that creatures have taken.
    /// </summary>
    private readonly bool looksBack;

    private readonly CreatureMap map;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onDeath;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onHit;

    /// <summary>
    ///     What answers a hit, with what gives a power for one.
    /// </summary>
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onHitWithGifts;

    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onOrb;
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onPower;

    /// <summary>
    ///     What answers a hit or a death, and gets ready again as a side's turn starts.
    /// </summary>
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> onTurn;

    private readonly PlayedCard? played;

    /// <summary>
    ///     The rules of the run that other mods add, each with the first player in place of a holder.
    /// </summary>
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> modded;

    /// <summary>
    ///     Those of <see cref="modded"/> that do something in the round, all of which this follows. The game
    ///     goes through them after every creature.
    /// </summary>
    private readonly IReadOnlyList<(AbstractModel Model, Creature Holder)> rules;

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
    ///     Everything that the game may run while an orb that the card evokes, or an answer to its powers,
    ///     changes the fight.
    /// </summary>
    public static IReadOnlyList<string> AnswerHooks { get; } =
    [
        .. beforeHit, .. afterHit, .. beforeBlock, nameof(AbstractModel.AfterBlockGained),
        nameof(AbstractModel.AfterPowerAmountChanged),
    ];

    /// <summary>
    ///     Everything that acts for a creature as the round begins.
    /// </summary>
    public IReadOnlyList<(AbstractModel Model, Creature Holder)> Held { get; }

    /// <summary>
    ///     Creates a reader. <paramref name="played"/> is the card being previewed, if there is one, and
    ///     that card's own code already covers what answers its own hits and block.
    /// </summary>
    public ReactionReader(
        PlayedCard? played,
        ICombatState combat,
        CreatureMap map,
        LedgerListeners listeners,
        FightCode code,
        PlayerTurns turns
    )
    {
        this.combat = combat;
        this.listeners = listeners;
        this.played = played;
        card = played?.Play.CardId;
        this.turns = turns;
        this.map = map;
        this.code = code;
        (Held, looksBack, countsPowers, onDeath, onHit, onHitWithGifts, onPower, onTurn, onOrb)
            = KnownAnswers.Keep(combat, nameof(ReactionReader), () => Sort(combat));
        modded = KnownAnswers.Keep(
            combat,
            nameof(modded),
            () => combat
                .IterateHookListeners()
                .Where(l => l is ModifierModel && !LedgerListeners.IsFromGame(l))
                .Select(l => (l, combat.PlayerCreatures[0]))
                .ToList()
        );
        rules = modded
            .Where(r => ModelCode.Acts(r.Model, combat, turns.Again, played)
                && UnreadEffects.IsFollowed(r.Model, combat, turns.Again, played)
            )
            .ToList();
        if (rules.Count == 0)
            return;

        onDeath = [.. onDeath, .. rules];
        onHit = [.. onHit, .. rules];
        onHitWithGifts = [.. onHitWithGifts, .. rules];
    }

    /// <summary>
    ///     Sorts everything in the fight by what it answers.
    /// </summary>
    private static (
        IReadOnlyList<(AbstractModel Model, Creature Holder)> Held,
        bool LooksBack,
        bool CountsPowers,
        IReadOnlyList<(AbstractModel Model, Creature Holder)> OnDeath,
        IReadOnlyList<(AbstractModel Model, Creature Holder)> OnHit,
        IReadOnlyList<(AbstractModel Model, Creature Holder)> OnHitWithGifts,
        IReadOnlyList<(AbstractModel Model, Creature Holder)> OnPower,
        IReadOnlyList<(AbstractModel Model, Creature Holder)> OnTurn,
        IReadOnlyList<(AbstractModel Model, Creature Holder)> OnOrb
        ) Sort(ICombatState combat)
    {
        List<(AbstractModel Model, Creature Holder)> held = combat
            .IterateHookListeners()
            .Select(l => (l, FightCode.HolderOf(l)))
            .Where(l => l.Item2 is not null)
            .Select(l => (l.l, l.Item2!))
            .ToList();
        List<(AbstractModel Model, Creature Holder)> deadly = held
            .Where(l => deaths.Matches(l.Model.GetType()))
            .ToList();
        List<(AbstractModel Model, Creature Holder)> hitting = held
            .Where(l => AnswersHits(l.Model.GetType()))
            .ToList();
        List<(AbstractModel Model, Creature Holder)> ready = hitting
            .Concat(deadly)
            .Where(l => ModelCode.Answers(l.Model.GetType(), nameof(AbstractModel.BeforeSideTurnStart)))
            .ToList();
        // What belongs to no creature acts for as long as the first player lives.
        List<(AbstractModel, Creature)> orbs = combat
            .IterateHookListeners()
            .Where(l => l is not BadgeModel && AnswersOrbs(l.GetType()))
            .Select(l => (l, FightCode.HolderOf(l) ?? combat.PlayerCreatures[0]))
            .ToList();
        return (held, held.Any(l => pastHits.Matches(l.Model.GetType())),
            held.Any(l => UnreadEffects.MayFollow(l.Model.GetType()) && powerCounts.Matches(l.Model.GetType())), deadly,
            hitting,
            held.Where(l => AnswersHits(l.Model.GetType()) || GivesForHits(l.Model.GetType())).ToList(),
            held.Where(l => AnswersPowers(l.Model.GetType())).ToList(), ready, orbs);
    }

    /// <summary>
    ///     Returns what the models here do as a side's turn starts, which is how one that acts once a turn
    ///     gets ready again. The rules of the run act at a turn boundary once every creature is done.
    /// </summary>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        IEnumerable<ForecastEffect> ready = step is RoundStep.EnemyTurnStartBefore or RoundStep.PlayerTurnStartBefore
            ? GetReady(step, map[actor])
            : [];
        return rules.Count > 0 && actor == ledger.Creatures[^1].Id
            ? ready.Concat(turnHooks.Where(h => h.Step == step).SelectMany(h => AtTurn(rules, h.Hook, step)))
            : ready;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change switch
        {
            HitLanded hit when step != RoundStep.CardPlay =>
            [
                .. NoteHit(hit, step, ledger), .. AnswerHit(hit, step, ledger),
            ],
            // The card's own code covers what answers its own hits and block.
            HitLanded hit => NoteHit(hit, step, ledger)
                .Concat(hit.Source != card ? AnswerHitDuringCard(hit, ledger) : []),
            BlockGained gained when step == RoundStep.CardPlay && gained.Source != card => AnswerBlock(gained, ledger),
            PowerChanged
            {
                Removed: false,
            } changed when !PowerKeys.IsNote(changed.PowerId) => AnswerPower(changed, step, ledger),
            _ => [],
        };
    }

    private IEnumerable<ForecastEffect> GetReady(RoundStep step, Creature holder)
    {
        List<(AbstractModel, Creature)> held = onTurn.Where(l => l.Holder == holder).ToList();
        return held.Count > 0 ? AtTurn(held, nameof(AbstractModel.BeforeSideTurnStart), step) : [];
    }

    /// <summary>
    ///     Returns what <paramref name="model"/> does to orbs at a turn boundary, and all that a
    ///     mod's relic does there. It also returns the powers that a model gives there, which
    ///     matter while something in the fight answers or counts them. One that gives a power for a
    ///     hit, or answers one, may take itself away there.
    /// </summary>
    public IEnumerable<OwnedEffect> Gifts(AbstractModel model)
    {
        bool actsAlone = FollowsOrbs(model.GetType()) || UnreadEffects.MayFollow(model.GetType());
        if (!(actsAlone || TakesPartInPowers(model.GetType()))
            || FightCode.HolderOf(model) is not
                { } holder)
            return [];

        // Read runs this one for whatever answers a hit or a death.
        bool isReady = onTurn.Any(l => l.Model == model);
        return turnHooks
            .Where(h => ModelCode.Answers(model.GetType(), h.Hook)
                && !(isReady && h.Hook == nameof(AbstractModel.BeforeSideTurnStart))
            )
            .Select(h => new OwnedEffect(
                    h.Step,
                    CreatureMap.IdOf(holder),
                    ledger => actsAlone || IsPowerAnswered(ledger)
                        ? AtTurn([(model, holder)], h.Hook, h.Step).ToList()
                        : []
                )
                {
                    Pass = h.Pass,
                    Power = model is PowerModel power ? PowerKeys.Of(power) : null,
                }
            );
    }

    /// <summary>
    ///     Returns what the powers that <paramref name="creature"/> has gained in the round do at a turn
    ///     boundary, on the same terms as <see cref="Gifts"/>.
    /// </summary>
    public IEnumerable<OwnedEffect> GiftsOfGained(CreatureState creature)
    {
        // Few creatures gain a power in the round.
        return listeners.HasOtherPowers(creature) ? listeners.Gained(creature).SelectMany(Gifts) : [];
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
    ///     Returns what the game asks in <paramref name="hook"/> of an orb, or tells there.
    /// </summary>
    public IEnumerable<(AbstractModel Model, Creature Holder)> OnOrbs(string hook, Ledger ledger)
    {
        return onOrb.Concat(Gained(AnswersOrbs, ledger)).Where(l => ModelCode.Answers(l.Model.GetType(), hook));
    }

    private static bool AnswersOrbs(Type type)
    {
        return Array.Exists(aboutOrbs, h => ModelCode.Answers(type, h));
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> changes HP or block only through orbs, at the turn
    ///     boundaries that this follows.
    /// </summary>
    public static bool FollowsOrbs(Type type)
    {
        return UnreadEffects.ActsOnOrbsAlone(type) && !ModelCode.IsForecast(type);
    }

    /// <summary>
    ///     Whether this follows all that <paramref name="power"/> does once <paramref name="owner"/> has
    ///     gained it.
    /// </summary>
    public static bool FollowsOrbs(PowerModel power, Creature owner)
    {
        return owner.IsPlayer
            && power.InstanceType == PowerInstanceType.None
            && FollowsOrbs(power.GetType())
            && ModelCode.ReactionsOf(power.GetType()).Keys.All(TurnHooks.Contains);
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
        powerCounts.Matches(type);
        orbGifts.Matches(type);
        pastHits.Matches(type);
    }

    private static bool AnswersHits(Type type)
    {
        // A power that one of the game's own gives for a hit only matters where something answers it.
        return (hits.Matches(type)
                || (type.Assembly != typeof(AbstractModel).Assembly && hitGifts.Matches(type))
                || (UnreadEffects.MayFollow(type)
                    && followed.Except(TurnHooks).Any(h => ModelCode.Answers(type, h))))
            && !ModelCode.IsForecast(type);
    }

    /// <summary>
    ///     Whether this follows all that a mod's model of <paramref name="type"/> does in
    ///     <paramref name="hook"/>, wherever <see cref="UnreadEffects.MayFollow"/> it.
    /// </summary>
    public static bool Follows(Type type, string hook)
    {
        return followed.Contains(hook)
            || hook switch
            {
                nameof(AbstractModel.BeforePowerAmountChanged) or nameof(AbstractModel.AfterPowerAmountChanged) =>
                    AnswersPowers(type),
                nameof(AbstractModel.AfterDeath) => deaths.Matches(type),
                _ => false,
            };
    }

    private static bool GivesForHits(Type type)
    {
        return hitGifts.Matches(type) && !ModelCode.IsForecast(type);
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> gives a power when an orb is channelled or evoked.
    /// </summary>
    public static bool GivesForOrbs(Type type)
    {
        return orbGifts.Matches(type);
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
        return AnswersPowers(listener.GetType())
            && (listener is ModifierModel || FightCode.HolderOf(listener) is not null);
    }

    /// <summary>
    ///     Whether <paramref name="field"/> belongs to a model that may write in it while an answer to the
    ///     card's powers changes the fight.
    /// </summary>
    public static bool MayNoteAnAnswer(FieldInfo field)
    {
        // What every power or relic has stays as it is.
        return ModelCode.ModelOf(field) is
                { } model
            && model != typeof(AbstractModel)
            && model.BaseType != typeof(AbstractModel)
            && AnswerHooks.Any(ModelCode.AnswersOf(model).ContainsKey);
    }

    private static bool GivesPower(MethodBase method)
    {
        return method.DeclaringType == typeof(PowerCmd)
            && method.Name is nameof(PowerCmd.Apply) or nameof(PowerCmd.ModifyAmount);
    }

    /// <summary>
    ///     Whether anything in the fight answers a change to a power, or goes by the powers that others
    ///     have.
    /// </summary>
    private bool IsPowerAnswered(Ledger ledger)
    {
        return countsPowers || onPower.Count > 0 || rules.Count > 0 || Gained(AnswersPowers, ledger).Count > 0;
    }

    /// <summary>
    ///     Returns the powers creatures have gained in the round whose type <paramref name="answers"/>.
    /// </summary>
    private List<(AbstractModel Model, Creature Holder)> Gained(Func<Type, bool> answers, Ledger ledger)
    {
        List<(AbstractModel Model, Creature Holder)> gained = [];

        foreach (CreatureState creature in ledger.Creatures)
        {
            foreach (PowerModel power in listeners.Gained(creature, answers))
                gained.Add((power, map[creature.Id]));
        }

        return gained;
    }

    /// <summary>
    ///     Notes a hit that block didn't stop in the turn that the forecast starts from, if anything
    ///     <see cref="looksBack"/>. The game writes it down before anything answers it.
    /// </summary>
    private IEnumerable<ForecastEffect> NoteHit(HitLanded hit, RoundStep step, Ledger ledger)
    {
        return hit.WasBlocked
            || step >= RoundStep.PlayerTurnStartBefore
            || ledger[hit.Creature].PowerAmount(FightVocabulary.HIT) > 0
            || !looksBack
                ? []
                : [new ChangePower(hit.Creature, FightVocabulary.HIT, 1)];
    }

    private IReadOnlyList<ForecastEffect> AnswerHit(HitLanded hit, RoundStep step, Ledger ledger)
    {
        CreatureState state = ledger[hit.Creature];
        IReadOnlyList<ForecastEffect> doubt
            = state.PowerAmount(FightVocabulary.UNKNOWN_BLOCK) > 0 && !hit.Flags.HasFlag(DamageFlags.Unblockable)
                ? [new LeaveOut(hit.Creature, map[hit.Creature].ModelId.ToString())]
                : [];
        bool giving = IsPowerAnswered(ledger);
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
                BlockedDamage = hit.Blocked, UnblockedDamage = hit.HpLost, WasFullyBlocked = hit.WasBlocked,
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
            .Where(l => AnswerHooks
                .Append(nameof(AbstractModel.BeforeDeath))
                .Any(ModelCode.AnswersOf(l.GetType()).ContainsKey)
            )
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
        Ledger ledger,
        CreatureId? dead = null
    )
    {
        return AnswersDuringCard(hook, arguments, ledger, dead)
            .Cast<Deferred>()
            .Select(a => new Deferred(l => a.Resolve(l).Count == 0 ? [] : [new NotPreviewed(card!)]));
    }

    /// <summary>
    ///     Refuses the card if anything acts before <paramref name="dying"/>, whom it kills, is dead.
    /// </summary>
    public IEnumerable<ForecastEffect> BeforeDeathInACard(CreatureId dying, Ledger ledger)
    {
        Dictionary<string, object?> arguments = new() { ["creature"] = map[dying], ["target"] = map[dying] };
        return NothingDuringCard(nameof(AbstractModel.BeforeDeath), arguments, ledger, dying);
    }

    /// <summary>
    ///     Returns what answers <paramref name="change"/>. The game asks some listeners right
    ///     before it, and none of its own does anything to HP or block then.
    /// </summary>
    /// <remarks>
    ///     While a card is played, nothing has asked yet whether a rule acts, so each of them answers.
    /// </remarks>
    private IEnumerable<ForecastEffect> AnswerPower(PowerChanged change, RoundStep step, Ledger ledger)
    {
        List<(AbstractModel Model, Creature Holder)> answering =
        [
            .. onPower, .. Gained(AnswersPowers, ledger),
            .. (step == RoundStep.CardPlay ? modded : rules).Where(r => AnswersPowers(r.Model.GetType())),
        ];
        if (answering.Count == 0)
            return [];

        Creature target = map[change.Creature];
        Creature? applier = change.Applier is
            { } id
            ? map[id]
            : null;
        Dictionary<string, object?> arguments = new()
        {
            // The same power each time, so that FightCode knows the change again.
            ["power"] = KnownAnswers.Keep(
                combat,
                (nameof(PowerChanged), target, change.PowerId, applier),
                () => LedgerListeners.PowerOf(target, change.PowerId, applier)
            ),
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
                        if (!ledger[holder].IsAlive && holder != dead && FightCode.HolderOf(l.Model) is not null)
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

    /// <summary>
    ///     Whether <paramref name="listener"/> can change <paramref name="creature"/> in a hook at
    ///     <paramref name="step"/>, or later by what it writes down there.
    /// </summary>
    private bool Reaches(AbstractModel listener, RoundStep step, Creature creature)
    {
        if (FightCode.HolderOf(listener) is not
            { } holder)
            return creature.IsEnemy || ModelCode.ReachesPlayers(listener, combat, turns.Again, played);

        if (holder == creature)
            return true;

        Reach reach = EffectReach.Of(listener.GetType(), UnreadEffects.Answering, true);
        if (step <= RoundStep.EnemyActions)
            reach = UnreadEffects.WithMoves(reach, holder);

        return holder.Side == creature.Side ? reach.Friends : reach.Foes;
    }

    private IReadOnlyList<ForecastEffect> Unknown(AbstractModel listener, string hook, RoundStep step, Ledger ledger)
    {
        if (step != RoundStep.CardPlay)
        {
            return ledger
                .Creatures.Where(c => Reaches(listener, step, map[c.Id]))
                .Select(c => new LeaveOut(c.Id, listener.Id.ToString()))
                .ToList();
        }

        ForecastLog.Stops($"the {hook} hook", listener);
        return [new NotPreviewed(card!)];
    }
}

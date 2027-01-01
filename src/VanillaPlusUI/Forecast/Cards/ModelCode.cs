using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     What the code of a power, a relic, or any other model does whatever state the fight is in, read
///     once per type. It never looks at the fight, so any thread can ask.
/// </summary>
internal static class ModelCode
{
    /// <summary>
    ///     The hooks whose results the forecast asks the game's own listeners for.
    /// </summary>
    private static readonly HashSet<string> stages =
    [
        nameof(AbstractModel.ModifyDamageAdditive), nameof(AbstractModel.ModifyDamageMultiplicative),
        nameof(AbstractModel.ModifyDamageMultiplicativeLate), nameof(AbstractModel.ModifyDamageCap),
        nameof(AbstractModel.ModifyHpLostBeforeOsty), nameof(AbstractModel.ModifyHpLostBeforeOstyLate),
        nameof(AbstractModel.ModifyHpLostAfterOsty), nameof(AbstractModel.ModifyHpLostAfterOstyLate),
        nameof(AbstractModel.ModifyPreBlockDamageTarget), nameof(AbstractModel.ModifyUnblockedDamageTarget),
        nameof(AbstractModel.ModifyBlockAdditive), nameof(AbstractModel.ModifyBlockMultiplicative),
        nameof(AbstractModel.ModifyPowerAmountGivenAdditive),
        nameof(AbstractModel.ModifyPowerAmountGivenMultiplicative),
        nameof(AbstractModel.TryModifyPowerAmountReceived), nameof(AbstractModel.ShouldDie),
        nameof(AbstractModel.ShouldDieLate),
    ];

    /// <summary>
    ///     The hooks that a power gained now can answer without changing HP or block before the forecast
    ///     ends. Some change only what cards cost or draw, the forecast's own readers ask one, and the
    ///     rest wait for something only a card does, and the forecast never plays another.
    /// </summary>
    private static readonly HashSet<string> idle =
    [
        nameof(AbstractModel.ModifyHandDraw), nameof(AbstractModel.ModifyHandDrawLate),
        nameof(AbstractModel.AfterModifyingHandDraw), nameof(AbstractModel.ShouldDraw),
        nameof(AbstractModel.ShouldFlush), nameof(AbstractModel.ModifyMaxEnergy),
        nameof(AbstractModel.ModifyEnergyGain), nameof(AbstractModel.ModifyXValue),
        nameof(AbstractModel.TryModifyStarCost), nameof(AbstractModel.TryModifyEnergyCostInCombat),
        nameof(AbstractModel.TryModifyEnergyCostInCombatLate), nameof(AbstractModel.AfterCombatEnd),
        nameof(AbstractModel.ShouldClearBlock), nameof(AbstractModel.BeforeCardPlayed),
        nameof(AbstractModel.AfterCardPlayed), nameof(AbstractModel.AfterCardPlayedLate),
        nameof(AbstractModel.ModifyCardPlayCount), nameof(AbstractModel.AfterModifyingCardPlayCount),
        nameof(AbstractModel.ModifyCardPlayResultLocation),
        nameof(AbstractModel.AfterModifyingCardPlayResultLocation), nameof(AbstractModel.ShouldPlay),
        nameof(AbstractModel.AfterEnergySpent), nameof(AbstractModel.AfterStarsSpent),
        nameof(AbstractModel.AfterStarsGained), nameof(AbstractModel.ModifyAttackHitCount),
        nameof(AbstractModel.AfterCardGeneratedForCombat), nameof(AbstractModel.AfterForge),
        nameof(AbstractModel.ModifySummonAmount), nameof(AbstractModel.AfterSummon),
        nameof(AbstractModel.AfterOrbChanneled), nameof(AbstractModel.AfterOrbEvoked),
        nameof(AbstractModel.AfterShuffle),
    ];

    /// <summary>
    ///     What a reader forecasts apart from the turn effects, wherever it changes HP or block.
    /// </summary>
    private static readonly HashSet<Type> forecast =
    [
        typeof(WeakPower), typeof(VulnerablePower), typeof(FrailPower), typeof(IntangiblePower),
        typeof(BufferPower), typeof(SlipperyPower), typeof(ArtifactPower), typeof(HardenedShellPower),
        typeof(BeatingRemnant), typeof(AsleepPower), typeof(SlumberPower), typeof(NemesisPower),
    ];

    /// <summary>
    ///     The powers whose amount the orb and hand readers take from the ledger.
    /// </summary>
    private static readonly HashSet<Type> askedByReaders =
    [
        typeof(FocusPower), typeof(HibernatePower), typeof(FeelNoPainPower),
    ];

    /// <summary>
    ///     What the names of the hooks have in common that the game runs outside a round.
    /// </summary>
    private static readonly Regex elsewhere = new(
        "Combat|Room|ActEntered|Reward|Map|Merchant|RestSite|Gold|Deck|Event|Treasure|Shuffle|Item|Travel|Ancient"
    );

    /// <summary>
    ///     What answers the forecast's questions for a model without code of its own.
    /// </summary>
    private static readonly IReadOnlyList<MethodInfo> shared = stages
        .Append(nameof(AbstractModel.ShouldAllowHitting))
        .Select(h => AccessTools.Method(typeof(AbstractModel), h))
        .ToList();

    /// <summary>
    ///     What the game goes through for the number of a hit or of a gain of block.
    /// </summary>
    private static readonly IReadOnlyList<MethodInfo> numbers = AccessTools
        .GetDeclaredMethods(typeof(Hook))
        .Where(m => m.Name.StartsWith("Modify", StringComparison.Ordinal)
            && m.GetParameters().Any(p => p.ParameterType == typeof(ValueProp)))
        .ToList();

    /// <summary>
    ///     What code that nobody can follow may look up.
    /// </summary>
    private static readonly HashSet<object> changing = ["get_CurrentHp", "get_Block", "get_Powers"];

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<MethodInfo>> acting = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, MethodInfo>> answers = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo[]> hooks = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, MethodInfo>> reactions = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlySet<object>> lookups = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlySet<FieldInfo>> written = new();

    /// <summary>
    ///     The hooks the game runs only as a player's next turn starts, which the forecast ends before.
    /// </summary>
    public static IReadOnlyList<string> NextTurn { get; } =
    [
        nameof(AbstractModel.AfterEnergyReset), nameof(AbstractModel.AfterEnergyResetLate),
        nameof(AbstractModel.BeforeHandDraw), nameof(AbstractModel.BeforeHandDrawLate),
        nameof(AbstractModel.AfterPlayerTurnStartEarly), nameof(AbstractModel.AfterPlayerTurnStart),
        nameof(AbstractModel.AfterPlayerTurnStartLate), nameof(AbstractModel.AfterAutoPrePlayPhaseEnteredEarly),
        nameof(AbstractModel.AfterAutoPrePlayPhaseEntered), nameof(AbstractModel.AfterAutoPrePlayPhaseEnteredLate),
    ];

    /// <summary>
    ///     Stands for the number a hook is given and may change.
    /// </summary>
    public static object Given { get; } = new Stub(null);

    /// <summary>
    ///     Whether a reader of its own forecasts what a model of <paramref name="type"/> does to HP and
    ///     block.
    /// </summary>
    public static bool IsForecast(Type type)
    {
        return forecast.Contains(type) || TurnReaders.Reads(type);
    }

    /// <summary>
    ///     Returns the methods with which a model of <paramref name="type"/> may act before the round is
    ///     over, apart from those the forecast runs itself. Only what a power, a relic, or an orb has of
    ///     its own can belong to nothing else, as a move or a card's own play does. Nobody gets a relic in
    ///     a round, so one that the game tells of nothing there has done all it does.
    /// </summary>
    public static IReadOnlyList<MethodInfo> ActingMethods(Type type)
    {
        return acting.GetOrAdd(
            type,
            static t => GameplayMods.IsCosmetic(t)
                || (t.IsAssignableTo(typeof(RelicModel)) && Hooks(t).All(h => IsElsewhere(h) && !idle.Contains(h.Name)))
                    ? []
                    : t
                        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Where(m => m is
                            {
                                IsSpecialName: false, DeclaringType.IsAbstract: false,
                            }
                            && (t.IsAssignableTo(typeof(PowerModel))
                                || t.IsAssignableTo(typeof(RelicModel))
                                || t.IsAssignableTo(typeof(OrbModel)))
                        )
                        .Union(Hooks(t))
                        .Where(m => !IsStage(m) && !idle.Contains(m.Name) && m.DeclaringType != typeof(object))
                        .ToList()
        );
    }

    /// <summary>
    ///     Whether a hook of <paramref name="listener"/> may do something before the round is over, apart
    ///     from the stages the forecast asks, when it runs in the fight as it is now, or once
    ///     <paramref name="played"/> has written down what it may. <paramref name="again"/> says that a
    ///     player may take another turn straight away.
    /// </summary>
    public static bool Acts(AbstractModel listener, ICombatState combat, bool again, PlayedCard? played = null)
    {
        return Acts(listener, combat, again, played, default(Terms));
    }

    /// <summary>
    ///     Whether a <paramref name="rule"/> of the run that <see cref="Acts(AbstractModel, ICombatState, bool, PlayedCard?)"/>
    ///     may do something to a player or a pet, or to an enemy in a way that they can feel. The death of
    ///     an enemy that it helps to live on isn't covered here.
    /// </summary>
    public static bool ReachesPlayers(AbstractModel rule, ICombatState combat, bool again, PlayedCard? played)
    {
        return Acts(rule, combat, again, played, new Terms { PassesEnemies = true });
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> may do something, or write something down, when the game runs
    ///     its <paramref name="hook"/> in the fight as it is now. The code of a mod's rule can do a great
    ///     deal there, and most often the run has given it nothing to do.
    /// </summary>
    public static bool MayAnswer(AbstractModel listener, ICombatState combat, string hook)
    {
        return ReactionsOf(listener.GetType()).ContainsKey(hook)
            && (LedgerListeners.IsFromGame(listener)
                || NotesIn([hook], listener, combat, null) is not
                {
                    Memory.Count: 0,
                });
    }

    /// <summary>
    ///     Returns a trace of the fields that <paramref name="listener"/> may write to when the game runs
    ///     any of its <paramref name="hooks"/> in the fight as it is now, each as unknown, or
    ///     <see langword="null"/> when it may do more than that. While nobody knows yet, it returns
    ///     <paramref name="meanwhile"/>.
    /// </summary>
    public static Trace? NotesIn(
        IReadOnlyList<string> hooks,
        AbstractModel listener,
        ICombatState combat,
        Trace? meanwhile
    )
    {
        return KnownAnswers.Get(
            combat,
            (nameof(NotesIn), listener, new KnownAnswers.Values([.. hooks])),
            meanwhile,
            Find
        );

        Trace? Find(Reads reads)
        {
            Shortcuts shortcuts = new();
            AnyMoment moment = new(FightCode.HolderOf(listener) ?? FirstPlayer(combat, reads), null, null);
            CodeTracer tracer = new(moment, reads) { Shortcuts = shortcuts };
            IReadOnlyDictionary<string, MethodInfo> answering = AnswersOf(listener.GetType());
            List<(MethodInfo, object?[])> answers = hooks
                .Where(answering.ContainsKey)
                .Select(h => (answering[h],
                        ArgumentsOf(answering[h], listener, combat, CombatSide.Player, reads, CodeTracer.Unknown))
                )
                .ToList();
            Trace? notes;
            do notes = Written(tracer, answers);
            while (notes?.Memory.Count != 0 && shortcuts.CanLookCloser());

            return notes;
        }

        // One hook can write down what makes another do more.
        static Trace? Written(CodeTracer tracer, IReadOnlyList<(MethodInfo, object?[])> answers)
        {
            Trace noted = Trace.Empty;
            int known;

            do
            {
                known = noted.Memory.Count;

                foreach ((MethodInfo hook, object?[] values) in answers)
                {
                    if (Follow(tracer, hook, values, noted) is not
                        {
                            Steps.Count: 0,
                        } trace)
                        return null;

                    noted = noted.Or(trace);
                }
            } while (noted.Memory.Count > known);

            return noted;
        }
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> may do something before the round is over by itself, and not
    ///     only to answer a card that is drawn.
    /// </summary>
    public static bool ActsWithoutDraws(AbstractModel listener, ICombatState combat, PlayedCard? played)
    {
        // Any turn will do, because this only asks whether it may.
        return Follow(listener, combat, true, played, new Terms { LeavesDraws = true });
    }

    /// <summary>
    ///     Whether <see cref="ReactionReader"/> follows all that <paramref name="listener"/> may do before
    ///     the round is over. Its other hooks then do nothing, and write down nothing that the ones it
    ///     follows could look up.
    /// </summary>
    public static bool IsFollowed(AbstractModel listener, ICombatState combat, bool again, PlayedCard? played)
    {
        return !Acts(listener, combat, again, played, new Terms { BesideFollowed = true });
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> acts, as <paramref name="terms"/> has it, with what is known
    ///     of the cards that move in the round.
    /// </summary>
    private static bool Acts(
        AbstractModel listener,
        ICombatState combat,
        bool again,
        PlayedCard? played,
        Terms terms
    )
    {
        MethodInfo[] all = Hooks(listener.GetType());
        return Follow(
            listener,
            combat,
            again,
            played,
            terms with
            {
                KnowsPiles = all.Any(SaysPile) && !MayTakeFromOwnPile(combat, again, played),
                LeavesDraws = all.Any(h => Draws.Answering.Contains(h.Name)) && !Draws.MayCome(combat, played),
            }
        );
    }

    private static bool Follow(
        AbstractModel listener,
        ICombatState combat,
        bool again,
        PlayedCard? played,
        Terms terms
    )
    {
        Deeds deeds = DeedsOf(listener, combat, again, played, terms);
        return deeds == Deeds.Any || (deeds == Deeds.LateGifts && MayUseLateGifts(combat, again, played));
    }

    /// <summary>
    ///     Whether anything of another mod may go by a power that changes attacks when that is given
    ///     after the last attack of the round. Whatever does something in the round or changes a number
    ///     may, and so may a power that a card or the move of an enemy still brings. None of the game's
    ///     own changes HP or block by such a power then.
    /// </summary>
    private static bool MayUseLateGifts(ICombatState combat, bool again, PlayedCard? played)
    {
        return MayUseGifts(
            combat,
            played,
            l => DeedsOf(l, combat, again, played, new Terms { AsksStages = true }) == Deeds.Any
        );
    }

    /// <summary>
    ///     Whether a stage of another mod may look up a power that a rule of the run gives in the round. It
    ///     would see the powers of the live fight. What a card or the move of an enemy still brings may too.
    /// </summary>
    public static bool MayLookUpPowers(ICombatState combat, PlayedCard? played)
    {
        return MayUseGifts(combat, played, l => LookupsOf(l, combat).Any(IsPowers));
    }

    private static bool MayUseGifts(ICombatState combat, PlayedCard? played, Func<AbstractModel, bool> uses)
    {
        return played?.Play.Steps?.OfType<CardPower>()
                .Any(p => !LedgerListeners.IsFromGame(PowerKeys.ModelOf(p.PowerId))) == true
            || combat.Enemies.Any(e => e.Monster?.NextMove is
                    { } move
                && FightCode.Of(move).Method.Module.Assembly != typeof(AbstractModel).Assembly)
            || combat
                .IterateHookListeners()
                .Any(l => l is not BadgeModel
                    && !LedgerListeners.IsFromGame(l)
                    && (l is CardModel { HasTurnEndInHandEffect: true } || uses(l))
                )
            || (GameplayMods.Any
                && combat
                    .IterateHookListeners()
                    .SelectMany(l => StagesOf(l.GetType()))
                    .Concat(shared)
                    .Concat(numbers)
                    .Distinct()
                    .Any(m => PatchReader.ChangesAnswer(combat, m)));
    }

    private static Deeds DeedsOf(
        AbstractModel listener,
        ICombatState combat,
        bool again,
        PlayedCard? played,
        Terms terms
    )
    {
        Trace before = played?.InDoubt ?? Trace.Empty;
        return KnownAnswers.GetAfter(
            combat,
            before,
            (nameof(Acts), listener, again, terms),
            terms.BesideFollowed ? Deeds.Any : Deeds.None,
            reads =>
            {
                Shortcuts shortcuts = new();
                Deeds deeds;
                do deeds = DeedsOf(listener, combat, again, before, reads, shortcuts, terms);
                while (deeds == Deeds.Any && shortcuts.CanLookCloser());

                return deeds;
            }
        );
    }

    /// <summary>
    ///     Whether a mod's model may move a card before the round is over. Only a mod knows of a pile of its
    ///     own, so without one, cards leave the game's piles alone.
    /// </summary>
    private static bool MayTakeFromOwnPile(ICombatState combat, bool again, PlayedCard? played)
    {
        Terms terms = new() { LeavesDraws = !Draws.MayCome(combat, played) };
        return combat
            .IterateHookListeners()
            .Any(l => !LedgerListeners.IsFromGame(l)
                && l is not BadgeModel
                && UnreadEffects.MayMoveCards(l.GetType())
                && Follow(l, combat, again, played, terms)
            );
    }

    /// <summary>
    ///     Whether the game tells <paramref name="hook"/> which pile a card has left.
    /// </summary>
    public static bool SaysPile(MethodInfo hook)
    {
        return Array.Exists(hook.GetParameters(), IsPileLeft);
    }

    /// <inheritdoc cref="SaysPile"/>
    public static bool IsPileLeft(ParameterInfo parameter)
    {
        return parameter.ParameterType == typeof(PileType) && parameter.Name == "oldPileType";
    }

    /// <summary>
    ///     Returns what <paramref name="follow"/> finds for a card that leaves any of the game's own piles,
    ///     or <see langword="null"/> when it finds nothing for one of them.
    /// </summary>
    public static Trace? InEachPile(Func<object?, Trace?> follow)
    {
        Trace? all = null;

        foreach (PileType pile in Enum.GetValues<PileType>())
        {
            if (follow((int)pile) is not
                { } trace)
                return null;

            all = all?.Or(trace) ?? trace;
        }

        return all;
    }

    private static Deeds DeedsOf(
        AbstractModel listener,
        ICombatState combat,
        bool again,
        Trace before,
        Reads reads,
        Shortcuts shortcuts,
        Terms terms
    )
    {
        Creature about = FightCode.HolderOf(listener) ?? FirstPlayer(combat, reads);
        Dictionary<((CombatSide, bool)?, bool, bool), (AnyMoment Moment, CodeTracer Tracer)> tracers = new();
        List<MethodInfo> round = Hooks(listener.GetType())
            .Where(h => (terms.AsksStages || !stages.Contains(h.Name))
                && !NextTurn.Contains(h.Name)
                && !(terms.BesideFollowed && ReactionReader.Follows(listener.GetType(), h.Name))
                && !(terms.LeavesDraws && Draws.Answering.Contains(h.Name))
                // The game runs these of a power only as it gives that to a creature.
                && !(listener is PowerModel
                    && h.Name is nameof(PowerModel.BeforeApplied) or nameof(PowerModel.AfterApplied))
                && (h.Name == nameof(AbstractModel.AfterShuffle)
                    ? MayShuffle(listener, combat, reads)
                    : !idle.Contains(h.Name) && !IsElsewhere(h))
            )
            .ToList();
        // The game only revives an Osty that is in the fight already.
        object?[] fallen = reads.NoteAll(() => combat.Allies.Where(c => c.Monster is Osty));
        object?[] anyone = [CodeTracer.Unknown];
        Trace noted = before;
        int known;

        // One hook can write down what makes another act.
        do
        {
            known = noted.Memory.Count;

            foreach (MethodInfo hook in round)
            {
                // Most hooks don't say whose turn it is, and the forecast ends before the players' next one.
                CombatSide[] sides = !SaysSide(hook) ? [CombatSide.Player] :
                    TurnOf(hook, CombatSide.Player) is { IsNext: true } ? [CombatSide.Enemy] :
                    [CombatSide.Player, CombatSide.Enemy];
                object?[] creatures = hook.Name == nameof(AbstractModel.AfterOstyRevived) ? fallen : anyone;

                foreach (object?[] values in sides
                    .SelectMany(s => creatures.Select(c => ArgumentsOf(hook, listener, combat, s, reads, c)))
                    .SelectMany(v => terms.PassesEnemies ? BySide(hook, v) : [v]))
                {
                    if ((terms.KnowsPiles && SaysPile(hook)
                            ? InEachPile(p => Pass(hook, LeftFrom(p, hook, values)))
                            : Pass(hook, values)) is not
                        { } trace)
                        return Deeds.Any;

                    noted = noted.Or(trace);
                }
            }
        } while (noted.Memory.Count > known);

        return terms.BesideFollowed && noted.Memory.Count > before.Memory.Count ? Deeds.Any :
            tracers.Values.Any(t => t.Moment.HasGivenLate) ? Deeds.LateGifts : Deeds.None;

        Trace? Pass(MethodInfo hook, object?[] values)
        {
            int turn = Array.FindIndex(hook.GetParameters(), p => p.ParameterType == typeof(CombatSide));
            CombatSide side = turn < 0 ? CombatSide.Player : (CombatSide)(int)values[turn + 1]!;
            // An enemy that comes back is no longer the one the forecast saw die.
            CodeTracer tracer = TracerFor(
                TurnOf(hook, side),
                terms.PassesEnemies && !IsAboutDeath(hook),
                side == CombatSide.Enemy && hook.Name.Contains("TurnEnd", StringComparison.Ordinal)
            );
            bool isTask = hook.ReturnType == typeof(Task);
            // The shortcuts go by the last trace, so that has to be the one that may stop.
            object? usual = isTask ? null : Follow(tracer, hook.GetBaseDefinition(), values)?.Result;
            Trace? trace = Follow(tracer, hook, values, noted);
            if (trace?.Steps.Count == 0 && (isTask || Equals(trace.Result, usual)))
                return trace;

            ForecastLog.Acts(listener, hook, trace is null ? tracer.Stopped : null);
            return null;
        }

        // The number of the round doesn't change for a turn that a player takes again.
        CodeTracer TracerFor((CombatSide Side, bool IsNext)? turn, bool passes, bool isAfter)
        {
            if (again && turn?.IsNext == true)
                turn = null;

            if (!tracers.TryGetValue((turn, passes, isAfter), out (AnyMoment, CodeTracer Tracer) found))
            {
                AnyMoment moment = new(about, null, null)
                {
                    Turn = turn,
                    PassesEnemies = passes,
                    IsAfterAttacks = isAfter,
                };
                tracers[(turn, passes, isAfter)] = found
                    = (moment, new CodeTracer(moment, reads) { Shortcuts = shortcuts });
            }

            return found.Tracer;
        }
    }

    /// <summary>
    ///     Returns <paramref name="values"/> for <paramref name="hook"/>, which is told of a card that has
    ///     left <paramref name="pile"/>.
    /// </summary>
    private static object?[] LeftFrom(object? pile, MethodInfo hook, object?[] values)
    {
        int place = Array.FindIndex(hook.GetParameters(), IsPileLeft) + 1;
        return [.. values[..place], pile, .. values[(place + 1)..]];
    }

    /// <summary>
    ///     Returns <paramref name="values"/> for <paramref name="hook"/> once for each side that a creature
    ///     it is told of can be on, or the owner of a power, where nothing says which. One that did something
    ///     may also be missing.
    /// </summary>
    private static IEnumerable<object?[]> BySide(MethodInfo hook, object?[] values)
    {
        IEnumerable<object?[]> all = [values];

        foreach (ParameterInfo told in hook.GetParameters().Where(p => values[p.Position + 1] == CodeTracer.Unknown))
        {
            object?[] each = told.ParameterType == typeof(Creature)
                ? told.Name is "target" or "creature"
                    ? [new AnyCreature(CombatSide.Player), new AnyCreature(CombatSide.Enemy)]
                    : [new AnyCreature(CombatSide.Player), new AnyCreature(CombatSide.Enemy), null]
                : told.ParameterType == typeof(PowerModel)
                    ? [new AnyModel(typeof(PowerModel), CombatSide.Player), new AnyModel(typeof(PowerModel), CombatSide.Enemy)]
                    : told.ParameterType == typeof(Player) ? [new AnyPlayer()] :
                    told.ParameterType == typeof(CardModel) && told.Name == "card"
                        ? [new AnyModel(typeof(CardModel), CombatSide.Player)] : [];
            if (each.Length > 0)
                all = all.SelectMany(v => each.Select(e => (object?[])[.. v[..(told.Position + 1)], e, .. v[(told.Position + 2)..]]));
        }

        return all;
    }

    private static bool IsAboutDeath(MethodInfo hook)
    {
        return hook.Name.Contains("Death", StringComparison.Ordinal)
            || hook.Name.Contains("Died", StringComparison.Ordinal)
            || hook.Name.Contains("Die", StringComparison.Ordinal);
    }

    private static bool SaysSide(MethodInfo hook)
    {
        return Array.Exists(hook.GetParameters(), p => p.ParameterType == typeof(CombatSide));
    }

    /// <summary>
    ///     Returns whose turn the game runs a <paramref name="hook"/> in, given that the hook says
    ///     <paramref name="side"/> if it says any, and whether the round has moved on by then, or
    ///     <see langword="null"/> when it can be any turn.
    /// </summary>
    private static (CombatSide Side, bool IsNext)? TurnOf(MethodInfo hook, CombatSide side)
    {
        return NextTurn.Contains(hook.Name) ? (CombatSide.Player, true) :
            !SaysSide(hook) ? null :
            (side, side == CombatSide.Player && !hook.Name.Contains("TurnEnd", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Whether a draw can run out the draw pile of the player who has
    ///     <paramref name="listener"/>, or of any when nobody does.
    /// </summary>
    private static bool MayShuffle(AbstractModel listener, ICombatState combat, Reads reads)
    {
        Creature? holder = FightCode.HolderOf(listener);
        return reads.Note(() => combat.Players.Any(p => (holder is null || p.Creature == holder)
                    && Draws.MayShuffle(p)
                )
            ) is true;
    }

    private static Creature FirstPlayer(ICombatState combat, Reads reads)
    {
        return (Creature)reads.Note(() => combat.PlayerCreatures[0])!;
    }

    /// <summary>
    ///     Returns what the game gives a <paramref name="hook"/> of <paramref name="listener"/> in the
    ///     turn of <paramref name="side"/>, as far as that is sure. The hook is told of
    ///     <paramref name="creature"/>.
    /// </summary>
    private static object?[] ArgumentsOf(
        MethodInfo hook,
        AbstractModel listener,
        ICombatState combat,
        CombatSide side,
        Reads reads,
        object? creature
    )
    {
        return hook
            .GetParameters()
            .Select(p => p.ParameterType == typeof(CombatSide) ? (int)side :
                p.ParameterType == hook.ReturnType ? Given :
                p.ParameterType.IsByRef ? new Variable(CodeTracer.Unknown) :
                p.ParameterType == typeof(ICombatState) ? combat :
                p.ParameterType == typeof(Creature) ? creature :
                p.Name == "participants" ? reads.NoteAll(() => combat.Creatures.Where(c => c.Side == side)) :
                CodeTracer.Unknown
            )
            .Prepend(listener)
            .ToArray();
    }

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        AnswersOf(type);
        LookupsOf(type);
        ActingMethods(type);
    }

    /// <summary>
    ///     Follows <paramref name="method"/> of <paramref name="type"/> without a fight to look at, which
    ///     reads the code of whatever it calls.
    /// </summary>
    public static void FollowBlind(MethodInfo method, Type type)
    {
        Follow(
            new CodeTracer(new CardVocabulary(null)),
            method,
            [
                .. method.IsStatic ? [] : new object?[] { new Stub(type) },
                .. method.GetParameters().Select(_ => CodeTracer.Unknown),
            ]
        );
    }

    /// <summary>
    ///     Forgets what rests on which mods are there and on their patches.
    /// </summary>
    public static void Forget()
    {
        acting.Clear();
        answers.Clear();
        hooks.Clear();
        reactions.Clear();
        lookups.Clear();
        written.Clear();
        EffectReach.Forget();
        ModelReader.Forget();
    }

    /// <summary>
    ///     Returns the hooks in which a model of <paramref name="type"/> may do something the forecast
    ///     doesn't know about, or may write down something that another of its hooks reads.
    /// </summary>
    public static IReadOnlyDictionary<string, MethodInfo> ReactionsOf(Type type)
    {
        return reactions.GetOrAdd(
            type,
            static t =>
            {
                // A badge only counts what happened, for the end of the run.
                if (t.IsAssignableTo(typeof(BadgeModel)) || IsForecast(t))
                    return new Dictionary<string, MethodInfo>();

                List<(MethodInfo Hook, Trace? Trace)> read = Hooks(t)
                    .Where(h => !IsStage(h) && !GivesAndTakesBack(h))
                    .Select(h => (h, Follow(new CodeTracer(new CardVocabulary(null)), h, t)))
                    .ToList();
                bool remembers = HasStages(t) || read.Any(r => r.Trace is null);
                return read
                    .Where(r => r.Trace is null || (remembers && r.Trace.Memory.Count > 0))
                    .ToDictionary(r => r.Hook.Name, r => r.Hook);
            }
        );
    }

    /// <summary>
    ///     Returns the hooks in <see cref="ReactionsOf"/> and those in which a model of
    ///     <paramref name="type"/> may raise another hook, as one that makes a card does.
    /// </summary>
    public static IReadOnlyDictionary<string, MethodInfo> AnswersOf(Type type)
    {
        return answers.GetOrAdd(
            type,
            static t =>
            {
                Dictionary<string, MethodInfo> found = new(ReactionsOf(t));
                foreach (MethodInfo hook in Hooks(t).Where(h => !found.ContainsKey(h.Name) && Raises(h, t)))
                    found[hook.Name] = hook;

                return found;
            }
        );

        static bool Raises(MethodInfo hook, Type type)
        {
            CardVocabulary vocabulary = new(null);
            return !IsStage(hook)
                && Follow(new CodeTracer(vocabulary), hook, type) is not null
                && vocabulary.Moves.Raised.Count > 0;
        }
    }

    /// <summary>
    ///     Returns what the stages of <paramref name="listener"/> look up. A mod's rule of the run can go
    ///     through all of the mod's code, so its stages are followed in the fight as it is now.
    /// </summary>
    public static IReadOnlySet<object> LookupsOf(AbstractModel listener, ICombatState combat)
    {
        if (listener is PowerModel || LedgerListeners.IsFromGame(listener) || FightCode.HolderOf(listener) is not null)
            return LookupsOf(listener.GetType());

        return KnownAnswers.Get(combat, (nameof(LookupsOf), listener), new HashSet<object>(), Find);

        IReadOnlySet<object> Find(Reads reads)
        {
            AnyMoment moment = new(FirstPlayer(combat, reads), null, null);
            CodeTracer tracer = new(moment, reads);
            return StagesOf(listener.GetType()).All(h =>
                Follow(
                    tracer,
                    h,
                    ArgumentsOf(h, listener, combat, CombatSide.Enemy, reads, CodeTracer.Unknown)
                ) is not null
            )
                ? moment.Asked
                : changing;
        }
    }

    /// <summary>
    ///     Returns the hooks of <paramref name="type"/> whose results the forecast asks the game for.
    /// </summary>
    public static IEnumerable<MethodInfo> StagesOf(Type type)
    {
        return Hooks(type).Where(h => stages.Contains(h.Name));
    }

    /// <summary>
    ///     Returns what the stages of a model of <paramref name="type"/> look up, where they miss what the
    ///     card changed: a power's type, the name of a property of a creature, or a field of the model. A
    ///     mod's stage can hand the question to the rest of its mod, or to a method of its base class that
    ///     the type overrides. A call that only the live objects can name may look up anything in
    ///     <see cref="changing"/>.
    /// </summary>
    public static IReadOnlySet<object> LookupsOf(Type type)
    {
        return lookups.GetOrAdd(
            type,
            static t =>
            {
                HashSet<object> used = [];
                foreach (MethodInfo stage in StagesOf(t))
                {
                    if (CodeSearch.Reaches(stage, 200, (_, code) => IsLost(code), called =>
                                OverrideFinder.IsOwnCode(called, t, typeof(AbstractModel).Assembly)
                                    ? [OverrideFinder.VersionIn(t, called)]
                                    : []
                        ))
                        used.UnionWith(changing);
                }

                return used;

                bool IsLost(IReadOnlyList<Instruction> code)
                {
                    used.UnionWith(code.Select(i => Lookup(i.Operand)).OfType<object>());
                    return code.Count == 0
                        || CodeSearch.CallsIn(code).Any(c => CodeSearch.IsReflection(c) || CodeSearch.RunsDelegate(c));
                }
            }
        );

        static object? Lookup(object? operand)
        {
            return operand switch
            {
                FieldInfo => operand,
                MethodInfo method when method.DeclaringType == typeof(Creature) =>
                    method.IsGenericMethod ? method.GetGenericArguments()[0] : method.Name,
                _ => null,
            };
        }
    }

    /// <summary>
    ///     Whether <paramref name="lookup"/>, one of <see cref="LookupsOf(Type)"/>, goes by a creature's
    ///     powers.
    /// </summary>
    public static bool IsPowers(object lookup)
    {
        return lookup is Type or "get_Powers" or nameof(Creature.HasPower) or nameof(Creature.GetPower)
            or nameof(Creature.GetPowerInstances) or nameof(Creature.GetPowerAmount);
    }

    /// <summary>
    ///     Whether <paramref name="lookup"/>, one of <see cref="LookupsOf(Type)"/>, goes by a creature's HP.
    /// </summary>
    public static bool IsHp(object lookup)
    {
        return lookup is $"get_{nameof(Creature.CurrentHp)}" or nameof(Creature.GetHpPercentRemaining);
    }

    /// <summary>
    ///     Returns the class of the model that <paramref name="field"/> belongs to, whether the model has it
    ///     or the data it keeps does, or <see langword="null"/> when it belongs to none.
    /// </summary>
    public static Type? ModelOf(FieldInfo field)
    {
        Type? model = field.DeclaringType;
        while (model?.IsAssignableTo(typeof(AbstractModel)) == false)
            model = model.DeclaringType;

        return model;
    }

    /// <summary>
    ///     Whether a stage writes to <paramref name="field"/>, which belongs to a model or to the data it
    ///     keeps.
    /// </summary>
    public static bool IsWrittenByStage(FieldInfo field)
    {
        return ModelOf(field) is
                { } model
            && written
                .GetOrAdd(
                    model,
                    static t => Hooks(t)
                        .Where(h => stages.Contains(h.Name))
                        .SelectMany(h => Instruction.Read(h))
                        .Where(i => i.Op == OpCodes.Stfld)
                        .Select(i => (FieldInfo)i.Operand!)
                        .ToHashSet()
                )
                .Contains(field);
    }

    /// <summary>
    ///     Whether the forecast knows everything that <paramref name="power"/> does to HP and block until
    ///     the round ends, once a card has given it to <paramref name="owner"/>. A power that gives
    ///     another one for a time counts only when that one does too.
    /// </summary>
    public static bool CanForecast(PowerModel power, Creature owner)
    {
        Type type = power.GetType();
        if (power.InstanceType != PowerInstanceType.None
            || (power is ITemporaryPower temporary
                && (Adds(power) is null || !CanForecast(temporary.InternallyAppliedPower, owner))))
            return false;

        return TurnReaders.ReadsGained(type)
            || askedByReaders.Contains(type)
            || (!TurnReaders.Reads(type)
                && !UnreadEffects.MayChangeHpOrBlock(type)
                && ReactionsOf(type).All(r => idle.Contains(r.Key) || WaitsForNextTurn(r.Value, type, owner)));
    }

    /// <summary>
    ///     Whether a power of <paramref name="type"/> changes nothing but its owner's attacks until the
    ///     forecast ends, as Strength does. Unpowered damage that a power deals in its owner's name as a
    ///     turn ends is no attack.
    /// </summary>
    public static bool OnlyChangesAttacks(Type type, ITracePoint at)
    {
        return HasHooks(type)
            && !IsForecast(type)
            && !type.IsAssignableTo(typeof(ITemporaryPower))
            && AnswersOf(type).Keys.All(idle.Contains)
            && EffectReach.Of(type, idle) == default(Reach)
            && !Answers(type, nameof(AbstractModel.ShouldClearBlock))
            && StagesOf(type).All(LeavesTheRest);

        bool LeavesTheRest(MethodInfo hook)
        {
            Stub self = new(type);
            PowerOwner owner = new();
            Trace held = Trace.Empty.With(self, "_owner", owner);
            return Same(null, CodeTracer.Unknown)
                && Same(new Stub(typeof(Creature)), CodeTracer.Unknown)
                && Same(owner, (int)ValueProp.Unpowered);

            bool Same(object? dealer, object? props)
            {
                object?[] values =
                [
                    self,
                    .. hook
                        .GetParameters()
                        .Select(p => p.ParameterType.IsByRef ? new Variable(CodeTracer.Unknown) :
                            p.Name == "dealer" ? dealer :
                            p.ParameterType == typeof(ValueProp) ? props :
                            p.ParameterType == hook.ReturnType ? Given : CodeTracer.Unknown
                        ),
                ];
                return at.Follow(hook, values, held) is
                    {
                        Steps.Count: 0,
                    } trace
                    && trace.Result != CodeTracer.Unknown
                    && Equals(trace.Result, at.Follow(hook.GetBaseDefinition(), values)?.Result);
            }
        }
    }

    /// <summary>
    ///     Whether a power that gives another for a time adds to it, rather than takes from it, or
    ///     <see langword="null"/> when it doesn't say.
    /// </summary>
    public static bool? Adds(PowerModel temporary)
    {
        return temporary is TemporaryThornsPower
            ? true
            : AccessTools.PropertyGetter(temporary.GetType(), "IsPositive")?.Invoke(temporary, null) as bool?;
    }

    /// <summary>
    ///     Whether a hook of a power does nothing before the players' next turn starts. The forecast ends
    ///     there, so a power given then changes nothing it shows.
    /// </summary>
    private static bool WaitsForNextTurn(MethodInfo hook, Type type, Creature owner)
    {
        if (NextTurn.Contains(hook.Name))
            return owner.IsPlayer;

        ParameterInfo[] parameters = hook.GetParameters();
        if (parameters.All(p => p.ParameterType != typeof(CombatSide)))
            return IsHarmless(null);

        bool ends = hook.Name.Contains("TurnEnd", StringComparison.Ordinal);
        return IsHarmless(CombatSide.Enemy) && (ends ? IsHarmless(CombatSide.Player) : owner.IsPlayer);

        bool IsHarmless(CombatSide? side)
        {
            Stub self = new(type);
            Stub attack = new(typeof(AttackCommand));
            // Only the other side attacks from here on, and the only cards drawn are the next hand.
            Trace before = Trace
                .Empty.With(self, "_owner", owner)
                .With(
                    attack,
                    "<Attacker>k__BackingField",
                    owner.CombatState!.Creatures.First(c => c.Side != owner.Side)
                );
            Trace? trace = Follow(
                new CodeTracer(new CardVocabulary(null)),
                hook,
                [
                    self,
                    .. parameters.Select(p => p.ParameterType == typeof(CombatSide) ? (int)side! :
                        p.ParameterType == typeof(AttackCommand) ? attack :
                        p.Name == "fromHandDraw" ? 1 : CodeTracer.Unknown
                    ),
                ],
                before
            );
            return trace is not null
                && trace.Steps.Count == 0
                && (!HasStages(type) || trace.Memory.Count == before.Memory.Count);
        }
    }

    /// <summary>
    ///     Whether the forecast asks a model of <paramref name="type"/> for anything.
    /// </summary>
    public static bool HasStages(Type type)
    {
        return Hooks(type).Any(h => stages.Contains(h.Name));
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> answers any hook with code of its own.
    /// </summary>
    public static bool HasHooks(Type type)
    {
        return Hooks(type).Length > 0;
    }

    /// <summary>
    ///     Whether another mod changes what a model answers the forecast's questions with when it has no
    ///     code of its own.
    /// </summary>
    public static bool IsPatched()
    {
        return shared.Any(OtherMods.IsPatched);
    }

    /// <summary>
    ///     Returns the hooks that a model of <paramref name="type"/> answers with code of its own.
    /// </summary>
    public static IReadOnlyList<MethodInfo> HooksOf(Type type)
    {
        return Hooks(type);
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> has code of its own for <paramref name="hook"/>.
    /// </summary>
    public static bool Answers(Type type, string hook)
    {
        return FindHook(type, hook) is not null;
    }

    /// <summary>
    ///     Returns the code that a model of <paramref name="type"/>, which <see cref="Answers"/> it, has
    ///     for <paramref name="hook"/>. A mod can have methods of its own by the same name.
    /// </summary>
    public static MethodInfo HookOf(Type type, string hook)
    {
        return FindHook(type, hook) ?? throw new MissingMethodException(type.Name, hook);
    }

    private static MethodInfo? FindHook(Type type, string name)
    {
        foreach (MethodInfo hook in Hooks(type))
        {
            if (hook.Name == name)
                return hook;
        }

        return null;
    }

    /// <summary>
    ///     Whether <paramref name="result"/> leaves things as they were. A hook that returns something
    ///     must return the value it was given.
    /// </summary>
    public static bool PassesOn(MethodInfo hook, object? result)
    {
        return hook.ReturnType == typeof(Task) || result == Given;
    }

    private static Trace? Follow(CodeTracer tracer, MethodInfo hook, Type type)
    {
        IEnumerable<object?> values = hook
            .GetParameters()
            .Select(p => p.ParameterType.IsByRef ? new Variable(CodeTracer.Unknown) :
                p.ParameterType == hook.ReturnType ? Given : CodeTracer.Unknown
            );
        Trace? trace = Follow(tracer, hook, [new Stub(type), .. values]);
        return trace?.Steps.Count == 0 && PassesOn(hook, trace.Result) ? trace : null;
    }

    /// <summary>
    ///     Traces <paramref name="method"/>, or returns <see langword="null"/> when it can't be read.
    /// </summary>
    public static Trace? Follow(
        CodeTracer tracer,
        MethodBase method,
        IReadOnlyList<object?> values,
        Trace? before = null
    )
    {
        try
        {
            return tracer.Trace(method, values, before);
        }
        catch (Exception ex)
        {
            // Another mod's code can name a type or a method that no longer exists.
            Log.Warn($"[VanillaPlusUI] Couldn't read {method.DeclaringType?.Name}.{method.Name}: {ex.Message}");
            ModEntry.Reports.Tell(ex);
            return null;
        }
    }

    /// <summary>
    ///     Whether the forecast runs the hook itself. Only the game's own stages are sure to change
    ///     nothing when they are asked.
    /// </summary>
    private static bool IsStage(MethodInfo hook)
    {
        return stages.Contains(hook.Name) && hook.DeclaringType!.Assembly == typeof(AbstractModel).Assembly;
    }

    /// <summary>
    ///     Whether the hook gives another power for a time, which the card's stages work out.
    /// </summary>
    private static bool GivesAndTakesBack(MethodInfo hook)
    {
        return hook.DeclaringType is
            {
                IsAbstract: true,
            } type
            && type.IsAssignableTo(typeof(ITemporaryPower))
            && type.Assembly == typeof(AbstractModel).Assembly;
    }

    /// <summary>
    ///     Returns the hooks that <paramref name="type"/> or a base of it answers.
    /// </summary>
    private static MethodInfo[] Hooks(Type type)
    {
        return hooks.GetOrAdd(
            type,
            static t => GameplayMods.IsCosmetic(t)
                ? []
                : t
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m is
                        {
                            IsVirtual: true, IsSpecialName: false,
                        }
                        && IsHook(m.GetBaseDefinition())
                        && m.DeclaringType != m.GetBaseDefinition().DeclaringType
                    )
                    .ToArray()
        );
    }

    /// <summary>
    ///     Whether the game runs <paramref name="hook"/> outside a round.
    /// </summary>
    private static bool IsElsewhere(MethodInfo hook)
    {
        return elsewhere.IsMatch(hook.Name);
    }

    private static bool IsHook(MethodInfo method)
    {
        return (method.IsPublic
                && method.DeclaringType == typeof(AbstractModel)
                && method.Name != nameof(AbstractModel.CompareTo))
            || (method.DeclaringType == typeof(PowerModel) && method.ReturnType == typeof(Task));
    }

    /// <summary>
    ///     The creature that has a power, which a plain <see cref="Stub"/> never equals.
    /// </summary>
    private sealed record PowerOwner() : Stub(typeof(Creature));

    /// <summary>
    ///     What a model may do before the round is over.
    /// </summary>
    private enum Deeds
    {
        /// <summary>Nothing that the question counts.</summary>
        None,

        /// <summary>
        ///     Nothing but give powers that only change attacks, after the last attack of the round.
        /// </summary>
        LateGifts,

        /// <summary>Anything else, or what nobody can read.</summary>
        Any,
    }

    /// <summary>
    ///     What a question of whether a model acts goes by.
    /// </summary>
    private readonly record struct Terms
    {
        /// <summary>
        ///     Whether a change to a number that the forecast asks for counts too.
        /// </summary>
        public bool AsksStages { get; init; }

        /// <summary>
        ///     Whether what <see cref="ReactionReader"/> follows is left out, and any note counts.
        /// </summary>
        public bool BesideFollowed { get; init; }

        /// <summary>Whether cards only leave the game's own piles.</summary>
        public bool KnowsPiles { get; init; }

        /// <summary>Whether nothing draws a card in the round.</summary>
        public bool LeavesDraws { get; init; }

        /// <summary>
        ///     Whether what only helps an enemy is left out.
        /// </summary>
        public bool PassesEnemies { get; init; }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Marks each number that a gameplay mod's patch may change, where the forecast plays the game's
///     code out itself: a turn, a move, a hit, a gain of block, a heal, a death, or a change to a
///     power. A patch that finds nothing to do in this fight leaves no mark.
/// </summary>
internal sealed class PatchReader : IReactiveReader
{
    private static readonly MethodInfo apply = AccessTools.FirstMethod(
        typeof(PowerCmd),
        m => m is
        {
            Name: nameof(PowerCmd.Apply), IsGenericMethod: false,
        }
    );

    private static readonly MethodInfo block = OnOne(nameof(CreatureCmd.GainBlock));
    private static readonly MethodInfo damage = OnOne(nameof(CreatureCmd.Damage));
    private static readonly MethodInfo heal = OnOne(nameof(CreatureCmd.Heal));
    private static readonly MethodInfo kill = OnOne(nameof(CreatureCmd.Kill));

    /// <summary>
    ///     What the game asks of a power only as an enemy in a co-op fight is given it, and never of one
    ///     that the enemy has already.
    /// </summary>
    private const string SCALES = nameof(PowerModel.GetScaledAmountForMultiplayer);

    /// <summary>
    ///     What the game runs between the end of the players' turn and the start of their next.
    /// </summary>
    private static readonly IReadOnlyList<MethodInfo> turns = AccessTools
        .GetDeclaredMethods(typeof(CombatManager))
        .Where(m => m.Name is "EndPlayerTurnPhaseOneInternal" or "EndPlayerTurnPhaseTwoInternal"
            or "SwitchFromPlayerToEnemySide" or "StartTurn" or "EndEnemyTurnInternal"
        )
        .ToList();

    private readonly ICombatState combat;
    private readonly Dictionary<Question, bool> known = new();
    private readonly CreatureMap map;
    private readonly PlayedCard? played;

    /// <summary>
    ///     Creates a reader. <paramref name="played"/> is the card being previewed, if there is one.
    /// </summary>
    public PatchReader(ICombatState combat, CreatureMap map, PlayedCard? played)
    {
        this.combat = combat;
        this.map = map;
        this.played = played;
    }

    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        if (!GameplayMods.Any)
            return [];

        Question? asked = change switch
        {
            HitLanded hit => new Question(damage, change.Creature) { Dealer = hit.Dealer },
            BlockGained or PowerChanged
            {
                PowerId: FightVocabulary.UNKNOWN_BLOCK,
            } => new Question(block, change.Creature) { Lives = true },
            Healed healed => new Question(heal, change.Creature) { Amount = healed.Amount, Lives = !healed.Revived },
            Died => new Question(kill, change.Creature),
            PowerChanged given when !PowerKeys.IsNote(given.PowerId) => new Question(apply, change.Creature)
            {
                Power = given.PowerId,
                IsNew = given.Delta > 0 && ledger[given.Creature].PowerAmount(given.PowerId) == given.Delta,
            },
            _ => null,
        };
        if (asked is null)
            return [];

        bool plays = step == RoundStep.CardPlay;
        // The game tells a hit that isn't the card's of no card, even while one is played.
        asked = asked with
        {
            IsAnswer = change.IsAnswer,
            Plays = plays && !(change is HitLanded any && !any.Flags.HasFlag(DamageFlags.Card)),
        };
        if (!known.TryGetValue(asked, out bool changes))
            known[asked] = changes = Changes(asked) || (asked.IsNew && IsScaleChanged(asked));

        if (!changes)
            return [];

        ForecastLog.IsPatched(asked.Command.Name, MethodsOf(asked));
        if (!plays)
            return ReachedBy(change, ledger).Select(c => new LeaveOut(c, asked.Command.Name));

        ForecastLog.RecallsChange(MethodsOf(asked));
        ForecastLog.Stops("what the card does");
        return [new NotPreviewed(played!.Card.Id.ToString())];
    }

    /// <summary>
    ///     Returns the creatures that the damage of a hit from <paramref name="dealer"/> on
    ///     <paramref name="target"/> may reach. It can move between a player and their pets, and Reflect
    ///     turns it on the dealer.
    /// </summary>
    public static IEnumerable<CreatureId> ReachedBy(CreatureId target, CreatureId? dealer, Ledger ledger)
    {
        CreatureId player = ledger[target].OwnerId ?? target;
        bool isReflected = ledger[target].PowerAmount(PowerKeys.Of<ReflectPower>()) > 0;
        return ledger
            .Creatures.Where(c => c.Id == player || c.OwnerId == player || (isReflected && c.Id == dealer))
            .Select(c => c.Id);
    }

    private static IEnumerable<CreatureId> ReachedBy(LedgerEvent change, Ledger ledger)
    {
        return change is HitLanded hit ? ReachedBy(hit.Creature, hit.Dealer, ledger) : [change.Creature];
    }

    private bool Changes(Question asked)
    {
        CardModel? card = asked.Plays ? played!.Card : null;
        IEnumerable<object?> arguments = asked
            .Command.GetParameters()
            .Select(p => p.Name switch
                {
                    "target" or "creature" => map[asked.Creature],
                    "dealer" => asked.Dealer is
                        { } dealer
                        ? map[dealer]
                        : null,
                    "power" => new Stub(PowerKeys.ModelOf(asked.Power!).GetType()),
                    "amount" when asked.Amount is
                        { } amount => (decimal)amount,
                    "cardSource" => card,
                    "cardPlay" when card is null => null,
                    _ => CodeTracer.Unknown,
                }
            );
        return Changes(
            asked.Command,
            map[asked.Creature],
            arguments,
            card,
            asked.Lives,
            played?.InDoubt ?? Trace.Empty,
            asked.IsAnswer
        );
    }

    /// <summary>
    ///     Whether another mod changes how much of a new power an enemy gets in a co-op fight.
    /// </summary>
    private bool IsScaleChanged(Question given)
    {
        Creature target = map[given.Creature];
        PowerModel power = PowerKeys.ModelOf(given.Power!);
        return target.IsEnemy
            && combat.Players.Count > 1
            && power.ShouldScaleInMultiplayer
            && Changes(
                ScaleOf(power),
                target,
                [new Stub(power.GetType()), combat, CodeTracer.Unknown, CodeTracer.Unknown, target, CodeTracer.Unknown]
            );
    }

    /// <summary>
    ///     Returns what sets how much of <paramref name="power"/> an enemy gets in co-op. Some powers also
    ///     have a static method by the same name.
    /// </summary>
    private static MethodInfo ScaleOf(PowerModel power)
    {
        return power.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).Single(m => m.Name == SCALES);
    }

    /// <summary>
    ///     Returns the methods whose patches can answer <paramref name="asked"/>.
    /// </summary>
    private static IEnumerable<MethodInfo> MethodsOf(Question asked)
    {
        return asked.IsNew ? [asked.Command, ScaleOf(PowerKeys.ModelOf(asked.Power!))] : [asked.Command];
    }

    /// <summary>
    ///     Whether another mod changes the move that <paramref name="monster"/> makes.
    /// </summary>
    public static bool ChangesMove(Creature monster, Lambda move)
    {
        return GameplayMods.Any
            && Keep(monster, (nameof(ChangesMove), monster, move), () => IsMoveChanged(monster, move));
    }

    private static bool IsMoveChanged(Creature monster, Lambda move)
    {
        object?[] targets = [CodeTracer.Unknown];
        return Changes(AccessTools.Method(typeof(Creature), nameof(Creature.TakeTurn)), monster, [monster])
            || Changes(
                AccessTools.Method(typeof(MonsterModel), nameof(MonsterModel.PerformMove)),
                monster,
                [monster.Monster]
            )
            || Changes(
                AccessTools.Method(typeof(MoveState), nameof(MoveState.PerformMove)),
                monster,
                [monster.Monster!.NextMove, .. targets]
            )
            || Changes(move.Method, monster, move.Method.IsStatic ? targets : [move.Target, .. targets]);
    }

    /// <summary>
    ///     Whether another mod changes the attacks of <paramref name="monster"/>.
    /// </summary>
    public static bool ChangesAttack(Creature monster)
    {
        return GameplayMods.Any && Keep(monster, (nameof(ChangesAttack), monster), () => IsAttackChanged(monster));
    }

    private static bool IsAttackChanged(Creature monster)
    {
        Stub attack = new(typeof(AttackCommand));
        return Changes(
            AccessTools.Method(typeof(AttackCommand), nameof(AttackCommand.Execute)),
            monster,
            [attack, CodeTracer.Unknown],
            before: Trace
                .Empty.With(attack, "<Attacker>k__BackingField", monster)
                .With(attack, "<ModelSource>k__BackingField", null)
        );
    }

    /// <summary>
    ///     Whether another mod changes what <paramref name="method"/> answers for anyone in the
    ///     <paramref name="combat"/> when no card is behind it.
    /// </summary>
    public static bool ChangesAnswer(ICombatState combat, MethodInfo method)
    {
        IEnumerable<object?> values = method
            .GetParameters()
            .Select(p => p.Name is "cardSource" or "cardPlay" ? null : CodeTracer.Unknown);
        return combat.Creatures.Any(c => Changes(method, c, method.IsStatic ? values : values.Prepend(CodeTracer.Unknown)));
    }

    /// <summary>
    ///     Asks about <paramref name="monster"/> once until the fight changes, while it is in one.
    /// </summary>
    private static bool Keep(Creature monster, object question, Func<bool> ask)
    {
        return monster.CombatState is
            { } combat
            ? KnownAnswers.Keep(combat, question, ask)
            : ask();
    }

    /// <summary>
    ///     Whether another mod changes what an orb of <paramref name="type"/> does once
    ///     <paramref name="owner"/> has channelled it in the round.
    /// </summary>
    public static bool ChangesOrb(Creature owner, Type type)
    {
        if (!GameplayMods.Any)
            return false;

        Stub orb = new(type);
        Trace held = Trace.Empty.With(orb, "_owner", owner.Player);
        return ModelCode
            .ActingMethods(type)
            .Any(m => Changes(m, owner, m.GetParameters().Select(_ => CodeTracer.Unknown).Prepend(orb), before: held));
    }

    /// <summary>
    ///     Returns what another mod changes for each creature whatever happens in the round: how the turns
    ///     go, and what the powers and relics there do in them.
    /// </summary>
    public IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> Find(
        IEnumerable<(AbstractModel Model, Creature Holder)> held
    )
    {
        if (!GameplayMods.Any)
            return new Dictionary<CreatureId, IReadOnlyList<string>>();

        List<(AbstractModel Model, Creature Holder)> all = held.ToList();
        // A rule of the run that acts leaves everyone in doubt already.
        bool areCommanded = all.Any(l => UnreadEffects.MayCommandOrbs(l.Model.GetType())
            && (LedgerListeners.IsFromGame(l.Model) || ModelCode.Acts(l.Model, combat, true, played))
        );
        List<(string Source, Creature Holder, Reach Reach)> models = all
            .Select(l => (l.Model, l.Holder, Methods: ModelCode
                .ActingMethods(l.Model.GetType())
                .Where(m => m.Name != SCALES
                    && !ModelCode.NextTurn.Contains(m.Name)
                    && (areCommanded || l.Model is not OrbModel || RunsByItself(m, l.Model))
                    && Changes(m, l.Holder, m.GetParameters().Select(_ => CodeTracer.Unknown).Prepend(l.Model))
                )
                .ToList())
            )
            .Where(l => l.Methods.Count > 0)
            .Select(l => (Named(l.Model.Id.ToString(), l.Methods), l.Holder, ReachOf(l.Model, l.Holder, l.Methods)))
            .ToList();
        return combat
            .Creatures.Select(c => (Id: CreatureMap.IdOf(c),
                Changed: (IReadOnlyList<string>)
                [
                    .. models
                        .Where(m => c == m.Holder || (c.Side == m.Holder.Side ? m.Reach.Friends : m.Reach.Foes))
                        .Select(m => m.Source),
                    .. turns
                        .Where(t => Changes(t, c, Enumerable.Repeat(CodeTracer.Unknown, t.GetParameters().Length + 1)))
                        .Select(t => Named(t.Name, [t])),
                ])
            )
            .Where(c => c.Changed.Count > 0)
            .ToDictionary(c => c.Id, c => c.Changed);

        static string Named(string source, IEnumerable<MethodInfo> patched)
        {
            ForecastLog.IsPatched(source, patched);
            return source;
        }
    }

    /// <summary>
    ///     Returns whom <paramref name="model"/> can change with what it does itself, and with what other
    ///     mods add to its <paramref name="methods"/>.
    /// </summary>
    private static Reach ReachOf(AbstractModel model, Creature holder, IEnumerable<MethodInfo> methods)
    {
        Type type = model.GetType();
        Reach reach = EffectReach.Of(type, UnreadEffects.Acting, true);
        reach = methods.SelectMany(OtherMods.On).Distinct().Aggregate(reach, (all, p) => all | EffectReach.Of(p));
        return UnreadEffects.WithMoves(reach, holder);
    }

    /// <summary>
    ///     Whether an <paramref name="orb"/> that nothing commands runs its <paramref name="method"/>
    ///     between two turns.
    /// </summary>
    private static bool RunsByItself(MethodInfo method, AbstractModel orb)
    {
        return method.Name switch
        {
            nameof(OrbModel.Evoke) => false,
            nameof(OrbModel.Passive) => UnreadEffects.TriggersItself(orb.GetType()),
            _ => true,
        };
    }

    private static bool Changes(
        MethodBase method,
        Creature about,
        IEnumerable<object?> arguments,
        CardModel? card = null,
        bool? lives = null,
        Trace? before = null,
        bool isAnswer = true
    )
    {
        object?[] values = [.. arguments];
        before ??= Trace.Empty;
        KnownAnswers.Values given = new(values);
        // One that has left the combat is asked about for the last time.
        return about.CombatState is
            { } combat
            ? KnownAnswers.Get(combat, (method, about, card, lives, isAnswer, given, KnownAnswers.Values.Of(before)), false, Find)
            : Find(null);

        bool Find(Reads? reads)
        {
            return new CodeTracer(new AnyMoment(about, card, lives) { IsAnswer = isAnswer }, reads)
                .IsChanged(method, values, before);
        }
    }

    private static MethodInfo OnOne(string command)
    {
        return AccessTools.FirstMethod(
            typeof(CreatureCmd),
            m => m.Name == command
                && m.GetParameters().Any(p => p.ParameterType == typeof(Creature))
                && m.GetParameters().Any(p => p.Name is "amount" or "force")
        );
    }

    /// <summary>
    ///     A command that does something to <paramref name="Creature"/>, with what else the forecast knows
    ///     of it. <see cref="Plays"/> says that the card being previewed is behind it.
    /// </summary>
    private sealed record Question(MethodInfo Command, CreatureId Creature)
    {
        public int? Amount { get; init; }
        public CreatureId? Dealer { get; init; }

        /// <inheritdoc cref="LedgerEvent.IsAnswer"/>
        public bool IsAnswer { get; init; }

        /// <summary>
        ///     Whether the creature didn't have any of <see cref="Power"/> before.
        /// </summary>
        public bool IsNew { get; init; }

        public bool? Lives { get; init; }
        public bool Plays { get; init; }
        public string? Power { get; init; }
    }
}

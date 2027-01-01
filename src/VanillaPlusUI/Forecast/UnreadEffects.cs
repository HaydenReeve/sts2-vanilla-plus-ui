using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Finds the powers, relics, orbs, and cards that can change HP or block between the end of the
///     players' turn and the start of their next, and that no reader forecasts. A listener that only
///     changes damage needs no entry, because the forecast's damage already goes through it.
/// </summary>
/// <remarks>
///     It reads what each type's hooks call, without running them, so it can't tell an effect that
///     waits for a condition from one that is about to act. It leaves out powers given to creatures
///     and summoned pets, and what answers a hit or a death, which <see cref="ReactionReader"/> marks
///     as it happens.
/// </remarks>
internal static class UnreadEffects
{
    /// <summary>
    ///     The hooks the game calls from the end of the players' turn to the start of their next, and the
    ///     ones it calls when a creature is hit or gains block in between.
    /// </summary>
    private static readonly string[] hooks =
    [
        "AfterAutoPostPlayPhaseEntered", "BeforeSideTurnEndVeryEarly", "BeforeSideTurnEndEarly",
        "BeforeSideTurnEnd", "BeforeFlush", "BeforeFlushLate", "AfterFlush", "AfterSideTurnEnd",
        "AfterSideTurnEndLate", "BeforeSideTurnStart", "AfterBlockCleared", "AfterSideTurnStart",
        "AfterSideTurnStartLate", "BeforeDamageReceived", "AfterDamageReceivedLate", "AfterCurrentHpChanged",
        "BeforeBlockGained", "AfterBlockGained", "AfterCardDrawnEarly", "AfterCardDrawn", "AfterShuffle",
        "AfterDiedToDoom", "BeforeTurnEndOrbTrigger", "OnTurnEndInHand",
    ];

    // The clean-up puts fields above properties, so what other fields read has to be a field.
    private static readonly string[] acting =
    [
        .. hooks, nameof(AbstractModel.AfterCardExhausted), nameof(AbstractModel.AfterCardDiscarded),
        nameof(AbstractModel.AfterCardGeneratedForCombat), nameof(AbstractModel.AfterPowerAmountChanged),
        nameof(AbstractModel.AfterStarsGained), nameof(AbstractModel.AfterOrbChanneled),
        nameof(PowerModel.AfterRemoved),
    ];

    /// <summary>
    ///     The hooks that answer block, as Juggernaut does with damage.
    /// </summary>
    private static readonly string[] blocked =
        [nameof(AbstractModel.BeforeBlockGained), nameof(AbstractModel.AfterBlockGained)];

    /// <summary>
    ///     The hooks above, and those that answer what one of them starts.
    /// </summary>
    public static IReadOnlyCollection<string> Acting => acting;

    /// <summary>
    ///     The hooks above, and every other one that <see cref="ReactionReader"/> has something answer.
    /// </summary>
    public static IReadOnlyCollection<string> Answering { get; } =
    [
        .. acting, .. ReactionReader.TurnHooks, .. ReactionReader.AnswerHooks,
        nameof(AbstractModel.BeforePowerAmountChanged), nameof(AbstractModel.AfterOrbEvoked),
        nameof(AbstractModel.BeforeDeath), nameof(AbstractModel.AfterDeath),
        nameof(AbstractModel.AfterPreventingDeath),
    ];

    private static readonly HashSet<string> creatureChanges =
    [
        nameof(CreatureCmd.Damage), nameof(CreatureCmd.GainBlock), nameof(CreatureCmd.LoseBlock),
        nameof(CreatureCmd.Heal), nameof(CreatureCmd.Kill), nameof(CreatureCmd.SetCurrentHp),
        nameof(CreatureCmd.SetMaxAndCurrentHp), nameof(CreatureCmd.SetMaxHp), nameof(CreatureCmd.GainMaxHp),
        nameof(CreatureCmd.LoseMaxHp),
    ];

    private static readonly OverrideFinder finder = new(typeof(AbstractModel).Assembly, hooks, ChangesHpOrBlock);

    private static readonly OverrideFinder orbs = new(
        typeof(AbstractModel).Assembly,
        ReactionReader.TurnHooks,
        CommandsOrbs
    );

    private static readonly OverrideFinder orbsElsewhere = new(
        typeof(AbstractModel).Assembly,
        hooks.Except(ReactionReader.TurnHooks),
        CommandsOrbs
    );

    /// <summary>
    ///     What has an orb act, or channels or evokes one, by itself, or as it answers something.
    /// </summary>
    private static readonly OverrideFinder orbCommands = new(
        typeof(AbstractModel).Assembly,
        [
            .. acting, nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterDamageGiven),
            nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterDeath),
            nameof(AbstractModel.AfterOrbEvoked),
        ],
        CommandsOrbs
    );

    /// <summary>
    ///     What moves a card, or has an orb act that may hold one.
    /// </summary>
    private static readonly OverrideFinder movers = new(
        typeof(AbstractModel).Assembly,
        [
            .. acting, nameof(AbstractModel.AfterBlockBroken), nameof(AbstractModel.AfterDamageGiven),
            nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterDeath),
            nameof(AbstractModel.AfterOrbEvoked),
        ],
        m => m.DeclaringType == typeof(CardPileCmd) || m.DeclaringType == typeof(CardCmd) || CommandsOrbs(m)
    );

    private static readonly OverrideFinder withoutOrbs = new(
        typeof(AbstractModel).Assembly,
        hooks,
        m => ChangesHpOrBlock(m) && !CommandsOrbs(m)
    );

    /// <summary>
    ///     What gives a power while the enemies' turn is still to come. The readers know what each of the
    ///     game's own models gives then, and none of what a mod's does.
    /// </summary>
    private static readonly OverrideFinder givers = new(
        typeof(AbstractModel).Assembly,
        [.. hooks.TakeWhile(h => h != nameof(AbstractModel.AfterBlockCleared))],
        ReactionReader.GivesPower
    );

    /// <summary>
    ///     What changes HP or block, or gives a power, as it goes. Code that takes away its own power
    ///     follows that.
    /// </summary>
    private static readonly OverrideFinder endings = new(
        typeof(AbstractModel).Assembly,
        [nameof(PowerModel.AfterRemoved)],
        m => ChangesHpOrBlock(m) || ReactionReader.GivesPower(m)
    );

    private static readonly OverrideFinder triggers = new(
        typeof(AbstractModel).Assembly,
        [.. hooks, nameof(PowerModel.AfterRemoved)],
        TriggersOrb
    );

    /// <summary>
    ///     What plays a card or attacks by itself.
    /// </summary>
    private static readonly OverrideFinder players = new(
        typeof(AbstractModel).Assembly,
        [.. hooks, nameof(AbstractModel.AfterDamageGiven), nameof(AbstractModel.AfterDamageReceived)],
        m => m.DeclaringType == typeof(DamageCmd)
            || ((m.DeclaringType == typeof(CardCmd) || m.DeclaringType == typeof(CardPileCmd))
                && m.Name.StartsWith("AutoPlay", StringComparison.Ordinal))
    );

    private static readonly (OverrideFinder Starts, OverrideFinder Answers) discards = Chain(
        typeof(CardCmd),
        nameof(CardCmd.Discard),
        nameof(AbstractModel.AfterCardDiscarded)
    );

    private static readonly (OverrideFinder Starts, OverrideFinder Answers) creates = Chain(
        typeof(CardPileCmd),
        "AddGenerated",
        nameof(AbstractModel.AfterCardGeneratedForCombat)
    );

    private static readonly (OverrideFinder Starts, OverrideFinder Answers) forges = Chain(
        typeof(ForgeCmd),
        nameof(ForgeCmd.Forge),
        nameof(AbstractModel.AfterCardGeneratedForCombat)
    );

    /// <summary>
    ///     What draws cards, some of it when its holder is hurt or something dies. Corrosive Wave answers with poison.
    /// </summary>
    private static readonly (OverrideFinder Starts, OverrideFinder Answers) draws = (
        new OverrideFinder(
            typeof(AbstractModel).Assembly,
            [.. hooks, nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterDeath)],
            m => m.DeclaringType == typeof(CardPileCmd) && m.Name == nameof(CardPileCmd.Draw)
        ),
        new OverrideFinder(
            typeof(AbstractModel).Assembly,
            [nameof(AbstractModel.AfterCardDrawn)],
            m => ChangesHpOrBlock(m) || (m.DeclaringType == typeof(PowerCmd) && m.Name == nameof(PowerCmd.Apply))
        ));

    /// <summary>
    ///     What moves cards, or gives powers or stars at a turn boundary, each with what may answer it.
    /// </summary>
    private static readonly IReadOnlyList<(OverrideFinder Starts, OverrideFinder Answers)> chains =
    [
        Chain(typeof(CardCmd), nameof(CardCmd.Exhaust), nameof(AbstractModel.AfterCardExhausted)), discards, creates,
        Chain(typeof(CardCmd), nameof(CardCmd.Transform), nameof(AbstractModel.AfterCardGeneratedForCombat)),
        Chain(typeof(Shiv), nameof(Shiv.CreateInHand), nameof(AbstractModel.AfterCardGeneratedForCombat)),
        forges, draws,
        // ReactionReader follows the powers that the other hooks give.
        Chain(
            typeof(PowerCmd),
            nameof(PowerCmd.Apply),
            nameof(AbstractModel.AfterPowerAmountChanged),
            hooks.Except(ReactionReader.TurnHooks)
        ),
        Chain(typeof(PlayerCmd), nameof(PlayerCmd.GainStars), nameof(AbstractModel.AfterStarsGained)),
    ];

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        Acts(type);
        ActsOnOrbsAlone(type);
        EffectReach.Of(type, Acting);
        _ = EffectReach.Of(type, blocked);
        Draws.ReadAhead(type);

        foreach ((OverrideFinder starts, OverrideFinder answers) in chains)
        {
            starts.Matches(type);
            answers.Matches(type);
        }
    }

    /// <summary>
    ///     Returns the model identifiers of what may change each creature that the forecast can't work
    ///     out, once <paramref name="played"/> has been. What a creature has itself always counts.
    ///     <paramref name="again"/> says that a player takes another turn straight away.
    /// </summary>
    public static IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> Find(
        ICombatState combat,
        bool again,
        PlayedCard? played = null
    )
    {
        List<Creature> living = combat.Creatures.Where(c => c.IsAlive).ToList();
        Dictionary<Creature, List<string>> found = living.ToDictionary(c => c, _ => new List<string>());
        // What belongs to no creature, such as a rule of the run, can reach them all, unless its code shows
        // that it leaves the players alone.
        ILookup<bool, string> rules = combat
            .IterateHookListeners()
            .Where(l => l is not BadgeModel
                && FightCode.HolderOf(l) is null
                && !TurnReaders.Reads(l)
                && ModelCode.Acts(l, combat, again, played)
            )
            .ToLookup(l => ModelCode.ReachesPlayers(l, combat, again, played), l => l.Id.ToString());
        // This goes through every card and listener in the fight, and a fight can have hundreds of cards that ask.
        Lazy<int> most = new(() => Draws.Most(combat, played));

        foreach (Creature creature in living)
        {
            IEnumerable<AbstractModel> held = creature.Powers;
            if (creature.Player is
                { } player)
                held = held.Concat(HeldBy(player));

            held = held.Where(MayAct).ToList();
            List<CardModel> cards = creature.Player?.PlayerCombatState?.AllCards.Where(MayAct).ToList() ?? [];
            IReadOnlySet<Type> answers = Chained(
                held.Select(m => m.GetType()),
                () => HasSly(creature.Player),
                cards.Select(c => c.GetType()),
                ForgesWithAnother(creature)
            );
            IEnumerable<AbstractModel> unread = held
                .Concat(cards.Where(c => answers.Contains(c.GetType())))
                .Where(m => answers.Contains(m.GetType())
                    || (!TurnReaders.Reads(m)
                        && m is not SpeedsterPower
                        && Acts(m.GetType())
                        // A mod's model often waits for a turn, or for something it writes down itself.
                        && (m is not (RelicModel or PowerModel)
                            || LedgerListeners.IsFromGame(m)
                            || (ModelCode.Acts(m, combat, again, played)
                                && !(MayFollow(m.GetType()) && ModelCode.IsFollowed(m, combat, again, played)))))
                );

            foreach (AbstractModel model in unread)
            {
                Reach reach = WithMoves(EffectReach.Of(model.GetType(), Acting), creature);
                // An orb that a mod adds may only write something down for when it is evoked.
                bool isIdle = model is OrbModel && reach == default(Reach);
                Mark(creature, reach, !isIdle, model.Id.ToString());
            }

            continue;

            // A reader forecasts what answers block, but only the block that the forecast knows of.
            void Mark(Creature holder, Reach reach, bool itself, string source)
            {
                foreach (Creature reached in living.Where(c =>
                             c == holder ? itself : c.Side == holder.Side ? reach.Friends : reach.Foes
                         ))
                {
                    if (found[reached].Contains(source))
                        continue;

                    found[reached].Add(source);
                    if (!reach.Blocks)
                        continue;

                    foreach (PowerModel power in reached.Powers)
                        Mark(reached, WithMoves(EffectReach.Of(power.GetType(), blocked), reached), false, source);
                }
            }

            bool MayAct(AbstractModel model)
            {
                return !Draws.WaitsForDraws(model.GetType()) || Draws.MaySetOff(model, creature, combat, most.Value);
            }
        }

        return found
            .Select(f => (Id: CreatureMap.IdOf(f.Key), Sources: f
                .Value.Concat(rules[true])
                .Concat(f.Key.IsEnemy ? rules[false] : [])
                .Distinct()
                .ToList())
            )
            .Where(f => f.Sources.Count > 0)
            .ToDictionary(f => f.Id, f => (IReadOnlyList<string>)f.Sources);
    }

    /// <summary>
    ///     Returns <paramref name="reach"/> with the other players, when <paramref name="holder"/> is one and
    ///     may change an enemy. Its move can turn out another way then, or never come.
    /// </summary>
    public static Reach WithMoves(Reach reach, Creature holder)
    {
        return reach.Foes && holder.Side == CombatSide.Player ? Reach.All : reach;
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> has code that can change HP or block between the end
    ///     of the players' turn and the start of their next. Cacophony has 33 cards to go when it is
    ///     given, and Speedster leaves out the hand that is drawn then.
    /// </summary>
    public static bool MayChangeHpOrBlock(Type type)
    {
        return !type.IsAssignableTo(typeof(CacophonyPower))
            && !type.IsAssignableTo(typeof(SpeedsterPower))
            && Acts(type);
    }

    /// <summary>
    ///     Whether a relic or a power of <paramref name="type"/>, which another mod adds, changes HP or
    ///     block in a way that <see cref="ReactionReader"/> can follow. What triggers an orb, or has a
    ///     card or an attack played, isn't one.
    /// </summary>
    public static bool MayFollow(Type type)
    {
        return (type.IsAssignableTo(typeof(RelicModel)) || type.IsAssignableTo(typeof(PowerModel)))
            && type.Assembly != typeof(AbstractModel).Assembly
            && !GameplayMods.IsCosmetic(type)
            && (finder.Matches(type) || HasEnding(type))
            && !triggers.Matches(type)
            && !players.Matches(type);
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> may give a power while the enemies' turn is still to
    ///     come.
    /// </summary>
    public static bool MayGive(Type type, RoundStep step)
    {
        return givers.Matches(type) || (step <= RoundStep.EnemyActions && HasEnding(type));
    }

    /// <summary>
    ///     Whether a power of <paramref name="type"/>, which another mod adds, does something as it goes,
    ///     in a way that <see cref="ReactionReader"/> can follow while its owner lives.
    /// </summary>
    public static bool ActsAsItGoes(Type type)
    {
        return HasEnding(type) && MayFollow(type);
    }

    /// <summary>
    ///     Whether <paramref name="type"/> is a power that matches <see cref="endings"/>. A relic has a
    ///     method of the same name, which never runs in a round.
    /// </summary>
    private static bool HasEnding(Type type)
    {
        return type.IsAssignableTo(typeof(PowerModel)) && endings.Matches(type);
    }

    private static bool Acts(Type type)
    {
        return !GameplayMods.IsCosmetic(type)
            && ((finder.Matches(type) && !ReactionReader.FollowsOrbs(type))
                || (type.Assembly != typeof(AbstractModel).Assembly
                    && (givers.Matches(type) || triggers.Matches(type) || HasEnding(type))));
    }

    /// <summary>
    ///     Whether all that a model of <paramref name="type"/> can do to HP or block between two turns goes
    ///     through the game's commands for orbs, in the hooks that <see cref="ReactionReader"/> follows.
    /// </summary>
    public static bool ActsOnOrbsAlone(Type type)
    {
        return orbs.Matches(type) && !orbsElsewhere.Matches(type) && !withoutOrbs.Matches(type);
    }

    /// <summary>
    ///     Whether <paramref name="method"/> triggers an orb without one of the game's commands, as only
    ///     the orbs themselves do in the game.
    /// </summary>
    public static bool TriggersOrb(MethodBase method)
    {
        return method.DeclaringType == typeof(OrbModel) && method.Name == nameof(OrbModel.TriggerPassive);
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> may have an orb act, or channel or evoke one, between
    ///     the end of the players' turn and the start of their next.
    /// </summary>
    public static bool MayCommandOrbs(Type type)
    {
        return orbCommands.Matches(type);
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> may move a card between the end of the players' turn
    ///     and the start of their next.
    /// </summary>
    public static bool MayMoveCards(Type type)
    {
        return movers.Matches(type);
    }

    /// <summary>
    ///     Whether an orb of <paramref name="type"/> has its passive act as a turn ends or starts.
    /// </summary>
    public static bool TriggersItself(Type type)
    {
        return triggers.Matches(type);
    }

    private static bool CommandsOrbs(MethodBase method)
    {
        return method.DeclaringType == typeof(OrbCmd);
    }

    /// <summary>
    ///     Returns those of the <paramref name="held"/> types that change HP or block when another of them
    ///     moves a card or gives a power at a turn boundary, as Feel No Pain does with Toasty Mittens.
    ///     Those that discard a card count too when it may have Sly, which plays it: when
    ///     <paramref name="sly"/> says so, or when another of them creates cards. The holder's
    ///     <paramref name="cards"/> can answer, but start nothing. <paramref name="forge"/> says that
    ///     something else forges for the holder.
    /// </summary>
    public static IReadOnlySet<Type> Chained(
        IEnumerable<Type> held,
        Func<bool> sly,
        IEnumerable<Type> cards,
        bool forge = false
    )
    {
        List<Type> types = held.Distinct().ToList();
        List<Type> all = types.Union(cards).ToList();
        List<Type> discarding = types.Where(discards.Starts.Matches).ToList();
        return chains
            .Where(c => (forge && c == forges) || types.Any(t => c.Starts.Matches(t) && !TurnReaders.Reads(t)))
            .SelectMany(c => all.Where(c.Answers.Matches))
            // Every listener in the fight has a say in whether a card has Sly, so this asks only for a discard.
            .Concat(discarding.Count > 0 && (types.Any(creates.Starts.Matches) || sly()) ? discarding : [])
            .ToHashSet();
    }

    /// <summary>
    ///     Whether another player forges at a turn boundary and has Hammer Time, which then forges for
    ///     <paramref name="creature"/> too.
    /// </summary>
    private static bool ForgesWithAnother(Creature creature)
    {
        return creature is
            {
                IsPlayer: true,
                CombatState:
                { } combat,
            }
            && combat.Players.Any(p => p.Creature != creature
                && p.Creature.IsAlive
                && p.Creature.HasPower<HammerTimePower>()
                && p.Creature.Powers.Concat(HeldBy(p)).Any(m => forges.Starts.Matches(m.GetType()))
            );
    }

    /// <summary>
    ///     Whether <paramref name="player"/> has a card with Sly anywhere in this fight.
    /// </summary>
    public static bool HasSly(Player? player)
    {
        return player?.PlayerCombatState?.AllCards.Any(c => c.IsSlyThisTurn) == true;
    }

    private static (OverrideFinder Starts, OverrideFinder Answers) Chain(
        Type commands,
        string start,
        string answer,
        IEnumerable<string>? at = null
    )
    {
        Assembly game = typeof(AbstractModel).Assembly;
        return (
            new OverrideFinder(
                game,
                at ?? hooks,
                m => m.DeclaringType == commands && m.Name.StartsWith(start, StringComparison.Ordinal)
            ), new OverrideFinder(game, [answer], ChangesHpOrBlock));
    }

    /// <summary>
    ///     Returns what <paramref name="player"/> has, apart from powers, that may act on its own between
    ///     two turns.
    /// </summary>
    public static IEnumerable<AbstractModel> HeldBy(Player player)
    {
        // The hand reader knows every card of the game's own.
        IEnumerable<CardModel> cards = PileType.Hand.GetPile(player).Cards.Where(c => !LedgerListeners.IsFromGame(c));
        // Some cards play themselves from the exhaust pile, and one from the top of the draw pile, whose
        // order is hidden.
        IEnumerable<CardModel> piled = PileType
            .Exhaust.GetPile(player)
            .Cards.Where(c => !c.HasTurnEndInHandEffect && c is not IAmInvincible)
            .Concat(PileType.Draw.GetPile(player).Cards.OfType<IAmInvincible>());
        // A mod's card can play itself as it is drawn, and the order of the pile is hidden.
        IEnumerable<CardModel> drawn = PileType
            .Draw.GetPile(player)
            .Cards.Concat(PileType.Discard.GetPile(player).Cards)
            .Where(c => !LedgerListeners.IsFromGame(c) && Draws.WaitsForDraws(c.GetType()) && Draws.MayBeDrawn(c));
        return [.. LedgerListeners.RelicsOf(player), .. player.PlayerCombatState?.OrbQueue.Orbs ?? [], .. cards, .. piled, .. drawn];
    }

    /// <summary>
    ///     Whether a call to <paramref name="method"/> can change HP or block.
    /// </summary>
    public static bool ChangesHpOrBlock(MethodBase method)
    {
        Type? type = method.DeclaringType;
        return (type == typeof(CreatureCmd) && creatureChanges.Contains(method.Name))
            || (type == typeof(DamageCmd) && method.Name == nameof(DamageCmd.Attack))
            // Osty comes back with what is summoned, or gains it.
            || (type == typeof(OstyCmd) && method.Name == nameof(OstyCmd.Summon))
            || (type == typeof(CardCmd) && method.Name == nameof(CardCmd.AutoPlay))
            || (type == typeof(CardPileCmd) && method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile))
            || (type == typeof(OrbCmd)
                && method.Name is nameof(OrbCmd.Channel) or nameof(OrbCmd.EvokeNext) or nameof(OrbCmd.EvokeLast)
                    or nameof(OrbCmd.Passive))
            // Nobody can say what a mod runs through reflection without a name to go by.
            || CodeSearch.IsReflection(method);
    }
}

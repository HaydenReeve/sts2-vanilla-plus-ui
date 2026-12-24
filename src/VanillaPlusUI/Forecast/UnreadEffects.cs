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
        "AfterSideTurnStartLate", "AfterEnergyReset", "AfterEnergyResetLate", "BeforeHandDraw",
        "BeforeHandDrawLate", "AfterPlayerTurnStartEarly", "AfterPlayerTurnStart", "AfterPlayerTurnStartLate",
        "AfterAutoPrePlayPhaseEnteredEarly", "AfterAutoPrePlayPhaseEntered", "AfterAutoPrePlayPhaseEnteredLate",
        "BeforeDamageReceived", "AfterDamageReceivedLate", "AfterCurrentHpChanged", "BeforeBlockGained",
        "AfterBlockGained", "AfterCardDrawnEarly", "AfterCardDrawn", "AfterShuffle", "AfterDiedToDoom",
        "BeforeTurnEndOrbTrigger", "AfterTurnStartOrbTrigger", "OnTurnEndInHand",
    ];

    private static readonly HashSet<string> creatureChanges =
    [
        nameof(CreatureCmd.Damage), nameof(CreatureCmd.GainBlock), nameof(CreatureCmd.LoseBlock),
        nameof(CreatureCmd.Heal), nameof(CreatureCmd.Kill), nameof(CreatureCmd.SetCurrentHp),
        nameof(CreatureCmd.SetMaxAndCurrentHp), nameof(CreatureCmd.SetMaxHp), nameof(CreatureCmd.GainMaxHp),
        nameof(CreatureCmd.LoseMaxHp),
    ];

    private static readonly OverrideFinder finder = new(typeof(AbstractModel).Assembly, hooks, ChangesHpOrBlock);

    /// <summary>
    ///     What gives a power while the enemies' turn is still to come. The readers know what each of the
    ///     game's own models gives then, and none of what a mod's does.
    /// </summary>
    private static readonly OverrideFinder givers = new(
        typeof(AbstractModel).Assembly,
        [.. hooks.TakeWhile(h => h != nameof(AbstractModel.AfterBlockCleared))],
        m => m.DeclaringType == typeof(PowerCmd) && m.Name is nameof(PowerCmd.Apply) or nameof(PowerCmd.ModifyAmount)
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
    ///     What draws cards apart from the next hand, some of it when its holder is hurt or something
    ///     dies. Corrosive Wave answers with poison.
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
    ///     What moves cards, or gives powers, stars, or orbs at a turn boundary, each with what may answer
    ///     it.
    /// </summary>
    private static readonly IReadOnlyList<(OverrideFinder Starts, OverrideFinder Answers)> chains =
    [
        Chain(typeof(CardCmd), nameof(CardCmd.Exhaust), nameof(AbstractModel.AfterCardExhausted)), discards, creates,
        Chain(typeof(CardCmd), nameof(CardCmd.Transform), nameof(AbstractModel.AfterCardGeneratedForCombat)),
        Chain(typeof(Shiv), nameof(Shiv.CreateInHand), nameof(AbstractModel.AfterCardGeneratedForCombat)),
        // One card plays itself from the exhaust pile right after what a turn's start exhausts.
        Chain(typeof(CardCmd), nameof(CardCmd.Exhaust), nameof(AbstractModel.AfterAutoPrePlayPhaseEnteredEarly)),
        forges, draws, Chain(typeof(PowerCmd), nameof(PowerCmd.Apply), nameof(AbstractModel.AfterPowerAmountChanged)),
        Chain(typeof(PlayerCmd), nameof(PlayerCmd.GainStars), nameof(AbstractModel.AfterStarsGained)),
        Chain(typeof(OrbCmd), nameof(OrbCmd.Channel), nameof(AbstractModel.AfterOrbChanneled)),
    ];

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        Acts(type);

        foreach ((OverrideFinder starts, OverrideFinder answers) in chains)
        {
            starts.Matches(type);
            answers.Matches(type);
        }
    }

    /// <summary>
    ///     Returns the model identifiers of what each creature holds that the forecast can't work out,
    ///     once <paramref name="played"/> has been.
    /// </summary>
    public static IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> Find(
        ICombatState combat,
        PlayedCard? played = null
    )
    {
        Dictionary<CreatureId, IReadOnlyList<string>> found = new();
        // What belongs to no creature, such as a rule of the run, can reach them all.
        List<string> rules = combat
            .IterateHookListeners()
            .Where(l => l is not BadgeModel
                && FightCode.HolderOf(l) is null
                && !TurnReaders.Reads(l)
                && ModelCode.Acts(l, combat)
            )
            .Select(l => l.Id.ToString())
            .ToList();

        foreach (Creature creature in combat.Creatures.Where(c => c.IsAlive))
        {
            IEnumerable<AbstractModel> held = creature.Powers.Where(p => MayAct(p, played));
            if (creature.Player is
                { } player)
                held = held.Concat(HeldBy(player));

            held = held.ToList();
            List<CardModel> cards = creature.Player?.PlayerCombatState?.AllCards.ToList() ?? [];
            IReadOnlySet<Type> answers = Chained(
                held.Select(m => m.GetType()),
                () => HasSly(creature.Player),
                cards.Select(c => c.GetType()),
                ForgesWithAnother(creature)
            );
            List<string> unread = held
                .Concat(cards.Where(c => answers.Contains(c.GetType())))
                .Where(m => answers.Contains(m.GetType())
                    || (!TurnReaders.Reads(m) && m is not SpeedsterPower && Acts(m.GetType()))
                )
                .Select(m => m.Id.ToString())
                .Concat(rules)
                .Distinct()
                .ToList();

            if (unread.Count > 0)
                found[CreatureMap.IdOf(creature)] = unread;
        }

        return found;
    }

    /// <summary>
    ///     Whether <paramref name="power"/> may do something before the forecast ends, where its state
    ///     says more than its code.
    /// </summary>
    private static bool MayAct(PowerModel power, PlayedCard? played)
    {
        return power switch
        {
            SpinnerPower => SpinsForHp(power, played),
            // It hits once this many more cards are drawn, and no hand holds more than the most.
            CacophonyPower => power.DynamicVars.Cards.IntValue <= CardPile.MaxCardsInHand,
            _ => true,
        };
    }

    /// <summary>
    ///     Whether the Glass that <paramref name="spinner"/> channels as the next turn starts does
    ///     anything by then. It needs a full queue, which evokes an orb to make room, or an empty one,
    ///     where Loop triggers the new orb.
    /// </summary>
    private static bool SpinsForHp(PowerModel spinner, PlayedCard? played)
    {
        if (spinner.Owner.Player?.PlayerCombatState?.OrbQueue is not
            { } queue)
            return false;

        CreatureId owner = CreatureMap.IdOf(spinner.Owner);
        int orbs = queue.Orbs.Count + (played?.Play.Owner == owner ? played.Channelled.Count : 0);
        bool loops = spinner.Owner.HasPower<LoopPower>()
            || played?.Play.Steps?.OfType<CardPower>().Any(p => p.PowerId == PowerKeys.Of<LoopPower>()) == true;
        // The game adds the first slot for a player who has none.
        return orbs + spinner.Amount > Math.Max(1, queue.Capacity) || (orbs == 0 && loops);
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

    private static bool Acts(Type type)
    {
        return finder.Matches(type) || (type.Assembly != typeof(AbstractModel).Assembly && givers.Matches(type));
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

    private static (OverrideFinder Starts, OverrideFinder Answers) Chain(Type commands, string start, string answer)
    {
        Assembly game = typeof(AbstractModel).Assembly;
        return (
            new OverrideFinder(
                game,
                hooks,
                m => m.DeclaringType == commands && m.Name.StartsWith(start, StringComparison.Ordinal)
            ), new OverrideFinder(game, [answer], ChangesHpOrBlock));
    }

    private static IEnumerable<AbstractModel> HeldBy(Player player)
    {
        // The hand reader knows every card of the game's own.
        IEnumerable<CardModel> cards = PileType
            .Hand.GetPile(player)
            .Cards.Where(c => !LedgerListeners.IsFromGame(c));
        // Some cards play themselves from the exhaust pile, and one from the top of the draw pile, whose
        // order is hidden.
        IEnumerable<CardModel> piled = PileType
            .Exhaust.GetPile(player)
            .Cards.Where(c => !c.HasTurnEndInHandEffect && c is not IAmInvincible)
            .Concat(PileType.Draw.GetPile(player).Cards.OfType<IAmInvincible>());
        // No hand is large enough to run a draw pile of ten cards out, so nothing shuffles.
        IEnumerable<RelicModel> relics = LedgerListeners
            .RelicsOf(player)
            .Where(r => r is not TheAbacus || PileType.Draw.GetPile(player).Cards.Count < CardPile.MaxCardsInHand);
        return [.. relics, .. player.PlayerCombatState?.OrbQueue.Orbs ?? [], .. cards, .. piled];
    }

    /// <summary>
    ///     Whether a call to <paramref name="method"/> can change HP or block.
    /// </summary>
    public static bool ChangesHpOrBlock(MethodBase method)
    {
        Type? type = method.DeclaringType;
        return (type == typeof(CreatureCmd) && creatureChanges.Contains(method.Name))
            || (type == typeof(DamageCmd) && method.Name == nameof(DamageCmd.Attack))
            || (type == typeof(CardCmd) && method.Name == nameof(CardCmd.AutoPlay))
            || (type == typeof(CardPileCmd) && method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile))
            || (type == typeof(OrbCmd)
                && method.Name is nameof(OrbCmd.Channel) or nameof(OrbCmd.EvokeNext) or nameof(OrbCmd.EvokeLast)
                    or nameof(OrbCmd.Passive));
    }
}

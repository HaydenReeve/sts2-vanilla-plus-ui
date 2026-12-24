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
using MegaCrit.Sts2.Core.MonsterMoves.Intents;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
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
///     and summoned pets.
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
        "BeforeDamageReceived", "AfterDamageReceived", "AfterDamageReceivedLate", "AfterDamageGiven",
        "AfterCurrentHpChanged", "BeforeBlockGained", "AfterBlockGained", "AfterBlockBroken",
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

    private static readonly OverrideFinder givenFinder = new(
        typeof(AbstractModel).Assembly,
        hooks,
        m => ChangesHpOrBlock(m) || (m.DeclaringType == typeof(OstyCmd) && m.Name == nameof(OstyCmd.Summon))
    );

    /// <summary>
    ///     Returns the model identifiers of what each creature holds that the forecast can't work out.
    /// </summary>
    public static IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> Find(ICombatState combat)
    {
        Dictionary<CreatureId, IReadOnlyList<string>> found = new();

        foreach (Creature creature in combat.Creatures.Where(c => c.IsAlive))
        {
            IEnumerable<AbstractModel> held = creature.Powers;
            if (creature.Player is
                { } player)
                held = held.Concat(HeldBy(player));

            List<string> unread = held
                .Where(m => !TurnReaders.Reads(m) && finder.Matches(m.GetType()))
                .Concat(HealingMove(creature))
                .Select(m => m.Id.ToString())
                .Distinct()
                .ToList();

            if (unread.Count > 0)
                found[CreatureMap.IdOf(creature)] = unread;
        }

        return found;
    }

    /// <summary>
    ///     Whether a model of <paramref name="type"/> has code that can change HP or block, or a summon's
    ///     HP, between the end of the players' turn and the start of their next.
    /// </summary>
    public static bool MayChangeHpOrBlock(Type type)
    {
        return givenFinder.Matches(type);
    }

    private static IEnumerable<AbstractModel> HeldBy(Player player)
    {
        // The hand reader knows every card of the game's own.
        IEnumerable<CardModel> cards = PileType
            .Hand.GetPile(player)
            .Cards.Where(c => c.HasTurnEndInHandEffect && !LedgerListeners.IsFromGame(c));
        // Some cards play themselves from the exhaust pile, and the draw pile's order is hidden.
        IEnumerable<CardModel> exhausted = PileType.Exhaust.GetPile(player).Cards.Where(c => !c.HasTurnEndInHandEffect);
        return [.. player.Relics, .. player.PlayerCombatState?.OrbQueue.Orbs ?? [], .. cards, .. exhausted];
    }

    /// <summary>
    ///     Returns the monster itself when its next move heals, because the move declares no amount.
    /// </summary>
    private static IEnumerable<AbstractModel> HealingMove(Creature creature)
    {
        return creature.Monster is
                { } monster
            && IntentReader.Has<HealIntent>(creature)
                ? [monster]
                : [];
    }

    private static bool ChangesHpOrBlock(MethodBase method)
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

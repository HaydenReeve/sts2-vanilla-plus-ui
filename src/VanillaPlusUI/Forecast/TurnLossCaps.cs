using System;
using System.Collections.Generic;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     The game's effects that cap the HP their owner loses in a turn: Beating Remnant and Hardened
///     Shell. Each keeps its own count of the HP lost so far, which the ledger holds beside the
///     owner's powers.
/// </summary>
/// <remarks>
///     The game starts Beating Remnant's count again as its owner's side starts a turn, and Hardened
///     Shell's as either side does.
/// </remarks>
internal static class TurnLossCaps
{
    private static readonly string shell = PowerKeys.Of<HardenedShellPower>();
    private static readonly string lostToShell = $"{shell} HP lost this turn";
    private static readonly string lostToRemnant = $"{ModelDb.GetId<BeatingRemnant>()} HP lost this turn";

    private static readonly AccessTools.FieldRef<BeatingRemnant, decimal> remnantCountRef
        = AccessTools.FieldRefAccess<BeatingRemnant, decimal>("_damageReceivedThisTurn");

    private static readonly Type shellData = AccessTools.Inner(typeof(HardenedShellPower), "Data");

    private static readonly AccessTools.FieldRef<object, decimal> shellCountRef
        = AccessTools.FieldRefAccess<decimal>(shellData, "damageReceivedThisTurn");

    /// <summary>
    ///     Whether <paramref name="key"/> names a count rather than a power.
    /// </summary>
    public static bool IsCount(string key)
    {
        return key == lostToShell || key == lostToRemnant;
    }

    /// <summary>
    ///     Returns the readers that keep each count up to date.
    /// </summary>
    public static IReadOnlyList<TurnLossCounter> Counters(CreatureMap map)
    {
        return
        [
            new TurnLossCounter(
                lostToShell,
                creature => creature.PowerAmount(shell) > 0,
                RoundStep.EnemyTurnStartBefore,
                RoundStep.PlayerTurnStartBefore
            ),
            new TurnLossCounter(
                lostToRemnant,
                creature => RemnantOf(map[creature.Id]) is not null,
                RoundStep.PlayerTurnStartBefore
            ),
        ];
    }

    /// <summary>
    ///     Returns <paramref name="state"/> with the live counts of <paramref name="creature"/>.
    /// </summary>
    public static CreatureState WithLiveCounts(CreatureState state, Creature creature)
    {
        if (creature.GetPower<HardenedShellPower>() is
            { } power)
            state = state.WithPowerDelta(lostToShell, (int)LiveCount(power));

        if (RemnantOf(creature) is
            { } relic)
            state = state.WithPowerDelta(lostToRemnant, (int)remnantCountRef(relic));

        return state;
    }

    /// <summary>
    ///     Returns <paramref name="listener"/>, or a detached clone with the count in
    ///     <paramref name="ledger"/> when it caps the HP its owner loses in a turn and that count differs.
    /// </summary>
    public static AbstractModel WithCount(AbstractModel listener, Ledger ledger)
    {
        switch (listener)
        {
            case HardenedShellPower
                {
                    IsMutable: true,
                } power when LedgerListeners.OwnerOf(power) is
                    { } owner
                && CreatureMap.TryIdOf(owner) is
                    { } id
                && ledger.Contains(id)
                && ledger[id].PowerAmount(lostToShell) is var lost
                && lost != LiveCount(power):
                object data = Activator.CreateInstance(shellData, true)!;
                shellCountRef(data) = lost;
                return LedgerListeners.CloneOf(power, owner, power.Amount, data);

            case BeatingRemnant
                {
                    IsMutable: true,
                } relic when CreatureMap.TryIdOf(relic.Owner?.Creature) is
                    { } id
                && ledger.Contains(id)
                && ledger[id].PowerAmount(lostToRemnant) is var lost
                && lost != remnantCountRef(relic):
                BeatingRemnant clone = (BeatingRemnant)relic.MutableClone();
                remnantCountRef(clone) = lost;
                return clone;

            default:
                return listener;
        }
    }

    private static decimal LiveCount(HardenedShellPower power)
    {
        return shellCountRef(LedgerListeners.DataOf(power)!);
    }

    private static BeatingRemnant? RemnantOf(Creature creature)
    {
        return creature.Player?.GetRelic<BeatingRemnant>();
    }
}

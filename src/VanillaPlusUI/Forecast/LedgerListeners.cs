using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     The run and the combat to hand the game's dispatchers. The damage and HP-loss dispatchers walk
///     the run's hook listeners, and the redirect dispatchers walk the combat's.
/// </summary>
internal sealed record HookStates(IRunState Run, ICombatState Combat);

/// <summary>
///     Hands the game's own dispatchers the hook listeners as the forecast has them. While every
///     creature's powers and life match the start of the round, those are the live run and combat.
///     Otherwise each gets a <see cref="StandIn"/> that lists the game's listeners in the game's
///     order, swaps each changed power for a detached clone with the forecast's amount, and leaves out
///     each spent power and each power of a creature the forecast has killed, unless the game keeps
///     that power after its owner's death. A power from another mod keeps its live amount, and goes
///     with its owner. A dead enemy's monster leaves the list too, as the game removes the enemy from
///     the combat.
/// </summary>
/// <remarks>
///     The dispatchers run with every mod's patches on them, so a mod that changes their result
///     changes the forecast as it changes the hit. A clone never joins a creature, and its owner and
///     amount are written on the clone alone, so the game never sees it. It shares the live power's
///     internal data, which the damage methods only read. A power held as several instances, such as
///     Covered, keeps its live instances, because the ledger holds only their sum.
/// </remarks>
internal sealed class LedgerListeners
{
    private static readonly AccessTools.FieldRef<PowerModel, int> amountRef
        = AccessTools.FieldRefAccess<PowerModel, int>("_amount");

    private static readonly AccessTools.FieldRef<PowerModel, Creature?> ownerRef
        = AccessTools.FieldRefAccess<PowerModel, Creature?>("_owner");

    private static readonly AccessTools.FieldRef<PowerModel, object?> internalDataRef
        = AccessTools.FieldRefAccess<PowerModel, object?>("_internalData");

    private readonly Ledger baseline;
    private readonly Dictionary<string, HookStates> byChange = new();
    private readonly ICombatState combat;

    private readonly HookStates live;
    private readonly IRunState run;
    private Ledger? lastLedger;
    private HookStates lastStates;

    public LedgerListeners(IRunState run, ICombatState combat, Ledger baseline)
    {
        this.run = run;
        this.combat = combat;
        this.baseline = baseline;
        live = new HookStates(run, combat);
        lastStates = live;
    }

    /// <summary>
    ///     Reads a power's owner without the game's guard, which throws on a canonical model.
    /// </summary>
    public static Creature? OwnerOf(PowerModel power)
    {
        return ownerRef(power);
    }

    /// <summary>Reads a power's internal data.</summary>
    public static object? DataOf(PowerModel power)
    {
        return internalDataRef(power);
    }

    /// <summary>
    ///     Returns a clone of <paramref name="power"/> that never joins <paramref name="owner"/>.
    /// </summary>
    public static PowerModel CloneOf(PowerModel power, Creature owner, int amount, object? data)
    {
        PowerModel clone = (PowerModel)power.MutableClone();
        ownerRef(clone) = owner;
        internalDataRef(clone) = data;
        amountRef(clone) = amount;
        return clone;
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> is one of the game's own. The game's previews never call
    ///     the methods outside the damage calculation, so another mod's version of one may do more than
    ///     read, and the forecast leaves it alone.
    /// </summary>
    public static bool IsFromGame(AbstractModel listener)
    {
        return listener.GetType().Assembly == typeof(AbstractModel).Assembly;
    }

    /// <summary>
    ///     Returns the run and combat whose hook listeners match <paramref name="ledger"/>.
    /// </summary>
    public HookStates For(Ledger ledger)
    {
        if (!ReferenceEquals(ledger, lastLedger))
        {
            lastLedger = ledger;
            lastStates = Lookup(ledger);
        }

        return lastStates;
    }

    private HookStates Lookup(Ledger ledger)
    {
        string change = ChangeKey(ledger);
        if (change.Length == 0)
            return live;

        if (!byChange.TryGetValue(change, out HookStates? states))
        {
            states = new HookStates(
                StandIn.For(
                    run,
                    nameof(IRunState.IterateHookListeners),
                    Build(run.IterateHookListeners(combat), ledger)
                ),
                StandIn.For(
                    combat,
                    nameof(ICombatState.IterateHookListeners),
                    Build(combat.IterateHookListeners(), ledger)
                )
            );
            byChange[change] = states;
        }

        return states;
    }

    /// <summary>
    ///     Names every way the ledger differs from the start of the round, or returns an empty key when it
    ///     doesn't.
    /// </summary>
    private string ChangeKey(Ledger ledger)
    {
        List<string> parts = new();

        foreach (CreatureState creature in ledger.Creatures.Where(c => baseline.Contains(c.Id)))
        {
            CreatureState start = baseline[creature.Id];
            if (ReferenceEquals(creature.Powers, start.Powers) && creature.IsAlive == start.IsAlive)
                continue;

            if (start.IsAlive && !creature.IsAlive)
                parts.Add($"{creature.Id.Value}:dead");

            foreach (string key in creature.Powers.Keys.Union(start.Powers.Keys))
            {
                int amount = creature.PowerAmount(key);
                int startAmount = start.PowerAmount(key);
                if (amount == startAmount)
                    continue;

                if (startAmount == 0 && !TurnLossCaps.IsCount(key))
                {
                    // A power gained mid-round has no live model to clone, so the forecast shows as not previewed.
                    throw new NotSupportedException($"The forecast can't yet add {key} to a creature mid-round.");
                }

                parts.Add($"{creature.Id.Value}:{key}={amount}");
            }
        }

        return string.Join(";", parts);
    }

    private List<AbstractModel> Build(IEnumerable<AbstractModel> source, Ledger ledger)
    {
        List<AbstractModel> listeners = new();

        foreach (AbstractModel listener in source)
        {
            if (listener is MonsterModel monster
                && CreatureMap.TryIdOf(monster.Creature) is
                    { } monsterId
                && ledger.Contains(monsterId)
                && !ledger[monsterId].IsAlive)
            {
                // The game removes a dead enemy from the combat, so its monster stops listening.
                continue;
            }

            if (listener is not PowerModel
                {
                    IsMutable: true,
                } power
                || OwnerOf(power) is not
                    { } owner
                || CreatureMap.TryIdOf(owner) is not
                    { } id
                || !ledger.Contains(id)
                || !baseline.Contains(id))
            {
                listeners.Add(listener);
                continue;
            }

            bool fromGame = IsFromGame(power);
            if (!ledger[id].IsAlive && (!fromGame || power.ShouldPowerBeRemovedAfterOwnerDeath()))
                continue;

            string key = PowerKeys.Of(power);
            int amount = ledger[id].PowerAmount(key);

            if (!fromGame || amount == baseline[id].PowerAmount(key) || owner.Powers.Count(p => p.Id == power.Id) > 1)
            {
                listeners.Add(listener);
                continue;
            }

            PowerModel clone = CloneOf(power, owner, amount, DataOf(power));
            if (!clone.ShouldRemoveDueToAmount())
                listeners.Add(clone);
        }

        return listeners.ConvertAll(l => TurnLossCaps.WithCount(l, ledger));
    }
}

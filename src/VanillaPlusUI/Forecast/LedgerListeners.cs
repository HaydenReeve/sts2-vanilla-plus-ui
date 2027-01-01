using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     The run and the combat to hand the game's dispatchers. The damage and HP-loss dispatchers walk
///     the run's hook listeners, and the redirect dispatchers walk the combat's.
/// </summary>
internal sealed record HookStates(IRunState Run, ICombatState Combat)
{
    /// <summary>
    ///     The creatures to hand the dispatchers in place of the game's own, if any.
    /// </summary>
    public IReadOnlyDictionary<Creature, Creature> Copies { get; init; } = new Dictionary<Creature, Creature>();
}

/// <summary>
///     Hands the game's own dispatchers the hook listeners as the forecast has them. The run and the
///     combat each get a <see cref="StandIn"/> that lists the game's listeners in the game's order.
///     Once a creature's powers or life differ from the start of the round, it swaps each changed
///     power for a detached clone with the forecast's amount, adds one for each power a creature has
///     gained since, after those it had, and leaves out each spent power and each power of a creature
///     the forecast has killed, unless the game keeps that power after its owner's death. A power from
///     another mod goes with its owner. A dead enemy's monster leaves the list too, as the game
///     removes the enemy from the combat.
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

    private static readonly AccessTools.FieldRef<Creature, int> hpRef
        = AccessTools.FieldRefAccess<Creature, int>("_currentHp");

    private static readonly AccessTools.FieldRef<Creature, List<PowerModel>> powersRef
        = AccessTools.FieldRefAccess<Creature, List<PowerModel>>("_powers");

    private static readonly Func<object, object> memberwiseClone
        = AccessTools.MethodDelegate<Func<object, object>>(AccessTools.Method(typeof(object), nameof(MemberwiseClone)));

    /// <summary>What copying a power runs.</summary>
    private static readonly string[] copying = ["DeepCloneFields", "AfterCloned", "InitInternalData"];

    private static readonly ConcurrentDictionary<Type, bool> copyable = new();

    private readonly Ledger baseline;
    private readonly Dictionary<string, HookStates> byChange = new();
    private readonly ICombatState combat;

    /// <summary>
    ///     The listeners as the round begins, which the game lists again each time it is asked.
    /// </summary>
    private readonly HookStates live;

    /// <summary>
    ///     The powers that a creature has gained, by all that it has by then.
    /// </summary>
    private readonly Dictionary<(CreatureId, ImmutableSortedDictionary<string, int>), List<PowerModel>> gained = new();

    private readonly CreatureMap map;

    private readonly IRunState run;
    private Ledger? damageLedger;
    private HookStates damageStates;
    private Ledger? lastLedger;
    private HookStates lastStates;

    /// <summary>
    ///     What in the fight may change damage by a creature's HP, as Undying Sigil does.
    /// </summary>
    public IReadOnlyList<AbstractModel> HpReaders { get; }

    /// <summary>
    ///     The damage of each hit, by the card that modifiers see on it and the listeners asked.
    /// </summary>
    public Dictionary<(DamageRequest, CardModel?, HookStates), decimal> Damages { get; } = new();

    /// <summary>
    ///     The HP that each amount of a hit comes to in one phase, and the powers that changed it.
    /// </summary>
    public Dictionary<(DamageRequest, CardModel?, CreatureId, decimal, HpLossPhase, HookStates),
        (decimal Result, IReadOnlyList<PowerRef> Spenders)> HpLosses { get; } = new();

    /// <summary>
    ///     What each modifier does, by the listeners asked and what was asked of them.
    /// </summary>
    public Dictionary<(HookStates, object), IReadOnlyList<Modifier>> Modifiers { get; } = new();

    /// <summary>
    ///     Creates the listeners for every forecast that starts from <paramref name="baseline"/>.
    /// </summary>
    public LedgerListeners(IRunState run, ICombatState combat, CreatureMap map, Ledger baseline)
    {
        this.run = run;
        this.combat = combat;
        this.map = map;
        this.baseline = baseline;
        bool isPatched = ModelCode.IsPatched();
        List<AbstractModel> listeners = run.IterateHookListeners(combat).Where(MayAnswer).ToList();
        live = StatesOf(listeners, combat.IterateHookListeners().Where(MayAnswer).ToList());
        lastStates = live;
        damageStates = live;
        HpReaders = listeners.Where(l => ModelCode.LookupsOf(l, combat).Any(ModelCode.IsHp)).ToList();

        // Every card in every pile listens, and almost none has code for it.
        bool MayAnswer(AbstractModel listener)
        {
            return listener is not CardModel || isPatched || ModelCode.HasHooks(listener.GetType());
        }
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
    ///     Whether copying a power of <paramref name="type"/> runs only the game's code. One that would
    ///     run another mod's keeps its live amount.
    /// </summary>
    public static bool CanCopy(Type type)
    {
        return copyable.GetOrAdd(
            type,
            static t => copying.All(m => AccessTools.Method(t, m).DeclaringType!.Assembly == typeof(PowerModel).Assembly
            )
        );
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
    ///     Returns the relics of <paramref name="player"/> that still work. A melted one stays in the list
    ///     and does nothing.
    /// </summary>
    public static IEnumerable<RelicModel> RelicsOf(Player player)
    {
        return player.Relics.Where(r => !r.IsMelted);
    }

    /// <summary>
    ///     Returns the run and combat whose hook listeners match <paramref name="ledger"/>.
    /// </summary>
    public HookStates For(Ledger ledger)
    {
        if (!ReferenceEquals(ledger, lastLedger))
        {
            // Most effects change HP or block alone.
            if (lastLedger is null || !HasSameListeners(ledger, lastLedger))
                lastStates = Lookup(ledger);

            lastLedger = ledger;
        }

        return lastStates;
    }

    private static bool HasSameListeners(Ledger one, Ledger other)
    {
        if (one.Creatures.Length != other.Creatures.Length)
            return false;

        for (int i = 0; i < one.Creatures.Length; i++)
        {
            CreatureState creature = one.Creatures[i];
            CreatureState same = other.Creatures[i];
            if (creature.Id != same.Id
                || creature.IsAlive != same.IsAlive
                || !ReferenceEquals(creature.Powers, same.Powers))
                return false;
        }

        return true;
    }

    /// <summary>
    ///     Returns the run and combat for the damage modifiers. When one of those reads HP, each enemy
    ///     that has changed gets a detached copy with the HP and powers <paramref name="ledger"/> has.
    /// </summary>
    public HookStates ForDamage(Ledger ledger)
    {
        if (HpReaders.Count > 0 && !ReferenceEquals(ledger, damageLedger))
        {
            damageLedger = ledger;
            damageStates = WithCopies(For(ledger), ledger);
        }

        return HpReaders.Count > 0 ? damageStates : For(ledger);
    }

    private HookStates WithCopies(HookStates states, Ledger ledger)
    {
        Dictionary<Creature, Creature> copies = ledger
            .Alive(Side.Enemy)
            .Where(c => baseline.Contains(c.Id) && c != baseline[c.Id])
            .Where(c => map[c.Id].Powers.All(p => CanCopy(p.GetType())))
            .ToDictionary(c => map[c.Id], Copy);
        List<AbstractModel> listeners = states.Run.IterateHookListeners(states.Combat).ToList();

        for (int i = 0; i < listeners.Count; i++)
        {
            if (listeners[i] is PowerModel
                {
                    IsMutable: true,
                } power
                && OwnerOf(power) is
                    { } owner
                && copies.TryGetValue(owner, out Creature? copy))
            {
                PowerModel copied = CloneOf(power, copy, power.Amount, DataOf(power));
                powersRef(copy).Add(copied);
                listeners[i] = copied;
            }
        }

        return states with
        {
            Run = StandIn.For(states.Run, nameof(IRunState.IterateHookListeners), listeners), Copies = copies,
        };

        Creature Copy(CreatureState state)
        {
            Creature copy = (Creature)memberwiseClone(map[state.Id]);
            hpRef(copy) = state.Hp;
            powersRef(copy) = new List<PowerModel>();
            return copy;
        }
    }

    private HookStates Lookup(Ledger ledger)
    {
        string change = ChangeKey(ledger);
        if (change.Length == 0)
            return live;

        if (!byChange.TryGetValue(change, out HookStates? states))
        {
            states = StatesOf(
                Build(live.Run.IterateHookListeners(combat), ledger),
                Build(live.Combat.IterateHookListeners(), ledger)
            );
            byChange[change] = states;
        }

        return states;
    }

    private HookStates StatesOf(List<AbstractModel> ofRun, List<AbstractModel> ofCombat)
    {
        return new HookStates(
            StandIn.For(run, nameof(IRunState.IterateHookListeners), ofRun),
            StandIn.For(combat, nameof(ICombatState.IterateHookListeners), ofCombat)
        );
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
                if (amount != start.PowerAmount(key))
                    parts.Add($"{creature.Id.Value}:{key}={amount}");
            }
        }

        return string.Join(";", parts);
    }

    private List<AbstractModel> Build(IEnumerable<AbstractModel> source, Ledger ledger)
    {
        List<AbstractModel> listeners = new();
        List<PowerModel> added = ledger
            .Creatures.Where(c => c.IsAlive && baseline.Contains(c.Id))
            .SelectMany(Gained)
            .ToList();

        foreach (AbstractModel listener in source)
        {
            // A creature's powers come first in the game's list, then its monster, or its player's relics.
            Creature? holder = listener switch
            {
                MonsterModel m => m.Creature,
                RelicModel r => r.Owner.Creature,
                _ => null,
            };

            if (holder is not null)
            {
                listeners.AddRange(added.Where(p => OwnerOf(p) == holder));
                added.RemoveAll(p => OwnerOf(p) == holder);
            }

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

            if (!ledger[id].IsAlive && (!IsFromGame(power) || power.ShouldPowerBeRemovedAfterOwnerDeath()))
                continue;

            string key = PowerKeys.Of(power);
            int amount = ledger[id].PowerAmount(key);

            if (!CanCopy(power.GetType())
                || amount == baseline[id].PowerAmount(key)
                || owner.Powers.Count(p => p.Id == power.Id) > 1)
            {
                listeners.Add(listener);
                continue;
            }

            PowerModel clone = CloneOf(power, owner, amount, DataOf(power));
            if (!clone.ShouldRemoveDueToAmount())
                listeners.Add(clone);
        }

        listeners.AddRange(added);
        return listeners.ConvertAll(l => WithNotes(TurnLossCaps.WithCount(l, ledger), ledger));
    }

    /// <summary>
    ///     Returns each field of <paramref name="model"/> that the round has changed, by the notes in
    ///     <paramref name="holder"/>, with what it holds now.
    /// </summary>
    public static IEnumerable<(FieldInfo Field, int Value)> NotesOn(AbstractModel model, CreatureState holder)
    {
        string note = PowerKeys.Note(model, string.Empty);

        foreach ((string key, int change) in holder.Powers)
        {
            if (key.StartsWith(note, StringComparison.Ordinal)
                && AccessTools.Field(model.GetType(), key[note.Length..]) is
                    { } field)
                yield return (field, Convert.ToInt32(field.GetValue(model)) + change);
        }
    }

    /// <summary>
    ///     Returns <paramref name="listener"/>, or a detached clone with what the round has changed in the
    ///     fields that <paramref name="ledger"/> keeps notes of.
    /// </summary>
    private static AbstractModel WithNotes(AbstractModel listener, Ledger ledger)
    {
        if (listener is not PowerModel
            {
                IsMutable: true,
            } power
            || OwnerOf(power) is not
                { } owner
            || CreatureMap.TryIdOf(owner) is not
                { } id
            || !ledger.Contains(id))
            return listener;

        PowerModel? clone = null;

        foreach ((FieldInfo field, int now) in NotesOn(power, ledger[id]))
        {
            clone ??= CloneOf(power, owner, power.Amount, DataOf(power));
            field.SetValue(
                clone,
                field.FieldType.IsEnum ? Enum.ToObject(field.FieldType, now) : Convert.ChangeType(now, field.FieldType)
            );
        }

        return clone ?? listener;
    }

    /// <summary>
    ///     Returns the power with <paramref name="key"/> that <paramref name="owner"/> has, or a detached
    ///     one from <paramref name="applier"/> when only the round has given it.
    /// </summary>
    public static PowerModel PowerOf(Creature owner, string key, Creature? applier)
    {
        PowerModel model = PowerKeys.ModelOf(key);
        // Each time a creature gains one of these, that is a new power.
        if (model.InstanceType == PowerInstanceType.None
            && owner.GetPower(model.Id) is
                { } live)
            return live;

        PowerModel power = model.ToMutable();
        ownerRef(power) = owner;
        power.Applier = applier;
        return power;
    }

    /// <summary>
    ///     Whether the round has given <paramref name="creature"/> a power, or changed or taken one.
    /// </summary>
    public bool HasOtherPowers(CreatureState creature)
    {
        return !ReferenceEquals(creature.Powers, baseline[creature.Id].Powers);
    }

    /// <summary>
    ///     Returns a detached power for each one <paramref name="creature"/> has gained since the start of
    ///     the round.
    /// </summary>
    public IReadOnlyList<PowerModel> Gained(CreatureState creature)
    {
        return HasOtherPowers(creature) ? AllGained(creature) : [];
    }

    /// <summary>
    ///     Returns those of the <see cref="Gained(CreatureState)"/> powers whose type is
    ///     <paramref name="wanted"/>.
    /// </summary>
    public IReadOnlyList<PowerModel> Gained(CreatureState creature, Func<Type, bool> wanted)
    {
        return HasOtherPowers(creature) ? AllGained(creature).FindAll(p => wanted(p.GetType())) : [];
    }

    private List<PowerModel> AllGained(CreatureState creature)
    {
        if (!gained.TryGetValue((creature.Id, creature.Powers), out List<PowerModel>? all))
            gained[(creature.Id, creature.Powers)] = all = MakeGained(creature).ToList();

        return all;
    }

    private IEnumerable<PowerModel> MakeGained(CreatureState creature)
    {
        CreatureState start = baseline[creature.Id];

        foreach ((string key, int amount) in creature.Powers)
        {
            if (start.PowerAmount(key) != 0 || PowerKeys.IsNote(key))
                continue;

            PowerModel power = PowerKeys.ModelOf(key).ToMutable();
            ownerRef(power) = map[creature.Id];
            amountRef(power) = amount;
            yield return power;
        }
    }
}

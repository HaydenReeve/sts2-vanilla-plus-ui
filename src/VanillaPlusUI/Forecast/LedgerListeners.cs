using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// The game's hook listener lists as the forecast has them: one from the run, which the damage and HP-loss
    /// methods walk, and one from the combat, which the redirect methods walk.
    /// </summary>
    internal sealed record Listeners(IReadOnlyList<AbstractModel> Run, IReadOnlyList<AbstractModel> Combat);

    /// <summary>
    /// Builds the game's hook listener lists as the forecast has them. While every creature's powers and life
    /// match the start of the round, it returns <see langword="null"/>, so the caller uses the game's own
    /// dispatchers. Otherwise it takes the game's lists in the game's order, swaps each changed power for a
    /// detached clone with the forecast's amount, and leaves out each spent power and each power of a creature the
    /// forecast has killed, unless the game keeps that power after its owner's death. A dead enemy's monster leaves
    /// the list too, as the game removes the enemy from the combat.
    /// </summary>
    /// <remarks>
    /// A clone never joins a creature, and its owner and amount are written on the clone alone, so the game never
    /// sees it. It shares the live power's internal data, which the damage methods only read. A power held as
    /// several instances, such as Covered, keeps its live instances, because the ledger holds only their sum.
    /// When another mod patches one of the game's damage dispatchers, the forecast keeps to the game's dispatchers,
    /// so that mod's change still applies, and reads live power amounts.
    /// </remarks>
    internal sealed class LedgerListeners
    {
        private static readonly AccessTools.FieldRef<PowerModel, int> Amount = AccessTools.FieldRefAccess<PowerModel, int>("_amount");
        private static readonly AccessTools.FieldRef<PowerModel, Creature?> OwnerField = AccessTools.FieldRefAccess<PowerModel, Creature?>("_owner");
        private static readonly AccessTools.FieldRef<PowerModel, object?> InternalData = AccessTools.FieldRefAccess<PowerModel, object?>("_internalData");
        private static readonly Lazy<bool> DispatchersPatched = new(FindDispatcherPatches);

        private readonly IRunState _run;
        private readonly ICombatState _combat;
        private readonly Ledger _baseline;
        private readonly Dictionary<string, Listeners> _byChange = new();
        private readonly Dictionary<(PowerModel Power, int Amount), PowerModel> _clones = new();
        private Ledger? _lastLedger;
        private Listeners? _lastListeners;

        public LedgerListeners(IRunState run, ICombatState combat, Ledger baseline)
        {
            _run = run;
            _combat = combat;
            _baseline = baseline;
        }

        /// <summary>Reads a power's owner without the game's guard, which throws on a canonical model.</summary>
        public static Creature? OwnerOf(PowerModel power) => OwnerField(power);

        /// <summary>Returns the listeners for <paramref name="ledger"/>, or <see langword="null"/> when the game's own dispatchers apply.</summary>
        public Listeners? For(Ledger ledger)
        {
            if (DispatchersPatched.Value)
            {
                return null;
            }

            if (!ReferenceEquals(ledger, _lastLedger))
            {
                _lastLedger = ledger;
                _lastListeners = Lookup(ledger);
            }

            return _lastListeners;
        }

        /// <summary>Builds the lists for the start of the round, for comparing this dispatch with the game's.</summary>
        public Listeners Unchanged() => new(Build(_run.IterateHookListeners(_combat), _baseline), Build(_combat.IterateHookListeners(), _baseline));

        private Listeners? Lookup(Ledger ledger)
        {
            string change = ChangeKey(ledger);
            if (change.Length == 0)
            {
                return null;
            }

            if (!_byChange.TryGetValue(change, out Listeners? listeners))
            {
                listeners = new Listeners(Build(_run.IterateHookListeners(_combat), ledger), Build(_combat.IterateHookListeners(), ledger));
                _byChange[change] = listeners;
            }

            return listeners;
        }

        /// <summary>Names every way the ledger differs from the start of the round, or returns an empty key when it doesn't.</summary>
        private string ChangeKey(Ledger ledger)
        {
            var parts = new List<string>();
            foreach (CreatureState creature in ledger.Creatures.Where(c => _baseline.Contains(c.Id)))
            {
                CreatureState start = _baseline[creature.Id];
                if (start.IsAlive && !creature.IsAlive)
                {
                    parts.Add($"{creature.Id.Value}:dead");
                }

                foreach (string key in creature.Powers.Keys.Union(start.Powers.Keys))
                {
                    int amount = creature.PowerAmount(key);
                    int startAmount = start.PowerAmount(key);
                    if (amount == startAmount)
                    {
                        continue;
                    }

                    if (startAmount == 0)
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
            var listeners = new List<AbstractModel>();
            foreach (AbstractModel listener in source)
            {
                if (listener is MonsterModel monster && CreatureMap.TryIdOf(monster.Creature) is { } monsterId && ledger.Contains(monsterId) && !ledger[monsterId].IsAlive)
                {
                    // The game removes a dead enemy from the combat, so its monster stops listening.
                    continue;
                }

                if (listener is not PowerModel { IsMutable: true } power
                    || OwnerOf(power) is not { } owner
                    || CreatureMap.TryIdOf(owner) is not { } id
                    || !ledger.Contains(id)
                    || !_baseline.Contains(id))
                {
                    listeners.Add(listener);
                    continue;
                }

                if (!ledger[id].IsAlive && power.ShouldPowerBeRemovedAfterOwnerDeath())
                {
                    continue;
                }

                string key = PowerKeys.Of(power);
                int amount = ledger[id].PowerAmount(key);
                if (amount == _baseline[id].PowerAmount(key) || owner.Powers.Count(p => p.Id == power.Id) > 1)
                {
                    listeners.Add(listener);
                    continue;
                }

                PowerModel clone = CloneOf(power, owner, amount);
                if (!clone.ShouldRemoveDueToAmount())
                {
                    listeners.Add(clone);
                }
            }

            return listeners;
        }

        private PowerModel CloneOf(PowerModel power, Creature owner, int amount)
        {
            if (!_clones.TryGetValue((power, amount), out PowerModel? clone))
            {
                clone = (PowerModel)power.MutableClone();
                OwnerField(clone) = owner;
                InternalData(clone) = InternalData(power);
                Amount(clone) = amount;
                _clones[(power, amount)] = clone;
            }

            return clone;
        }

        private static bool FindDispatcherPatches()
        {
            try
            {
                return ListDispatcherPatches();
            }
            catch (Exception ex)
            {
                // Without proof that the dispatchers are unpatched, the game's own dispatchers are the safe choice.
                Log.Warn($"[VanillaPlusUI] Couldn't check the game's damage dispatchers for other mods' patches, so the forecast reads live power amounts: {ex.Message}");
                return true;
            }
        }

        private static bool ListDispatcherPatches()
        {
            MethodBase?[] dispatchers =
            [
                AccessTools.Method(typeof(Hook), nameof(Hook.ModifyDamage)),
                AccessTools.Method(typeof(Hook), "ModifyDamageInternal"),
                AccessTools.Method(typeof(Hook), nameof(Hook.ModifyHpLost)),
                AccessTools.Method(typeof(Hook), nameof(Hook.ModifyPreBlockDamageTarget)),
                AccessTools.Method(typeof(Hook), nameof(Hook.ModifyUnblockedDamageTarget)),
            ];
            string[] patchedBy = dispatchers
                .Where(m => m is not null)
                .SelectMany(m => Harmony.GetPatchInfo(m)?.Owners ?? (IEnumerable<string>)[])
                .Distinct()
                .ToArray();
            if (patchedBy.Length > 0)
            {
                Log.Warn($"[VanillaPlusUI] {string.Join(", ", patchedBy)} patch the game's damage dispatchers, so the forecast reads live power amounts.");
            }

            return patchedBy.Length > 0;
        }
    }
}

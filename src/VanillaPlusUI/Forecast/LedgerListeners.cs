using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Builds the game's hook listener list as the forecast has it. While every creature's powers match the
    /// start of the round, it returns <see langword="null"/>, so the caller uses the game's own dispatchers.
    /// Otherwise it takes the game's list in the game's order, swaps each changed power for a detached clone with
    /// the forecast's amount, and leaves out each spent power.
    /// </summary>
    /// <remarks>
    /// A clone never joins a creature, and its owner, amount, and internal data are written on the clone alone, so
    /// the game never sees it. A power held as several instances, such as Covered, keeps its live instances,
    /// because the ledger holds only their sum.
    /// </remarks>
    internal sealed class LedgerListeners
    {
        private static readonly AccessTools.FieldRef<PowerModel, int> Amount = AccessTools.FieldRefAccess<PowerModel, int>("_amount");
        private static readonly AccessTools.FieldRef<PowerModel, Creature?> Owner = AccessTools.FieldRefAccess<PowerModel, Creature?>("_owner");
        private static readonly AccessTools.FieldRef<PowerModel, object?> InternalData = AccessTools.FieldRefAccess<PowerModel, object?>("_internalData");

        private readonly IRunState _run;
        private readonly ICombatState _combat;
        private readonly Ledger _baseline;
        private Ledger? _cachedFor;
        private List<AbstractModel>? _cached;

        public LedgerListeners(IRunState run, ICombatState combat, Ledger baseline)
        {
            _run = run;
            _combat = combat;
            _baseline = baseline;
        }

        /// <summary>Returns the listeners for <paramref name="ledger"/>, or <see langword="null"/> when the game's own list applies.</summary>
        public IReadOnlyList<AbstractModel>? For(Ledger ledger)
        {
            if (ReferenceEquals(ledger, _cachedFor))
            {
                return _cached;
            }

            _cachedFor = ledger;
            _cached = ledger.Creatures.All(c => !_baseline.Contains(c.Id) || c.HasSamePowers(_baseline[c.Id])) ? null : Build(ledger);
            return _cached;
        }

        private List<AbstractModel> Build(Ledger ledger)
        {
            var listeners = new List<AbstractModel>();
            foreach (AbstractModel listener in _run.IterateHookListeners(_combat))
            {
                if (listener is not PowerModel power || CreatureMap.TryIdOf(power.Owner) is not { } owner || !ledger.Contains(owner))
                {
                    listeners.Add(listener);
                    continue;
                }

                string key = PowerKeys.Of(power);
                int amount = ledger[owner].PowerAmount(key);
                if (amount == _baseline[owner].PowerAmount(key) || power.Owner.Powers.Count(p => p.Id == power.Id) > 1)
                {
                    listeners.Add(listener);
                    continue;
                }

                PowerModel clone = CloneOf(power, amount);
                if (!clone.ShouldRemoveDueToAmount())
                {
                    listeners.Add(clone);
                }
            }

            return listeners;
        }

        private static PowerModel CloneOf(PowerModel power, int amount)
        {
            var clone = (PowerModel)power.MutableClone();
            Owner(clone) = power.Owner;
            InternalData(clone) = InternalData(power);
            Amount(clone) = amount;
            return clone;
        }
    }
}

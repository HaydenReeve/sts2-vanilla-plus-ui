using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Overlay
{
    /// <summary>
    /// One forecast's view of every creature's powers. A creature whose power amounts match the start of the
    /// round keeps its own list. For any other creature, each changed power becomes a detached copy with the
    /// forecast's amount, and a spent power drops out. A power held as several instances, such as Covered, keeps
    /// its live instances, because the ledger holds only their sum. Copies never join a creature, so the game
    /// never sees them outside a forecast hook call.
    /// </summary>
    internal sealed class OverlayFrame
    {
        private static readonly AccessTools.FieldRef<PowerModel, int> Amount = AccessTools.FieldRefAccess<PowerModel, int>("_amount");
        private static readonly AccessTools.FieldRef<PowerModel, Creature?> Owner = AccessTools.FieldRefAccess<PowerModel, Creature?>("_owner");
        private static readonly AccessTools.FieldRef<PowerModel, object?> InternalData = AccessTools.FieldRefAccess<PowerModel, object?>("_internalData");

        private readonly Ledger _baseline;
        private readonly Dictionary<Creature, List<PowerModel>> _lists = new();
        private Ledger _ledger;

        public OverlayFrame(Ledger baseline)
        {
            _baseline = baseline;
            _ledger = baseline;
        }

        /// <summary>Points the frame at the forecast's current state and makes it active for the returned scope.</summary>
        public PowerOverlay.Scope Enter(Ledger ledger)
        {
            if (!ReferenceEquals(ledger, _ledger))
            {
                _ledger = ledger;
                _lists.Clear();
            }

            return PowerOverlay.Enter(this);
        }

        /// <summary>Returns the creature's powers as the forecast has them, or <see langword="null"/> to use its own list.</summary>
        public List<PowerModel>? PowersOf(Creature creature)
        {
            if (CreatureMap.TryIdOf(creature) is not { } id || !_ledger.Contains(id) || _ledger[id].HasSamePowers(_baseline[id]))
            {
                return null;
            }

            if (!_lists.TryGetValue(creature, out List<PowerModel>? list))
            {
                list = Build(creature, _ledger[id], _baseline[id]);
                _lists[creature] = list;
            }

            return list;
        }

        private static List<PowerModel> Build(Creature creature, CreatureState forecast, CreatureState start)
        {
            var list = new List<PowerModel>(creature.Powers.Count);
            ILookup<string, PowerModel> byKey = creature.Powers.ToLookup(PowerKeys.Of);
            foreach (PowerModel power in creature.Powers)
            {
                string key = PowerKeys.Of(power);
                int amount = forecast.PowerAmount(key);
                if (amount == start.PowerAmount(key) || byKey[key].Count() > 1)
                {
                    list.Add(power);
                    continue;
                }

                PowerModel copy = CopyOf(power, amount);
                if (!copy.ShouldRemoveDueToAmount())
                {
                    list.Add(copy);
                }
            }

            return list;
        }

        /// <summary>Clones a live power with another amount. The owner and internal data are written on the copy alone.</summary>
        private static PowerModel CopyOf(PowerModel power, int amount)
        {
            var copy = (PowerModel)power.MutableClone();
            Owner(copy) = power.Owner;
            InternalData(copy) = InternalData(power);
            Amount(copy) = amount;
            return copy;
        }
    }
}

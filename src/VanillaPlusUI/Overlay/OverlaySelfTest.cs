using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Overlay
{
    /// <summary>
    /// Confirms in the running game that the patched hook listener iterator sees the overlay, by hiding one live
    /// power inside a frame, then confirms the iterator lists it again outside the frame.
    /// </summary>
    internal static class OverlaySelfTest
    {
        /// <summary>Returns whether the overlay works, or <see langword="null"/> when no creature holds a single-instance power to test with.</summary>
        public static bool? Run(ICombatState combat, Ledger baseline)
        {
            (Creature creature, PowerModel power)? subject = combat.Creatures
                .Where(c => c.CombatId is not null)
                .SelectMany(c => c.Powers.GroupBy(p => p.Id).Where(g => g.Count() == 1).Select(g => (c, g.Single())))
                .Cast<(Creature, PowerModel)?>()
                .FirstOrDefault();
            if (subject is not var (creature, power))
            {
                return null;
            }

            CreatureId id = CreatureMap.IdOf(creature);
            string key = PowerKeys.Of(power);
            var frame = new OverlayFrame(baseline);
            Ledger hidden = baseline.With(baseline[id].WithPowerDelta(key, -baseline[id].PowerAmount(key)));

            bool inside;
            PowerOverlay.Enabled = true;
            try
            {
                using PowerOverlay.Scope scope = frame.Enter(hidden);
                inside = !Lists(combat, power);
            }
            finally
            {
                PowerOverlay.Enabled = false;
            }

            bool outside = Lists(combat, power);
            if (!inside || !outside)
            {
                Log.Warn($"[VanillaPlusUI] The power overlay's self-test failed (inside {inside}, outside {outside}), so it is off.");
            }

            return inside && outside;
        }

        /// <summary>Whether the hook listener iterator lists <paramref name="power"/>.</summary>
        private static bool Lists(ICombatState combat, PowerModel power) => combat.IterateHookListeners().Contains(power);
    }
}

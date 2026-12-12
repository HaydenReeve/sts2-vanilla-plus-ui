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
    /// Confirms in the running game that the patches see the overlay, by hiding one live power inside a frame
    /// and checking every patched path, then checking the game sees it again outside the frame.
    /// </summary>
    internal static class OverlaySelfTest
    {
        /// <summary>Returns true when the overlay works, false when it doesn't, or null when no creature has a power to test with.</summary>
        public static bool? Run(ICombatState combat, Ledger baseline)
        {
            Creature? creature = combat.Creatures.FirstOrDefault(c => c.Powers.Count > 0 && c.CombatId is not null);
            if (creature is null)
            {
                return null;
            }

            PowerModel power = creature.Powers[0];
            CreatureId id = CreatureMap.IdOf(creature);
            Ledger hidden = baseline.With(baseline[id].WithPowerDelta(PowerKeys.Of(power), -baseline[id].PowerAmount(PowerKeys.Of(power))));
            var frame = new OverlayFrame(baseline).At(hidden);

            bool wasEnabled = PowerOverlay.Enabled;
            PowerOverlay.Enabled = true;
            bool inside;
            using (PowerOverlay.Enter(frame))
            {
                object? generic = typeof(Creature).GetMethods()
                    .Single(m => m.Name == nameof(Creature.GetPower) && m.IsGenericMethodDefinition)
                    .MakeGenericMethod(power.GetType())
                    .Invoke(creature, null);
                inside = creature.GetPower(power.Id) is null
                    && generic is null
                    && !combat.IterateHookListeners().Contains(power);
            }

            PowerOverlay.Enabled = wasEnabled;
            bool outside = creature.GetPower(power.Id) == power && combat.IterateHookListeners().Contains(power);
            if (!inside || !outside)
            {
                Log.Warn($"[VanillaPlusUI] The power overlay's self-test failed (inside {inside}, outside {outside}), so it is off.");
            }

            return inside && outside;
        }
    }
}

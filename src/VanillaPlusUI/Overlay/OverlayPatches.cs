using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;

namespace VanillaPlusUI.Overlay
{
    /// <summary>
    /// Points the game's hook listener iterator at <see cref="PowerOverlay"/> for each creature's powers. The patch
    /// fails closed: it must replace exactly one read, or it is removed.
    /// </summary>
    /// <remarks>
    /// The power lookups stay unpatched. No damage, HP-loss, or redirect listener in the base game looks a power up
    /// by identifier. The generic lookups, such as <c>GetPower&lt;T&gt;</c>, can't be patched safely: every
    /// reference-type instantiation shares one compiled body, and Harmony's replacement fixes <c>T</c> for all of
    /// them, which would change what the game finds in normal play.
    /// </remarks>
    internal static class OverlayPatches
    {
        private static readonly MethodInfo PowersGetter = AccessTools.PropertyGetter(typeof(Creature), nameof(Creature.Powers));
        private static readonly MethodInfo ListFor = AccessTools.Method(typeof(PowerOverlay), nameof(PowerOverlay.ListFor));

        private static Harmony? _harmony;

        /// <summary>Whether the patches are in place.</summary>
        public static bool Applied => _harmony is not null;

        /// <summary>Applies the patch, or leaves the game unpatched.</summary>
        public static void TryApply(string harmonyId)
        {
            var harmony = new Harmony(harmonyId);
            try
            {
                MethodBase iterator = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(CombatState), nameof(CombatState.IterateHookListeners)));
                harmony.Patch(iterator, transpiler: new HarmonyMethod(typeof(OverlayPatches), nameof(SwapPowersGetter)));
                _harmony = harmony;
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(harmony.Id);
                Log.Warn($"[VanillaPlusUI] The power overlay couldn't patch the game and is off: {ex.Message}");
            }
        }

        /// <summary>Removes the patch and turns the overlay off.</summary>
        public static void Remove()
        {
            PowerOverlay.Enabled = false;
            _harmony?.UnpatchAll(_harmony.Id);
            _harmony = null;
        }

        private static List<CodeInstruction> SwapPowersGetter(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            List<CodeInstruction> code = instructions.ToList();
            List<CodeInstruction> found = code.Where(i => i.Calls(PowersGetter)).ToList();
            if (found.Count != 1)
            {
                throw new InvalidOperationException($"Expected one power read in {original.Name}, found {found.Count}.");
            }

            // The getter takes the creature from the stack, as the replacement does.
            found[0].opcode = OpCodes.Call;
            found[0].operand = ListFor;
            return code;
        }
    }
}

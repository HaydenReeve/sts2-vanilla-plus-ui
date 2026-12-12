using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.Overlay
{
    /// <summary>
    /// Points the game's power reads at <see cref="PowerOverlay"/>: the hook listener iterator, and the four
    /// creature methods that look powers up by identifier. The patches fail closed: each must replace exactly one
    /// read, and any failure removes every patch.
    /// </summary>
    /// <remarks>
    /// The generic lookups, such as <c>GetPower&lt;T&gt;</c>, stay unpatched. Every reference-type instantiation
    /// shares one compiled body, and Harmony's replacement fixes <c>T</c> for all of them, which would change
    /// what the game finds in normal play.
    /// </remarks>
    internal static class OverlayPatches
    {
        private static readonly MethodInfo PowersGetter = AccessTools.PropertyGetter(typeof(Creature), nameof(Creature.Powers));
        private static readonly FieldInfo PowersField = AccessTools.Field(typeof(Creature), "_powers");
        private static readonly MethodInfo ListFor = AccessTools.Method(typeof(PowerOverlay), nameof(PowerOverlay.ListFor));

        private static Harmony? _harmony;

        /// <summary>Whether the patches are in place.</summary>
        public static bool Applied => _harmony is not null;

        /// <summary>Applies every patch, or none.</summary>
        public static void TryApply(string harmonyId)
        {
            var harmony = new Harmony(harmonyId);
            try
            {
                MethodBase iterator = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(CombatState), nameof(CombatState.IterateHookListeners)));
                harmony.Patch(iterator, transpiler: new HarmonyMethod(typeof(OverlayPatches), nameof(SwapPowersGetter)));
                foreach (MethodBase lookup in Lookups())
                {
                    harmony.Patch(lookup, transpiler: new HarmonyMethod(typeof(OverlayPatches), nameof(SwapPowersField)));
                }

                _harmony = harmony;
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(harmony.Id);
                Log.Warn($"[VanillaPlusUI] The power overlay couldn't patch the game and is off: {ex.Message}");
            }
        }

        /// <summary>Removes every patch and turns the overlay off.</summary>
        public static void Remove()
        {
            PowerOverlay.Enabled = false;
            _harmony?.UnpatchAll(_harmony.Id);
            _harmony = null;
        }

        private static IEnumerable<MethodBase> Lookups()
        {
            Type[] byId = [typeof(ModelId)];
            return new[] { nameof(Creature.HasPower), nameof(Creature.GetPower), nameof(Creature.GetPowerInstances), nameof(Creature.GetPowerById) }
                .Select(name => AccessTools.Method(typeof(Creature), name, byId))
                .Select(method => method is { IsGenericMethod: false } ? method : throw new InvalidOperationException($"Expected a non-generic {method?.Name}."));
        }

        private static IEnumerable<CodeInstruction> SwapPowersGetter(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            SwapOne(instructions, original, i => i.Calls(PowersGetter));

        private static IEnumerable<CodeInstruction> SwapPowersField(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            SwapOne(instructions, original, i => i.LoadsField(PowersField));

        private static List<CodeInstruction> SwapOne(IEnumerable<CodeInstruction> instructions, MethodBase original, Func<CodeInstruction, bool> matches)
        {
            List<CodeInstruction> code = instructions.ToList();
            List<CodeInstruction> found = code.Where(matches).ToList();
            if (found.Count != 1)
            {
                throw new InvalidOperationException($"Expected one power read in {original.Name}, found {found.Count}.");
            }

            // Both the getter and the field read take the creature from the stack, as the replacement does.
            found[0].opcode = OpCodes.Call;
            found[0].operand = ListFor;
            return code;
        }
    }
}

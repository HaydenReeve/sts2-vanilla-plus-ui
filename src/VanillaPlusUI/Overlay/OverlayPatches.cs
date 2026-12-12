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
    /// Points the game's power reads at <see cref="PowerOverlay"/>: the hook listener iterator, and the seven
    /// creature methods that look powers up. The patches fail closed: each must replace exactly one read, and
    /// any failure removes every patch.
    /// </summary>
    internal static class OverlayPatches
    {
        private static readonly MethodInfo PowersGetter = AccessTools.PropertyGetter(typeof(Creature), nameof(Creature.Powers));
        private static readonly FieldInfo PowersField = AccessTools.Field(typeof(Creature), "_powers");
        private static readonly MethodInfo PowersFor = AccessTools.Method(typeof(PowerOverlay), nameof(PowerOverlay.PowersFor));
        private static readonly MethodInfo ListFor = AccessTools.Method(typeof(PowerOverlay), nameof(PowerOverlay.ListFor));

        /// <summary>Applies every patch, or none, and returns whether they applied.</summary>
        public static bool TryApply(Harmony harmony)
        {
            try
            {
                MethodBase iterator = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(CombatState), nameof(CombatState.IterateHookListeners)));
                harmony.Patch(iterator, transpiler: new HarmonyMethod(typeof(OverlayPatches), nameof(SwapPowersGetter)));
                foreach (MethodBase lookup in Lookups())
                {
                    harmony.Patch(lookup, transpiler: new HarmonyMethod(typeof(OverlayPatches), nameof(SwapPowersField)));
                }

                return true;
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(harmony.Id);
                Log.Warn($"[VanillaPlusUI] The power overlay couldn't patch the game and is off: {ex.Message}");
                return false;
            }
        }

        private static IEnumerable<MethodBase> Lookups()
        {
            Type creature = typeof(Creature);
            Type[] byId = [typeof(ModelId)];
            yield return AccessTools.Method(creature, nameof(Creature.HasPower), byId);
            yield return AccessTools.Method(creature, nameof(Creature.GetPower), byId);
            yield return AccessTools.Method(creature, nameof(Creature.GetPowerInstances), byId);
            yield return AccessTools.Method(creature, nameof(Creature.GetPowerById), byId);

            // Every instantiation shares one body for reference types, so patching one patches them all.
            foreach (string name in new[] { nameof(Creature.HasPower), nameof(Creature.GetPower), nameof(Creature.GetPowerInstances) })
            {
                yield return creature.GetMethods()
                    .Single(m => m.Name == name && m.IsGenericMethodDefinition)
                    .MakeGenericMethod(typeof(PowerModel));
            }
        }

        private static IEnumerable<CodeInstruction> SwapPowersGetter(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            SwapOne(instructions, original, i => i.Calls(PowersGetter), PowersFor);

        private static IEnumerable<CodeInstruction> SwapPowersField(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            SwapOne(instructions, original, i => i.LoadsField(PowersField), ListFor);

        private static List<CodeInstruction> SwapOne(IEnumerable<CodeInstruction> instructions, MethodBase original, Func<CodeInstruction, bool> matches, MethodInfo replacement)
        {
            List<CodeInstruction> code = instructions.ToList();
            List<CodeInstruction> found = code.Where(matches).ToList();
            if (found.Count != 1)
            {
                throw new InvalidOperationException($"Expected one power read in {original.Name}, found {found.Count}.");
            }

            // Both the getter and the field read take the creature from the stack, as the replacement does.
            found[0].opcode = OpCodes.Call;
            found[0].operand = replacement;
            return code;
        }
    }
}

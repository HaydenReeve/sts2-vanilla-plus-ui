using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows the game's health bars. Harmony calls each method by reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch(typeof(NHealthBar))]
internal static class HealthBarPatches
{
    [HarmonyPostfix]
    [HarmonyPatch(nameof(NHealthBar.SetCreature))]
    private static void AfterSetCreature(NHealthBar __instance, Creature creature)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Add(__instance, creature));
    }

    /// <summary>
    ///     The game writes its own positions back in both methods, so the marks go on after each.
    /// </summary>
    [HarmonyPostfix]
    [HarmonyPatch(nameof(NHealthBar.RefreshValues))]
    [HarmonyPatch("SetHpBarContainerSizeWithOffsetsImmediately")]
    private static void AfterSetOut(NHealthBar __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Refresh(__instance));
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(NHealthBar.FadeOutHpLabel))]
    private static void BeforeFadeOutHpLabel(NHealthBar __instance, ref float finalAlpha)
    {
        if (ModEntry.Failsafe.Ask(() => ForecastDisplay.KeepsHpNumber(__instance)))
            finalAlpha = 1f;
    }
}

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes.Combat;

using VanillaPlusUI.Core.Frames;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows the game's health bars. Harmony calls each method by reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch(typeof(NHealthBar))]
internal static class HealthBarPatches
{
    /// <summary>
    ///     Below the lowest priority Harmony names. Other mods put the shield back at that one.
    /// </summary>
    private const int AFTER_OTHER_MODS = int.MinValue;

    [HarmonyPostfix]
    [HarmonyPatch(nameof(NHealthBar.SetCreature))]
    private static void AfterSetCreature(NHealthBar __instance, Creature creature)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Add(__instance, creature));
    }

    /// <summary>
    ///     The game writes its own positions back here, and in the resize below, so the marks go on after
    ///     each. Harmony takes one target from a patch method, so each has its own.
    /// </summary>
    [HarmonyPostfix]
    [HarmonyPatch(nameof(NHealthBar.RefreshValues))]
    [HarmonyPriority(AFTER_OTHER_MODS)]
    private static void AfterRefreshValues(NHealthBar __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Refresh(__instance));
    }

    [HarmonyPostfix]
    [HarmonyPatch("SetHpBarContainerSizeWithOffsetsImmediately")]
    [HarmonyPriority(AFTER_OTHER_MODS)]
    private static void AfterResize(NHealthBar __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Refresh(__instance));
    }

    /// <summary>
    ///     The game hides the HP number to clear a bar that the mouse is over, and in the co-op list until
    ///     then. With the forecast on, the number is beside the bar, and always on show in the list.
    /// </summary>
    [HarmonyPrefix]
    [HarmonyPatch(nameof(NHealthBar.FadeOutHpLabel))]
    private static void BeforeFadeOutHpLabel(NHealthBar __instance, ref float finalAlpha)
    {
        ModTime.Enter(nameof(BeforeFadeOutHpLabel));
        if (ForecastDisplay.IsOn && BarMarks.Fit(__instance))
            finalAlpha = 1f;

        ModTime.Exit();
    }
}

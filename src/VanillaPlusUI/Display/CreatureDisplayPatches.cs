using HarmonyLib;

using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows what the game shows around a creature's health bar. Harmony calls each method by
///     reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch(typeof(NCreatureStateDisplay))]
internal static class CreatureDisplayPatches
{
    [HarmonyPostfix]
    [HarmonyPatch(nameof(NCreatureStateDisplay.ShowNameplate))]
    private static void AfterShowNameplate(NCreatureStateDisplay __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.FadeRows(__instance, true));
    }

    [HarmonyPostfix]
    [HarmonyPatch(nameof(NCreatureStateDisplay.HideNameplate))]
    private static void AfterHideNameplate(NCreatureStateDisplay __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.FadeRows(__instance, false));
    }
}

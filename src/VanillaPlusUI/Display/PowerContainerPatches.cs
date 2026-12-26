using HarmonyLib;

using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows the game's power icons. Harmony calls the method by reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch(typeof(NPowerContainer))]
internal static class PowerContainerPatches
{
    /// <summary>
    ///     The game sets every icon out again here whenever a power comes or goes.
    /// </summary>
    [HarmonyPostfix]
    [HarmonyPatch("UpdatePositions")]
    private static void AfterUpdatePositions(NPowerContainer __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Arrange(__instance));
    }
}

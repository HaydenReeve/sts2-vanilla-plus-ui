using HarmonyLib;

using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows the mouse and a controller's focus over the creatures, as the game does. Harmony calls
///     each method by reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch]
internal static class PointingPatches
{
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreatureStateDisplay), "OnHovered")]
    private static void AfterHoverBar(NHealthBar ____healthBar)
    {
        ModEntry.Failsafe.Run(() =>
            {
                if (!NTargetManager.Instance.IsInSelection)
                    ForecastDisplay.Point(____healthBar);
            }
        );
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreatureStateDisplay), "OnUnhovered")]
    private static void AfterLeaveBar(NHealthBar ____healthBar)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Leave(____healthBar));
    }

    /// <summary>
    ///     A controller can't point at a bar, so its focus on the creature opens the bar's tooltip.
    /// </summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreature), "OnFocus")]
    private static void AfterFocusCreature(NCreature __instance)
    {
        ModEntry.Failsafe.Run(() =>
            {
                if (__instance.IsFocused
                    && !NTargetManager.Instance.IsInSelection
                    && NControllerManager.Instance!.IsUsingDirectionalNavigation)
                    ForecastDisplay.Point(BarOf(__instance), true);
            }
        );
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreature), "OnUnfocus")]
    private static void AfterUnfocusCreature(NCreature __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Leave(BarOf(__instance)));
    }

    /// <summary>
    ///     The game puts its own tooltips beside the creature again whenever the combat changes.
    /// </summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreature), nameof(NCreature.ShowHoverTips))]
    private static void AfterShowHoverTips(NCreature __instance)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.MakeRoom(__instance));
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMultiplayerPlayerState), "OnFocus")]
    private static void AfterFocusPlayer(NHealthBar ____healthBar)
    {
        ModEntry.Failsafe.Run(() =>
            {
                if (!NTargetManager.Instance.IsInSelection)
                    ForecastDisplay.Point(____healthBar);
            }
        );
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMultiplayerPlayerState), "OnUnfocus")]
    private static void AfterUnfocusPlayer(NHealthBar ____healthBar)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.Leave(____healthBar));
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreatureStateDisplay), nameof(NCreatureStateDisplay.ShowNameplate))]
    private static void AfterShowNameplate(NHealthBar ____healthBar)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.FadeRows(____healthBar, true));
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCreatureStateDisplay), nameof(NCreatureStateDisplay.HideNameplate))]
    private static void AfterHideNameplate(NHealthBar ____healthBar)
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.FadeRows(____healthBar, false));
    }

    private static NHealthBar BarOf(NCreature creature)
    {
        return creature.GetNode<NHealthBar>("%HealthBar/%HealthBar");
    }
}

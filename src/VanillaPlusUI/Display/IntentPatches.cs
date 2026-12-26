using System.Collections.Generic;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows the game's intents. Harmony calls the method by reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch(typeof(NIntent))]
internal static class IntentPatches
{
    [HarmonyPostfix]
    [HarmonyPatch("UpdateVisuals")]
    private static void AfterUpdateVisuals(
        AbstractIntent ____intent,
        IEnumerable<Creature> ____targets,
        Creature ____owner,
        MegaRichTextLabel ____valueLabel
    )
    {
        ModEntry.Failsafe.Run(() => ForecastDisplay.AddTotal(____valueLabel, ____intent, ____targets, ____owner));
    }
}

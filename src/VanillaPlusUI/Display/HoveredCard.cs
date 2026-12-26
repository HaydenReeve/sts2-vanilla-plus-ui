using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Display;

/// <summary>
///     Follows the card you hover, hold, or aim, and asks for the round after it. The game already
///     tells the other players about the card, and the card's own text about its target, so this
///     listens to both and does nothing between them. Harmony calls <see cref="AfterAim"/> by
///     reflection.
/// </summary>
// ReSharper disable UnusedMember.Local
// ReSharper disable InconsistentNaming
[HarmonyPatch]
internal static class HoveredCard
{
    /// <summary>
    ///     How long the display waits before it lets go of a card, in seconds. The mouse can be over none
    ///     for a few frames as it crosses the hand.
    /// </summary>
    private const double LETS_GO = 0.1;

    private static CardModel? card;

    /// <summary>
    ///     Starts to follow the cards of the run that has just started. It takes the game's own event,
    ///     because a patch on the small methods that lead to it can be passed over: once another mod has
    ///     patched the hand, the runtime has already built them into the hand's code.
    /// </summary>
    public static void Follow()
    {
        RunManager.Instance.HoveredModelTracker.HoverChanged += OnHoverChanged;
    }

    private static void OnHoverChanged(ulong playerId)
    {
        if (playerId != LocalContext.NetId)
            return;

        // A held card comes before one under the mouse.
        CardModel? now = RunManager.Instance.HoveredModelTracker.GetHoveredModel(playerId) as CardModel;
        if (now == card)
            return;

        card = now;
        ModEntry.Failsafe.Run(card is null ? LetGo : () => ForecastFeed.Preview(card, null));
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCard), nameof(NCard.SetPreviewTarget))]
    private static void AfterAim(NCard __instance, Creature? creature)
    {
        if (card is not null && __instance.Model == card)
            ModEntry.Failsafe.Run(() => ForecastFeed.Preview(card, creature));
    }

    private static void LetGo()
    {
        ((SceneTree)Engine.GetMainLoop()).CreateTimer(LETS_GO).Timeout += () =>
        {
            if (card is null)
                ModEntry.Failsafe.Run(ForecastFeed.EndPreview);
        };
    }
}

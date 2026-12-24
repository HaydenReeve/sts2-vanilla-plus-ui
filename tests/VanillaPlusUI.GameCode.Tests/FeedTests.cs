using System;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Runs the frames in which the forecast of a hovered card is worked out and handed to the
///     display.
/// </summary>
public class FeedTests
{
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), null)]
    [InlineData(typeof(TwinStrike), Refusal.Unreadable)]
    public void TheDisplayLearnsWhyACardHasNoPreview(Type type, Refusal? reason)
    {
        using Fight fight = new();
        (CardModel, Creature?)? hovered = (fight.Add(PileType.Hand, type), fight.Enemies[0]);
        AccessTools.Field(typeof(ForecastFeed), "preview").SetValue(null, hovered);
        AccessTools.Field(typeof(ForecastFeed), "listening").SetValue(null, false);

        // The first frame ends with the round as it stands, and the card's own forecast follows.
        for (int frame = 0; frame < 1_000; frame++)
            AccessTools.Method(typeof(ForecastFeed), "OnFrame").Invoke(null, null);

        Assert.NotNull(ForecastFeed.Last);
        Assert.Equal(reason, ForecastDisplay.Refused);
    }
}

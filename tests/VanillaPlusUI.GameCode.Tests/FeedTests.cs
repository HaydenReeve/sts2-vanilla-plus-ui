using System;
using System.Threading;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

using Shouldly;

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
    private static readonly TimeSpan longEnough = TimeSpan.FromSeconds(30);

    [GameTheory]
    [InlineData(typeof(StrikeIronclad), null)]
    [InlineData(typeof(TwinStrike), Refusal.Unreadable)]
    public void TheDisplayLearnsWhyACardHasNoPreview(Type type, Refusal? reason)
    {
        using Fight fight = new();
        Hover(fight.Add(PileType.Hand, type), fight.Enemies[0]);
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();

        // The first frame ends with the round as it stands, and the card's own forecast follows.
        for (int frame = 0; frame < 1_000; frame++)
            OnFrame();

        Assert.NotNull(ForecastFeed.Last);
        Assert.Equal(reason, ForecastDisplay.Refused);
    }

    [GameFact]
    public void AFrameNeverReadsNewCodeItself()
    {
        using Fight fight = new();
        Hover(null, null);
        ModelReader.Forget();

        OnFrame();

        ForecastFeed.Last.ShouldBeNull();
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();
        for (int frame = 0; frame < 1_000; frame++)
            OnFrame();

        ForecastFeed.Last.ShouldNotBeNull();
    }

    /// <summary>
    ///     The game can say more than once that the same card is hovered.
    /// </summary>
    [GameFact]
    public void ACardThatIsStillHoveredStartsNothingAndAllocatesNothing()
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        Hover(card, fight.Enemies[0]);
        Creature enemy = fight.Enemies[0];
        ForecastFeed.Preview(card, enemy);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ForecastFeed.Preview(card, enemy);

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
        AccessTools.Field(typeof(ForecastFeed), "listening").GetValue(null).ShouldBe(false);
    }

    /// <summary>
    ///     Leaves the feed as it is once the game has said that <paramref name="card"/> is hovered,
    ///     without the frames that only a running game has.
    /// </summary>
    private static void Hover(CardModel? card, Creature? target)
    {
        (CardModel, Creature?)? hovered = card is null ? null : (card, target);
        AccessTools.Field(typeof(ForecastFeed), "preview").SetValue(null, hovered);
        AccessTools.Field(typeof(ForecastFeed), "listening").SetValue(null, false);
        AccessTools.Property(typeof(ForecastFeed), nameof(ForecastFeed.Last)).SetValue(null, null);
    }

    private static void OnFrame()
    {
        AccessTools.Method(typeof(ForecastFeed), "OnFrame").Invoke(null, null);
    }
}

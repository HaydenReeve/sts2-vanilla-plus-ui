using System;
using System.Threading;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;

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
        Creature enemy = fight.Enemies[0];
        Hover(card, enemy);
        Finish();

        long before = GC.GetAllocatedBytesForCurrentThread();
        ForecastFeed.Preview(card, enemy);

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
        IsListening().ShouldBeFalse();
    }

    /// <summary>
    ///     A round with orbs takes many frames, and a mouse can cross a card in each of them.
    /// </summary>
    [GameFact]
    public void ANewCardUnderTheMouseLeavesTheForecastOfTheRoundAlone()
    {
        using Fight fight = new(3);
        for (int i = 0; i < 3; i++)
            fight.AddOrb(typeof(LightningOrb), 3);

        CardModel[] cards =
        [
            fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Add(PileType.Hand, typeof(DefendIronclad)),
        ];
        Hover(null, null);
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();

        for (int frame = 0; frame < 1_000 && ForecastFeed.Last is null; frame++)
        {
            ForecastFeed.Preview(cards[frame % 2], null);
            OnFrame();
        }

        ForecastFeed.Last.ShouldNotBeNull();
    }

    /// <summary>
    ///     The card kills the enemy that attacks too often to forecast.
    /// </summary>
    [GameFact]
    public void ARoundThatIsTooMuchWorkNeverTakesTheForecastOfACard()
    {
        using Fight fight = new(2);
        Creature enemy = fight.Enemies[0];
        fight.Attack(enemy, 1, ForecastRunner.MAX_EFFECTS + 1);
        Fight.SetHp(enemy, 1, 40);
        Hover(fight.Add(PileType.Hand, typeof(StrikeIronclad)), enemy);

        Finish();

        ForecastDisplay.Refused.ShouldBeNull();
        ForecastFeed.Last.ShouldBeNull();
    }

    /// <summary>
    ///     Starts the feed again, as the game does once it has changed the fight, with
    ///     <paramref name="card"/> under the mouse.
    /// </summary>
    private static void Hover(CardModel? card, Creature? target)
    {
        if (card is null)
            ForecastFeed.EndPreview();
        else
            ForecastFeed.Preview(card, target);

        ForecastFeed.Restart();
    }

    /// <summary>
    ///     Runs frames until the feed has nothing left to do.
    /// </summary>
    private static void Finish()
    {
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();
        SpinWait.SpinUntil(
                () =>
                {
                    OnFrame();
                    return !IsListening();
                },
                longEnough
            )
            .ShouldBeTrue();
    }

    private static bool IsListening()
    {
        return (bool)AccessTools.Field(typeof(ForecastFeed), "listening").GetValue(null)!;
    }

    private static void OnFrame()
    {
        AccessTools.Method(typeof(ForecastFeed), "OnFrame").Invoke(null, null);
    }
}

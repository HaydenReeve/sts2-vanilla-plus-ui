using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Hovers, holds, and aims cards as the game's hand does, beside another mod that patches the hand.
/// </summary>
public class HoveredCardTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } = [typeof(Untargeted), typeof(ForAnyPlayer)];

    static HoveredCardTests()
    {
        Harmony harmony = new("VanillaPlusUI.GameCode.Tests.Hand");
        // The other mod loads first. The runtime then compiles the patched method at once, with the small
        // methods that it calls built in, so no later patch on those is ever run from there.
        harmony.Patch(
            AccessTools.Method(typeof(HoveredCardTests), nameof(StartCardPlay)),
            postfix: new HarmonyMethod(typeof(HoveredCardTests), nameof(DoNothing))
        );
        harmony.CreateClassProcessor(typeof(HoveredCard)).Patch();
    }

    [GameTheory]
    [InlineData(typeof(Untargeted))]
    [InlineData(typeof(DefendIronclad))]
    [InlineData(typeof(ForAnyPlayer))]
    [InlineData(typeof(Thunderclap))]
    [InlineData(typeof(SwordBoomerang))]
    public void AHeldCardThatNeedsNoAimKeepsItsForecast(Type type)
    {
        using Fight fight = new(2, playerCount: 2);
        CardModel card = StartHovering(fight, type);
        ForecastResult hovered = Shown(card);

        Hold(card);

        Shown(card).ShouldBeSameAs(hovered);
    }

    [GameFact]
    public void ACardHeldWithoutAHoverHasAForecast()
    {
        using Fight fight = new();
        CardModel card = StartHovering(fight, typeof(DefendIronclad));
        Tracker.OnLocalCardUnhovered();
        Settle();
        ShouldShowNoCard();

        StartCardPlay(Tracker, card);
        Settle();

        Shown(card);
    }

    [GameFact]
    public void ADefendAimedAtYourselfKeepsItsForecast()
    {
        using Fight fight = new();
        CardModel card = StartHovering(fight, typeof(DefendIronclad));
        Hold(card);

        Aim(card, fight.You);

        WorstHp(Shown(card), fight.You).ShouldBe(75);
    }

    [GameFact]
    public void AnAttackShowsTheEnemyItIsAimedAt()
    {
        using Fight fight = new(2);
        CardModel card = StartHovering(fight, typeof(StrikeIronclad));
        Hold(card);
        ShouldShowNoCard();

        foreach (Creature enemy in fight.Enemies)
        {
            Aim(card, enemy);
            ForecastResult shown = Shown(card);
            fight.Enemies.Select(e => WorstHp(shown, e)).ShouldBe(fight.Enemies.Select(e => e == enemy ? 34 : 40));
        }

        Aim(card, null);
        ShouldShowNoCard();
    }

    [GameFact]
    public void ACardForATeammateShowsTheOneItIsAimedAt()
    {
        using Fight fight = new(playerCount: 3);
        CardModel card = StartHovering(fight, typeof(Lift));
        Hold(card);
        ShouldShowNoCard();

        Creature[] others = fight.Others.ToArray();
        foreach (Creature other in others)
        {
            Aim(card, other);
            ForecastResult shown = Shown(card);
            WorstHp(shown, other).ShouldBeGreaterThan(WorstHp(shown, others.Single(o => o != other)));
        }
    }

    /// <summary>
    ///     The game lets go of the target first, and the mouse can still be over the card.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AForecastEndsWhenTheCardGoesBackToTheHand(bool isStillHovered)
    {
        using Fight fight = new(2);
        CardModel card = StartHovering(fight, typeof(StrikeIronclad));
        Hold(card);
        Aim(card, fight.Enemies[1]);
        Shown(card);

        if (isStillHovered)
            Tracker.OnLocalCardHovered(card);

        Aim(card, null);
        Tracker.OnLocalCardDeselected();
        Settle();

        ShouldShowNoCard();
        ForecastFeed.Previewed.ShouldBe(isStillHovered ? card : null);
    }

    [GameFact]
    public void AForecastEndsWhenTheCardIsPlayed()
    {
        using Fight fight = new();
        CardModel card = StartHovering(fight, typeof(DefendIronclad));
        Hold(card);

        fight.PlayNow(card, null);
        Tracker.OnLocalCardDeselected();
        ForecastFeed.Restart();
        Settle();

        ShouldShowNoCard();
        ForecastFeed.Previewed.ShouldBeNull();
    }

    [GameFact]
    public void ACardThatAnotherPlayerHoversShowsNothing()
    {
        using Fight fight = new(playerCount: 2);
        CardModel card = StartHovering(fight, typeof(DefendIronclad));

        AccessTools.Method(typeof(HoveredCard), "OnHoverChanged").Invoke(null, [fight.Others.Single().Player!.NetId]);

        ForecastFeed.Previewed.ShouldBe(card);
    }

    private static HoveredModelTracker Tracker => RunManager.Instance.HoveredModelTracker;

    /// <summary>
    ///     Puts a card in your hand and the mouse over it.
    /// </summary>
    private static CardModel StartHovering(Fight fight, Type type)
    {
        HoveredCard.Follow();
        CardModel card = fight.Add(PileType.Hand, type);
        // The last test's card can still be in the feed.
        ForecastFeed.EndPreview();
        ForecastFeed.Restart();
        Tracker.OnLocalCardHovered(card);
        Settle();
        return card;
    }

    /// <summary>
    ///     Takes a hovered card up. It leaves the row of cards, and the mouse with it, before it is held.
    /// </summary>
    private static void Hold(CardModel card)
    {
        Tracker.OnLocalCardUnhovered();
        StartCardPlay(Tracker, card);
        Settle();
    }

    /// <summary>
    ///     Stands for the method of the game's hand with the same name, which other mods patch.
    /// </summary>
    private static void StartCardPlay(HoveredModelTracker tracker, CardModel card)
    {
        tracker.OnLocalCardSelected(card);
    }

    private static void DoNothing() { }

    private static void Aim(CardModel card, Creature? target)
    {
        NCard node = (NCard)RuntimeHelpers.GetUninitializedObject(typeof(NCard));
        AccessTools.Field(typeof(NCard), "_model").SetValue(node, card);
        node.SetPreviewTarget(target);
        Settle();
    }

    /// <summary>
    ///     Lets the time pass that the display waits, and then runs its frames.
    /// </summary>
    private static void Settle()
    {
        Headless.EndTimers();
        FeedTests.Finish();
    }

    /// <summary>
    ///     Returns the forecast on display, which has to be the one after <paramref name="card"/>.
    /// </summary>
    private static ForecastResult Shown(CardModel card)
    {
        ShownCard().ShouldBe(card.Id.ToString());
        return (ForecastResult)AccessTools.Field(typeof(ForecastDisplay), "shown").GetValue(null)!;
    }

    private static void ShouldShowNoCard()
    {
        ShownCard().ShouldBeNull();
        ForecastFeed.Last.ShouldNotBeNull();
    }

    private static object? ShownCard()
    {
        return AccessTools.Field(typeof(ForecastDisplay), "card").GetValue(null);
    }

    private static int WorstHp(ForecastResult result, Creature creature)
    {
        return result.For(CreatureMap.IdOf(creature)).WorstHp;
    }

    private abstract class Guard(TargetType target) : CardModel(1, CardType.Skill, CardRarity.Common, target)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await CreatureCmd.GainBlock(Owner.Creature, 5m, ValueProp.Move, cardPlay);
        }
    }

    private sealed class Untargeted() : Guard(TargetType.None);

    private sealed class ForAnyPlayer() : Guard(TargetType.AnyPlayer);
}

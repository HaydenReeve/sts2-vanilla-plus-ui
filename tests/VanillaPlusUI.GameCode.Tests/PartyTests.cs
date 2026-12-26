using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Previews your cards while something in the party answers where cards go.
/// </summary>
public class PartyTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } = [typeof(DealingPower), typeof(GreetingPower)];

    /// <summary>
    ///     This card answers only its own moves.
    /// </summary>
    [GameTheory]
    [InlineData((int)PileType.Hand)]
    [InlineData((int)PileType.Draw)]
    [InlineData((int)PileType.Exhaust)]
    public void ACardOfAnotherPlayerLeavesYourPreviewsAlone(int pile)
    {
        using Fight fight = new(1, 10, 2);
        fight.Add((PileType)pile, typeof(SovereignBlade), fight.Others.Single());

        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, typeof(StrikeIronclad))));
        fight.Enemies[0].CurrentHp.ShouldBe(34);
        fight.You.CurrentHp.ShouldBe(70);

        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, typeof(DefendIronclad))));
        fight.You.CurrentHp.ShouldBe(65);
    }

    /// <summary>
    ///     This card moves others, and a Sovereign Blade answers its own moves with effects on screen.
    /// </summary>
    [GameFact]
    public void AForgeEffectChangesNothing()
    {
        using Fight fight = new(1, 10, 2);
        fight.Add(PileType.Hand, typeof(SovereignBlade), fight.Others.Single());
        fight.Add(PileType.Draw, typeof(DefendIronclad));

        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, typeof(ShrugItOff))));
        fight.You.CurrentHp.ShouldBe(78);
    }

    /// <summary>
    ///     Another player's Feel No Pain and Black Hole wait for an exhaust and for stars, which neither
    ///     card brings. Your Ripple Basin gives 4 block at the end of a turn without an attack.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DefendIronclad), 79)]
    [InlineData(typeof(StrikeIronclad), 70)]
    public void AnAttackCostsYouTheBlockOfARippleBasin(Type card, int hp)
    {
        using Fight fight = new(1, 10, 2);
        fight.Give<FeelNoPainPower>(fight.Others.Single(), 3).Give<BlackHolePower>(fight.Others.Single(), 3);
        fight.GiveRelic(typeof(RippleBasin));

        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, card)));
        fight.You.CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     Black Hole hits every enemy when its owner gains stars, which this card gives you.
    /// </summary>
    [GameFact]
    public void ACardThatGivesStarsIsSeenByABlackHole()
    {
        using Fight fight = new(1, 10, 2);
        fight.Give<BlackHolePower>(fight.You, 3);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, typeof(Venerate)))!;

        comparison.Refused.ShouldBe("CARD.VENERATE");
    }

    /// <summary>
    ///     Both give 3 or 4 block for a card that costs 2 or more, and Bash does.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DefendIronclad), 75)]
    [InlineData(typeof(Bash), 77)]
    public void WhatACardCostsDecidesWhatAnswersIt(Type card, int hp)
    {
        using Fight fight = new(1, 10, 2);
        fight.Give<DanseMacabrePower>(fight.You, 3).GiveRelic(typeof(IntimidatingHelmet));
        fight.Give<DanseMacabrePower>(fight.Others.Single(), 3);

        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, card)));
        fight.You.CurrentHp.ShouldBe(hp);
        fight.Others.Single().CurrentHp.ShouldBe(70);
    }

    /// <summary>
    ///     These wait for a hit that their owner takes or deals, and your Strike is neither.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(RupturePower))]
    [InlineData(typeof(MonarchsGazePower))]
    [InlineData(typeof(DemonTongue))]
    [InlineData(typeof(HandDrill))]
    [InlineData(typeof(MightyWings))]
    public void AHitIsNothingToWhoTakesNoPartInIt(Type held)
    {
        using Fight fight = new(1, 10, 2);
        Creature other = fight.Others.Single();
        _ = held.IsAssignableTo(typeof(PowerModel)) ? fight.Give(other, held, 2) : fight.GiveRelic(held, other);

        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, typeof(StrikeIronclad))));
        fight.Enemies[0].CurrentHp.ShouldBe(34);
        fight.Enemies[0].Powers.ShouldBeEmpty();
    }

    /// <summary>
    ///     Osty makes the attack, so Monarch's Gaze of its player doesn't answer it. A Strike of theirs
    ///     takes Strength from the enemy, which has no preview.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Unleash), null)]
    [InlineData(typeof(StrikeIronclad), "CARD.STRIKE_IRONCLAD")]
    public void MonarchsGazeAnswersOnlyTheHitsOfItsOwner(Type card, string? refused)
    {
        using Fight fight = new(1, 10, 2);
        fight.SummonOsty(6).Give<MonarchsGazePower>(fight.You, 1);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, card))!;

        comparison.Refused.ShouldBe(refused);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     This card costs you HP, and then Demon Tongue heals you.
    /// </summary>
    [GameFact]
    public void ACardThatHurtsYouIsSeenByYourRelics()
    {
        using Fight fight = new(1, 10, 2);
        fight.GiveRelic(typeof(DemonTongue));

        fight.TryPlay(fight.Add(PileType.Hand, typeof(Bloodletting)))!.Refused.ShouldBe("CARD.BLOODLETTING");
    }

    /// <summary>
    ///     This relic hits every enemy when a card of its owner exhausts.
    /// </summary>
    [GameFact]
    public void ACardThatExhaustsIsSeenByTheRelicsOfItsOwner()
    {
        using Fight fight = new(1, 10, 2);
        fight.GiveRelic(typeof(CharonsAshes), fight.Others.Single());
        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, typeof(Impervious))));
        fight.Enemies[0].CurrentHp.ShouldBe(40);

        fight.GiveRelic(typeof(CharonsAshes));
        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, typeof(Impervious))));
        fight.Enemies[0].CurrentHp.ShouldBe(37);
    }

    /// <summary>
    ///     One power makes a card once yours is played, and the other gives block for the card it made.
    /// </summary>
    [GameTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ACardThatSomethingElseMovesIsSeen(bool isMade, bool isAnswered)
    {
        using Fight fight = new(1, 10, 2);
        if (isMade)
            fight.Give<DealingPower>(fight.You, 1);

        if (isAnswered)
            fight.Give<GreetingPower>(fight.Others.Single(), 4);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, typeof(DefendIronclad)))!;

        comparison.Differences.ShouldBeEmpty();
        (comparison.Refused is not null).ShouldBe(isMade && isAnswered);
    }

    private static void AssertRight(Comparison? comparison)
    {
        comparison.ShouldNotBeNull();
        comparison.Refused.ShouldBeNull();
        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    private abstract class Counter : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;
    }

    /// <summary>
    ///     Puts a Slimed in its owner's discard pile whenever they play a card.
    /// </summary>
    private sealed class DealingPower : Counter
    {
        public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Slimed made = Owner.CombatState!.CreateCard<Slimed>(Owner.Player!);
            await CardPileCmd.AddGeneratedCardToCombat(made, PileType.Discard, Owner.Player);
        }
    }

    /// <summary>
    ///     Gives its owner block whenever a Slimed changes piles.
    /// </summary>
    private sealed class GreetingPower : Counter
    {
        public override async Task AfterCardChangedPiles(CardModel card, PileType oldPileType, AbstractModel? clonedBy)
        {
            if (card is Slimed)
                await CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }
}

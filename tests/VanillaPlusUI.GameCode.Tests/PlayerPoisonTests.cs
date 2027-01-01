using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Poison hits a player as their next turn starts, which only comes while an enemy is alive.
/// </summary>
public class PlayerPoisonTests
{
    /// <summary>
    ///     Poison goes through the 2 block that the attack leaves, which is gone by then.
    /// </summary>
    [GameFact]
    public void PoisonCountsWhileAnEnemyIsAlive()
    {
        using Fight fight = Poisoned(5);
        fight.You.GainBlockInternal(12);

        LineText line = Line(fight);

        (line.Loss, line.BlockLeft, line.InDoubt, line.Heart.Dies).ShouldBe((5, 2, false, false));
        fight.AssertRight(75);
    }

    /// <summary>
    ///     The attack leaves you 5 HP. It takes 1 more to live.
    /// </summary>
    [GameTheory]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void PoisonThatKillsYouIsADeath(int hp, bool dies)
    {
        using Fight fight = Poisoned(5);
        Fight.SetHp(fight.You, hp, 80);

        LineText line = Line(fight);

        (line.Loss, line.Heart.Dies).ShouldBe((15, dies));
        fight.AssertRight(dies ? 0 : 1);
    }

    /// <summary>
    ///     To live, you also need the HP that Poison takes after the attack.
    /// </summary>
    [GameFact]
    public void AnAttackThatKillsYouCountsThePoisonAfterIt()
    {
        using Fight fight = Poisoned(5, 21);
        Fight.SetHp(fight.You, 9, 80);

        Line(fight).Loss.ShouldBe(26);
    }

    [GameFact]
    public void ACardThatWinsTheFightLeavesNoPoison()
    {
        using Fight fight = Poisoned(5);
        Fight.SetHp(fight.Enemies[0], 6, 40);
        CardModel strike = fight.Add(PileType.Hand, typeof(StrikeIronclad));

        ForecastResult won = fight.Preview(strike, fight.Enemies[0]).Result!;

        (GainTests.LineOf(fight.You, won, null, strike)?.Loss ?? 0).ShouldBe(0);
        fight.Play(strike, fight.Enemies[0]).Differences.ShouldBeEmpty();
        fight.You.CurrentHp.ShouldBe(80);
    }

    /// <summary>
    ///     Poison kills the enemy before it attacks, and Doom after that.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(PoisonPower), 80)]
    [InlineData(typeof(DoomPower), 70)]
    public void AnEnemyThatDiesInItsTurnLeavesNoPoison(Type power, int hp)
    {
        using Fight fight = Poisoned(5);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give(fight.Enemies[0], power, 4);

        (GainTests.LineOf(fight.You, fight.Forecast()!)?.Loss ?? 0).ShouldBe(80 - hp);
        fight.AssertRight(hp);
    }

    [GameFact]
    public void AMinionThatLeavesWithItsLeaderLeavesNoPoison()
    {
        using Fight fight = Poisoned(5, enemies: 2);
        fight.Give<MinionPower>(fight.Enemies[1], 1);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give<PoisonPower>(fight.Enemies[0], 4);

        fight.AssertRight(80);
    }

    [GameFact]
    public void AnEnemyThatComesBackToLifeLeavesThePoison()
    {
        using Fight fight = new(typeof(TestSubjectBoss));
        fight.Give<PoisonPower>(fight.You, 5);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give<PoisonPower>(fight.Enemies[0], 4);

        fight.AssertRight(75);
    }

    /// <summary>
    ///     The orb kills the first enemy, whose Poison then has nobody to kill, or the second one, which
    ///     leaves the first to its Poison and wins you the fight.
    /// </summary>
    [GameFact]
    public void PoisonThatMayNotComeIsInDoubt()
    {
        using Fight fight = Poisoned(5, 0, 2);
        fight.AddOrb(typeof(LightningOrb), 1).Give<PoisonPower>(fight.Enemies[0], 4);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 3, 40);

        LineText line = Line(fight);

        (line.Loss, line.InDoubt).ShouldBe((5, true));
        fight.AssertRight();
    }

    [GameTheory]
    [InlineData(typeof(TungstenRod), 80 - 9 - 4)]
    [InlineData(typeof(DemonTongue), 80 - 10)]
    [InlineData(typeof(LizardTail), 80 - 10 - 5)]
    public void ARelicChangesWhatPoisonCosts(Type relic, int hp)
    {
        using Fight fight = Poisoned(5);
        fight.GiveRelic(relic);

        fight.AssertRight(hp);
    }

    /// <summary>
    ///     Beating Remnant caps what you lose in a turn at 20 HP, and your next turn starts the count
    ///     again.
    /// </summary>
    [GameFact]
    public void ALossCapStartsAgainBeforePoisonHits()
    {
        using Fight fight = Poisoned(25, 30);
        fight.GiveRelic(typeof(BeatingRemnant));

        fight.AssertRight(40);
    }

    /// <summary>
    ///     Constrict uses up Demon Tongue as your turn ends, and your next turn makes it ready again.
    /// </summary>
    [GameFact]
    public void ARelicThatActsOnceATurnIsReadyAgainBeforePoisonHits()
    {
        using Fight fight = Poisoned(5);
        fight.Give<ConstrictPower>(fight.You, 4).GiveRelic(typeof(DemonTongue));

        fight.AssertRight(70);
    }

    /// <summary>The attack takes the first of it.</summary>
    [GameTheory]
    [InlineData(1, 75)]
    [InlineData(2, 80)]
    public void BufferThatIsLeftStopsPoison(int buffer, int hp)
    {
        using Fight fight = Poisoned(5);
        fight.Give<BufferPower>(fight.You, buffer);

        fight.AssertRight(hp);
    }

    [GameFact]
    public void SomethingBringsYouBackFromPoison()
    {
        using Fight fight = Poisoned(5);
        Fight.SetHp(fight.You, 13, 80);
        fight.GivePotion(typeof(FairyInABottle));

        fight.AssertRight(24);
    }

    /// <summary>
    ///     Accelerant on an enemy makes your Poison hit again, for 1 less.
    /// </summary>
    [GameFact]
    public void AccelerantMakesPoisonHitAgain()
    {
        using Fight fight = Poisoned(5);
        fight.Give<AccelerantPower>(fight.Enemies[0], 1);

        fight.AssertRight(80 - 10 - 5 - 4);
    }

    [GameFact]
    public void EachPlayerHasTheirOwnPoison()
    {
        using Fight fight = new(playerCount: 2);
        Creature friend = fight.Others.Single();
        fight.Give<PoisonPower>(fight.You, 3).Give<PoisonPower>(friend, 7);

        ForecastResult result = fight.Forecast()!;

        GainTests.LineOf(fight.You, result)!.Loss.ShouldBe(13);
        GainTests.LineOf(friend, result)!.Loss.ShouldBe(17);
        fight.AssertRight(67);
        friend.CurrentHp.ShouldBe(63);
    }

    /// <summary>
    ///     The enemies don't act before your extra turn, and the other player doesn't take it.
    /// </summary>
    [GameFact]
    public void AnExtraTurnOnlyPoisonsWhoTakesIt()
    {
        using Fight fight = new(playerCount: 2);
        Creature friend = fight.Others.Single();
        fight.Give<PoisonPower>(fight.You, 3).Give<PoisonPower>(friend, 7).Give<ExtraTurnPower>(fight.You, 1);

        fight.AssertRight(77);
        friend.CurrentHp.ShouldBe(80);
    }

    /// <summary>
    ///     What costs you no HP as your next turn starts stays out of the forecast.
    /// </summary>
    [GameFact]
    public void NothingElseOfTheNextTurnCounts()
    {
        using Fight fight = Poisoned(5);
        fight.GiveRelic(typeof(Sai)).GiveRelic(typeof(MercuryHourglass)).GiveRelic(typeof(PhylacteryUnbound));
        fight.Give<BlockNextTurnPower>(fight.You, 6);

        Lines(fight, fight.You).ShouldBe(["Hit ATTACK 10 = 70/0", "Hit POWER.POISON_POWER 5 = 65/0"]);
        Lines(fight, fight.Enemies[0]).ShouldBeEmpty();
        fight.AssertRight();
    }

    /// <summary>
    ///     Gives you <paramref name="poison"/>, against enemies that each attack for
    ///     <paramref name="damage"/>.
    /// </summary>
    private static Fight Poisoned(int poison, int damage = 10, int enemies = 1)
    {
        Fight fight = new(enemies, damage);
        return fight.Give<PoisonPower>(fight.You, poison);
    }

    private static LineText Line(Fight fight)
    {
        return GainTests.LineOf(fight.You, fight.Forecast()!)!;
    }

    internal static IEnumerable<string> Lines(Fight fight, Creature creature)
    {
        return fight.Forecast()!.Receipts[CreatureMap.IdOf(creature)].Lines.Select(RealRound.Text);
    }
}

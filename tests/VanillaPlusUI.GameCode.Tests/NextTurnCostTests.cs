using System;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Crimson Mantle and Inferno cost their owner HP as they draw their hand, before their Poison
///     hits. As with Poison, that only comes while an enemy is alive.
/// </summary>
public class NextTurnCostTests
{
    /// <summary>The attack takes 10 HP first.</summary>
    [GameTheory]
    [InlineData(typeof(CrimsonMantlePower), 80, 69)]
    [InlineData(typeof(CrimsonMantlePower), 11, 0)]
    [InlineData(typeof(InfernoPower), 80, 69)]
    [InlineData(typeof(InfernoPower), 12, 1)]
    [InlineData(typeof(InfernoPower), 11, 0)]
    public void APowerThatCostsHpCounts(Type power, int hp, int left)
    {
        using Fight fight = With(10, power);
        Fight.SetHp(fight.You, hp, 80);

        LineText line = GainTests.LineOf(fight.You, fight.Forecast()!)!;

        (line.Loss, line.InDoubt, line.Heart.Dies).ShouldBe((11, false, left == 0));
        fight.AssertRight(left);
    }

    [GameFact]
    public void InfernoKillsYouAtOneHp()
    {
        using Fight fight = With(0, typeof(InfernoPower));
        Fight.SetHp(fight.You, 1, 80);

        fight.AssertRight(0);
    }

    /// <summary>
    ///     The block that Crimson Mantle gives comes too late for the line.
    /// </summary>
    [GameFact]
    public void TheyHitBeforePoisonInTheOrderYouGotThem()
    {
        using Fight fight = With(10, typeof(InfernoPower), typeof(CrimsonMantlePower));
        fight.Give<PoisonPower>(fight.You, 5);

        PlayerPoisonTests
            .Lines(fight, fight.You)
            .ShouldBe(
                [
                    "Hit ATTACK 10 = 70/0", "Hit POWER.INFERNO_POWER 1 = 69/0",
                    "Hit POWER.CRIMSON_MANTLE_POWER 1 = 68/0",
                    "Hit POWER.POISON_POWER 5 = 63/0",
                ]
            );
        fight.AssertRight(63);
    }

    /// <summary>
    ///     The attack takes the first Buffer, and each power one more.
    /// </summary>
    [GameTheory]
    [InlineData(2, 80 - 1 - 5)]
    [InlineData(3, 80 - 5)]
    [InlineData(4, 80)]
    public void TheyUseUpTheBufferBeforePoisonHits(int buffer, int hp)
    {
        using Fight fight = With(10, typeof(CrimsonMantlePower), typeof(InfernoPower));
        fight.Give<PoisonPower>(fight.You, 5).Give<BufferPower>(fight.You, buffer);

        fight.AssertRight(hp);
    }

    /// <summary>
    ///     Demon Tongue heals the first HP that you lose in your turn.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DemonTongue), 80 - 10 - 1)]
    [InlineData(typeof(TungstenRod), 80 - 9)]
    public void ARelicChangesWhatTheyCost(Type relic, int hp)
    {
        using Fight fight = With(10, typeof(CrimsonMantlePower), typeof(InfernoPower));
        fight.GiveRelic(relic);

        fight.AssertRight(hp);
    }

    [GameFact]
    public void ACardThatWinsTheFightLeavesNoCost()
    {
        using Fight fight = With(10, typeof(CrimsonMantlePower), typeof(InfernoPower));
        Fight.SetHp(fight.Enemies[0], 6, 40);
        CardModel strike = fight.Add(PileType.Hand, typeof(StrikeIronclad));

        ForecastResult won = fight.Preview(strike, fight.Enemies[0]).Result!;

        (GainTests.LineOf(fight.You, won, null, strike)?.Loss ?? 0).ShouldBe(0);
        fight.Play(strike, fight.Enemies[0]).Differences.ShouldBeEmpty();
        fight.You.CurrentHp.ShouldBe(80);
    }

    /// <summary>
    ///     Loop sets off the orb again, and Inferno burns the enemies, but not before your next turn.
    /// </summary>
    [GameFact]
    public void TheEnemiesKeepWhatTheyHaveAsYourTurnStarts()
    {
        using Fight fight = With(10, typeof(CrimsonMantlePower), typeof(InfernoPower));
        fight.AddOrb(typeof(LightningOrb), 1).Give<LoopPower>(fight.You, 1);

        fight.Forecast()!
            .Receipts[CreatureMap.IdOf(fight.Enemies[0])]
            .Lines.ShouldHaveSingleItem()
            .HpAfter.ShouldBe(37);
        fight.AssertRight(68);
    }

    [GameFact]
    public void EachPlayerPaysForTheirOwn()
    {
        using Fight fight = new(playerCount: 2);
        Creature friend = fight.Others.Single();
        Give(fight, fight.You, typeof(InfernoPower));
        Give(fight, friend, typeof(InfernoPower));
        Give(fight, friend, typeof(CrimsonMantlePower));

        fight.AssertRight(69);
        friend.CurrentHp.ShouldBe(68);
    }

    /// <summary>
    ///     Gives you <paramref name="powers"/>, which each cost 1 HP a turn, against an enemy that attacks
    ///     for <paramref name="damage"/>.
    /// </summary>
    private static Fight With(int damage, params Type[] powers)
    {
        Fight fight = new(1, damage);
        foreach (Type power in powers)
            Give(fight, fight.You, power);

        return fight;
    }

    private static void Give(Fight fight, Creature player, Type power)
    {
        fight.Give(player, power, 6);
        PowerModel given = player.Powers.Single(p => p.GetType() == power);
        given.DynamicVars["SelfDamage"].BaseValue = 1m;
    }
}

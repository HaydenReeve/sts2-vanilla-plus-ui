using System;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Rounds where the order in which effects act decides the HP they leave.
/// </summary>
public class OrderTests
{
    /// <summary>
    ///     Doom kills a player on 10 HP or less. Constrict takes 3 of 12, so it only matters when it comes
    ///     first.
    /// </summary>
    [GameTheory]
    [InlineData("DoomPower", "ConstrictPower", 9)]
    [InlineData("ConstrictPower", "DoomPower", 0)]
    public void DoomActsWhereItWasGained(string first, string second, int hp)
    {
        using Fight fight = new(damage: 0);
        Fight.SetHp(fight.You, 12, 80);
        Give(first);
        Give(second);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(hp, fight.You.CurrentHp);

        void Give(string power)
        {
            fight.Give(
                fight.You,
                power == "DoomPower" ? typeof(DoomPower) : typeof(ConstrictPower),
                power == "DoomPower" ? 10 : 3
            );
        }
    }

    /// <summary>Buffer stops whichever comes first.</summary>
    [GameTheory]
    [InlineData(true, 73)]
    [InlineData(false, 78)]
    public void ConstrictAndDemiseActInTheOrderTheyWereGained(bool demiseFirst, int hp)
    {
        using Fight fight = new(damage: 0);
        fight.Give<BufferPower>(fight.You, 1);
        Type[] order = demiseFirst
            ? [typeof(DemisePower), typeof(ConstrictPower)]
            : [typeof(ConstrictPower), typeof(DemisePower)];
        foreach (Type power in order)
            fight.Give(fight.You, power, power == typeof(DemisePower) ? 2 : 7);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(hp, fight.You.CurrentHp);
    }

    [GameFact]
    public void ConstrictEndsWhenItsGiverDies()
    {
        using Fight fight = new(2, 0);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.AddOrb(typeof(GlassOrb), 1).Give<ConstrictPower>(fight.You, 3);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(80, fight.You.CurrentHp);
    }

    /// <summary>
    ///     The Dark that you evoke kills the giver after the game has listed what acts as the turn ends.
    ///     Each Constrict then still acts once, though it is gone.
    /// </summary>
    [GameFact]
    public void ConstrictActsOnceMoreWhenItsGiverDiesAsTheTurnEnds()
    {
        using Fight fight = new(2, 0, 2);
        Creature other = fight.Others.Single();
        Fight.SetHp(fight.Enemies[0], 3, 40);
        _ = fight.AddOrb(typeof(DarkOrb), 1).Give<ConsumingShadowPower>(fight.You, 1);
        _ = fight.Give<ConstrictPower>(fight.You, 3).Give<ConstrictPower>(other, 4);

        Assert.Empty(fight.Play().Differences);
        Assert.True(fight.Enemies.Count == 1 || fight.Enemies[0].IsDead);
        Assert.Equal((77, 76), (fight.You.CurrentHp, other.CurrentHp));
    }

    [GameFact]
    public void LoopTriggersWithoutTheFocusThatWoreOff()
    {
        using Fight fight = new(damage: 0);
        fight.AddOrb(typeof(LightningOrb), 1);
        // Hotfix gives the Focus itself.
        fight.Give<HotfixPower>(fight.You, 2).Give<LoopPower>(fight.You, 1);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(32, fight.Enemies[0].CurrentHp);
    }

    /// <summary>
    ///     Mercury Hourglass deals 3 damage as your next turn starts, by when the enemy is Intangible.
    /// </summary>
    [GameFact]
    public void NemesisGivesIntangibleBeforeYourNextTurn()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(MercuryHourglass)).Give<NemesisPower>(fight.Enemies[0], 1);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(39, fight.Enemies[0].CurrentHp);
    }
}

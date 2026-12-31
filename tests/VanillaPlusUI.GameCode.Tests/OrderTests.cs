using System;
using System.Linq;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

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

    /// <summary>
    ///     Intangible lowers 9 Demise to 1. The last stack wears off as the enemies' turn ends, which is
    ///     when Demise hits.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DemisePower), typeof(IntangiblePower), 39)]
    [InlineData(typeof(IntangiblePower), typeof(DemisePower), 31)]
    [InlineData(typeof(DemisePower), typeof(NemesisPower), 31)]
    [InlineData(typeof(NemesisPower), typeof(DemisePower), 39)]
    public void IntangibleComesAndGoesInTheOrderItWasGained(Type first, Type second, int hp)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        foreach (Type power in (Type[])[first, second])
            fight.Give(enemy, power, power == typeof(DemisePower) ? 9 : 1);

        fight.AssertRight();

        Assert.Equal(hp, enemy.CurrentHp);
    }

    /// <summary>
    ///     Nemesis gives an Intangible as the first round ends, and removes every one as the second ends.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(NemesisPower), typeof(DemisePower), 0)]
    [InlineData(typeof(NemesisPower), typeof(DemisePower), 2)]
    [InlineData(typeof(DemisePower), typeof(NemesisPower), 2)]
    public void NemesisTakesAllIntangibleAway(Type first, Type second, int more)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        foreach (Type power in (Type[])[first, second])
            fight.Give(enemy, power, power == typeof(DemisePower) ? 9 : 1);

        fight.EndTurn();
        fight.Give<IntangiblePower>(enemy, more);

        fight.AssertRight();

        // Demise deals 9 in one of the rounds, and 1 in the other.
        Assert.Equal((30, 0), (enemy.CurrentHp, enemy.GetPowerAmount<IntangiblePower>()));
    }

    /// <summary>
    ///     A mod's power hits its owner as the enemies' turn ends, and Vulnerable adds half to that while
    ///     it lasts.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(VulnerablePower), typeof(ModdedPowerTests.RecoilPower), 30)]
    [InlineData(typeof(ModdedPowerTests.RecoilPower), typeof(VulnerablePower), 25)]
    public void VulnerableWearsOffInTheOrderItWasGained(Type first, Type second, int hp)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        foreach (Type power in (Type[])[first, second])
            fight.Give(enemy, power, power == typeof(VulnerablePower) ? 1 : 10);

        fight.AssertRight();

        Assert.Equal(hp, enemy.CurrentHp);
    }

    /// <summary>
    ///     Relics act after every power. A mod's relic therefore hits you for 10 once your Vulnerable has
    ///     worn off. One that the enemy only gives you this turn stays, and adds half.
    /// </summary>
    [GameTheory]
    [InlineData(1, 0, 70)]
    [InlineData(0, 1, 65)]
    [InlineData(1, 1, 65)]
    public void ADebuffFromTheEnemiesTurnStaysThatTurn(int before, int given, int hp)
    {
        using Fight fight = new();
        MonsterModel monster = fight.Enemies[0].Monster!;
        monster.SetMoveImmediate(
            new MoveState(
                "VULNERABLE",
                targets => PowerCmd.Apply<VulnerablePower>(
                    new ThrowingPlayerChoiceContext(),
                    targets,
                    given,
                    monster.Creature,
                    null
                ),
                new DebuffIntent()
            ) { FollowUpStateId = monster.NextMove.Id },
            true
        );
        fight.GiveRelic(typeof(ModdedRelicTests.Backlash)).Give<VulnerablePower>(fight.You, before);

        fight.AssertRight();

        Assert.Equal(hp, fight.You.CurrentHp);
    }
}

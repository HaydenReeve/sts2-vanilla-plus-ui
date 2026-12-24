using System.Linq;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Fights where what happens to one player decides what happens to another.
/// </summary>
public class CoopTests
{
    [GameFact]
    public void TheFightGoesOnForTheOthersOnceAPlayerIsDead()
    {
        using Fight fight = new(1, 10, 2);
        Fight.SetHp(fight.You, 5, 80);
        fight.GiveRelic(typeof(MercuryHourglass), fight.Others.Single());

        AssertRight(fight);
        Assert.True(fight.You.IsDead);
        Assert.Equal(70, fight.Others.Single().CurrentHp);
        Assert.Equal(37, fight.Enemies[0].CurrentHp);
    }

    /// <summary>
    ///     Your extra turn is the one in progress, and the other player's Plating has already given its
    ///     block.
    /// </summary>
    [GameFact]
    public void OnlyThePlayerInAnExtraTurnEndsIt()
    {
        using Fight fight = new(1, 10, 2);
        fight.Give<ExtraTurnPower>(fight.You, 1).Give<PlatingPower>(fight.Others.Single(), 4);
        fight.Give<ConstrictPower>(fight.Others.Single(), 3).EndTurn();

        AssertRight(fight);
        Assert.Equal(80 - 3 - 6, fight.Others.Single().CurrentHp);
    }

    /// <summary>
    ///     Only you start another turn, so the other player keeps their block and Inferno costs them no
    ///     HP.
    /// </summary>
    [GameFact]
    public void OnlyThePlayerWithAnExtraTurnStartsIt()
    {
        using Fight fight = new(1, 10, 2);
        Creature other = fight.Others.Single();
        fight.Give<ExtraTurnPower>(fight.You, 1).Give<InfernoPower>(other, 4);
        fight.GiveRelic(typeof(MercuryHourglass));
        other.GainBlockInternal(7);

        AssertRight(fight);
        Assert.Equal(7, other.Block);
        Assert.Equal(37, fight.Enemies[0].CurrentHp);
    }

    [GameFact]
    public void APlayerTakesTheirOstyWithThem()
    {
        using Fight fight = new(1, 30, 2);
        Fight.SetHp(fight.You, 5, 80);
        fight.SummonOsty(9);

        AssertRight(fight);
        Assert.True(fight.You.IsDead);
        Assert.True(fight.Me.Osty!.IsDead);
        Assert.Equal(50, fight.Others.Single().CurrentHp);
    }

    [GameFact]
    public void OrichalcumChecksEveryPlayerBeforeItGivesBlock()
    {
        using Fight fight = new(1, 10, 2);
        Creature other = fight.Others.Single();
        fight.Give<BeaconOfHopePower>(fight.You, 1);
        fight.GiveRelic(typeof(Orichalcum)).GiveRelic(typeof(Orichalcum), other);

        AssertRight(fight);
        Assert.Equal(79, other.CurrentHp);
    }

    [GameFact]
    public void ABeaconSharesBlockOnceEveryonesHasCleared()
    {
        using Fight fight = new(1, 10, 2);
        fight.Give<BeaconOfHopePower>(fight.You, 1).Give<BlockNextTurnPower>(fight.You, 10);
        fight.Others.Single().GainBlockInternal(30);

        AssertRight(fight);
        Assert.Equal(5, fight.Others.Single().Block);
    }

    [GameFact]
    public void RampartGivesNothingAsAnExtraTurnStarts()
    {
        using Fight fight = new(typeof(TurretOperatorWeak));
        Creature shield = fight.Enemies.Single(e => e.HasPower<RampartPower>());
        fight.Give<ExtraTurnPower>(fight.You, 1);
        int block = fight.Enemies.Single(e => e != shield).Block;

        AssertRight(fight);
        Assert.Equal(block, fight.Enemies.Single(e => e != shield).Block);
    }

    /// <summary>
    ///     The game gives an enemy with Plating its block as each of the players' turns starts in the
    ///     first round.
    /// </summary>
    [GameFact]
    public void AnEnemyGainsBlockAgainAsAnExtraTurnStarts()
    {
        using Fight fight = new();
        fight.Give<PlatingPower>(fight.Enemies[0], 4).Give<ExtraTurnPower>(fight.You, 1);

        AssertRight(fight);
        Assert.Equal(4, fight.Enemies[0].Block);
    }

    private static void AssertRight(Fight fight)
    {
        Comparison comparison = fight.Play();
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
    }
}

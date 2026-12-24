using System;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Potions;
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

    /// <summary>
    ///     What summons one each turn brings back one that has died, with only that much HP.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(BoundPhylactery), 6, 1)]
    [InlineData(typeof(BoundPhylactery), 0, 1)]
    [InlineData(typeof(PhylacteryUnbound), 6, 2)]
    public void AnOstyThatDiedComesBackAsTheNextTurnStarts(Type relic, int hp, int back)
    {
        using Fight fight = new();
        fight.GiveRelic(relic).SummonOsty(6);
        Creature osty = fight.Me.Osty!;
        Fight.SetHp(osty, hp, 6);

        AssertRight(fight);
        Assert.Equal((back, back), (osty.CurrentHp, osty.MaxHp));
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

    /// <summary>
    ///     Mythic Form makes a card as your next turn starts, which Pillar of Creation answers with block.
    ///     Another player's Funerary Mask makes cards too, and yours doesn't answer those.
    /// </summary>
    [GameTheory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ACardThatStartsSomethingElseHasNoPreview(bool pillar, bool isRefused)
    {
        using Fight fight = new(1, 10, 2);
        fight.GiveRelic(typeof(FuneraryMask), fight.Others.Single());
        if (pillar)
            fight.Give<PillarOfCreationPower>(fight.You, 3);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(MythicForm)));

        Assert.Equal(isRefused, comparison.Refused is not null);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     When another player forges as the next turn starts, Hammer Time forges for you as well.
    /// </summary>
    [GameFact]
    public void AnotherPlayersHammerTimeMarksWhatAnswersYourForging()
    {
        using Fight fight = new(1, 10, 2);
        Creature other = fight.Others.Single();
        fight.Give<PillarOfCreationPower>(fight.You, 3);
        fight.Give<FurnacePower>(other, 2).Give<HammerTimePower>(other, 1);

        Assert.Equal(["POWER.PILLAR_OF_CREATION_POWER"], fight.Play().Unread);
    }

    /// <summary>
    ///     A known gap. One attack takes the last HP of a player with a Fairy and sets off your Gambit.
    ///     The game sees both of you at 0 HP and calls the fight lost before the Fairy can act. The
    ///     forecast lets it act.
    /// </summary>
    [GameFact]
    public void AGambitThatLosesTheFightBeforeAFairyActsIsNotForecast()
    {
        using Fight fight = new(1, 10, 2);
        Creature other = fight.Others.Single();
        Fight.SetHp(other, 5, 80);
        fight.Give<TheGambitPower>(fight.You, 1).GivePotion(typeof(FairyInABottle), other);
        fight.Give<PlatingPower>(fight.Enemies[0], 5);

        string difference = fight.Play().Differences[0];
        Assert.Contains("forecast dead, 24/80 HP", difference);
        Assert.True(fight.IsOver);
    }

    /// <summary>
    ///     Hibernate counts down as your next turn starts. Loop's Frost still reaches the other player
    ///     when you got Loop first.
    /// </summary>
    [GameTheory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void HibernateRunsOutInTheOrderYouGotIt(bool isLoopFirst, int block)
    {
        using Fight fight = new(1, 10, 2);
        fight.AddOrb(typeof(FrostOrb), 3);
        if (isLoopFirst)
            fight.Give<LoopPower>(fight.You, 1).Give<HibernatePower>(fight.You, 1);
        else
            fight.Give<HibernatePower>(fight.You, 1).Give<LoopPower>(fight.You, 1);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(block, fight.Others.Single().Block);
    }

    /// <summary>
    ///     The Knowledge Demon heals for every player in the fight, and one it has just killed still
    ///     counts.
    /// </summary>
    [GameFact]
    public void AMoveThatCountsPlayersCountsTheDead()
    {
        using Fight fight = new(typeof(KnowledgeDemonBoss), 2);
        Creature demon = fight.Enemies.Single();
        while (demon.Monster!.NextMove.Id != "PONDER_MOVE")
            fight.EndTurn();

        Creature other = fight.Others.Single();
        Fight.SetHp(fight.You, 80, 80);
        Fight.SetHp(other, 1, 80);
        Fight.SetHp(demon, 100, 500);

        Assert.Empty(fight.Play().Differences);
        Assert.True(other.IsDead);
        Assert.Equal(160, demon.CurrentHp);
    }

    /// <summary>
    ///     A known gap. An attack works out each player's damage in turn, so Thorns on the first can take
    ///     the Ceremonial Beast's Strength before it hits the second. The forecast works out both hits
    ///     first.
    /// </summary>
    [GameFact]
    public void ThornsThatWeakensAnAttackBetweenPlayersIsNotForecast()
    {
        using Fight fight = new(typeof(CeremonialBeastBoss), 2);
        fight.EndTurn();
        Creature beast = fight.Enemies.Single();
        Fight.SetHp(beast, 53, 554);
        fight.Give<StrengthPower>(beast, 4).Give<ThornsPower>(fight.You, 3);

        string difference = fight.Play().Differences[0];

        Assert.Contains("forecast 58/80 HP 0 block, 58/80 HP 0 block", difference);
        Assert.Equal((58, 62), (fight.You.CurrentHp, fight.Others.Single().CurrentHp));
    }

    private static void AssertRight(Fight fight)
    {
        Comparison comparison = fight.Play();
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
    }
}

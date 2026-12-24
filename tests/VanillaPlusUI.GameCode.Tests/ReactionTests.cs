using System;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Fights where something before an enemy's action changes what that enemy does.
/// </summary>
public class ReactionTests
{
    /// <summary>
    ///     Mercury Hourglass deals 3 damage as your next turn starts, and the Nibbit has 5 block by then.
    /// </summary>
    [GameFact]
    public void ADefendMoveBlocksWhatComesAfterIt()
    {
        using Fight fight = new(typeof(NibbitsWeak));
        Creature nibbit = fight.Enemies[0];
        while (!nibbit.Monster!.NextMove.Intents.OfType<DefendIntent>().Any())
            fight.EndTurn();

        fight.GiveRelic(typeof(MercuryHourglass));
        int hp = nibbit.CurrentHp;

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(hp, nibbit.CurrentHp);
    }

    [GameTheory]
    [InlineData(typeof(StrengthPower), 5, 65)]
    [InlineData(typeof(WeakPower), 5, 73)]
    public void AnAttackKeepsItsPowersWhenThornsKillTheAttacker(Type power, int amount, int hp)
    {
        using Fight fight = new(enemies: 2, damage: 10, playerCount: 2);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give(fight.Enemies[0], power, amount).Give<ThornsPower>(fight.You, 3);

        AssertRight(fight, hp - 10);
        Assert.Equal(hp - 10, fight.Others.Single().CurrentHp);
    }

    private static void AssertRight(Fight fight, int hp)
    {
        Comparison comparison = fight.Play();
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
        Assert.Equal(hp, fight.You.CurrentHp);
    }
}

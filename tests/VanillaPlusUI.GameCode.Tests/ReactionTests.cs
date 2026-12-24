using System;
using System.Linq;

using MegaCrit.Sts2.Core.Models.Powers;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Fights where something before an enemy's action changes what that enemy does.
/// </summary>
public class ReactionTests
{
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

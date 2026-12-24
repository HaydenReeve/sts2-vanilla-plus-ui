using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn with every power, relic, orb, and card in the game held in turn. The forecast
///     either says it leaves the effect out, or it is right.
/// </summary>
public class EffectTests
{
    private readonly ITestOutputHelper output;

    public EffectTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameFact]
    public void EveryPowerOnYou()
    {
        // The game never gives these to a player.
        Type[] forEnemies = [typeof(FlankingPower), typeof(KnockdownPower), typeof(NemesisPower)];
        Check(Models.All<PowerModel>().Except(forEnemies), (fight, power) => fight.Give(fight.You, power, 3));
    }

    [GameFact]
    public void EveryPowerOnAnEnemy()
    {
        // The game never gives these to an enemy.
        Type[] forPlayers =
        [
            typeof(DemonFormPower), typeof(EnvenomPower), typeof(PrepTimePower), typeof(RollingBoulderPower),
        ];
        Check(Models.All<PowerModel>().Except(forPlayers), (fight, power) => fight.Give(fight.Enemies[0], power, 3));
    }

    [GameFact]
    public void EveryRelic()
    {
        Check(Models.All<RelicModel>(), (fight, relic) => fight.GiveRelic(relic));
    }

    [GameFact]
    public void EveryOrb()
    {
        Check(Models.All<OrbModel>(), (fight, orb) => fight.AddOrb(orb, 1));
    }

    [GameTheory]
    [InlineData("Hand")]
    [InlineData("Discard")]
    [InlineData("Exhaust")]
    public void EveryCardInAPile(string pile)
    {
        Check(Models.All<CardModel>(), (fight, card) => fight.Add(Enum.Parse<PileType>(pile), card));
    }

    private void Check(IEnumerable<Type> held, Action<Fight, Type> give)
    {
        List<string> wrong = [];

        foreach (Type type in held)
        {
            using Fight fight = new(2, 6);
            fight.Add(PileType.Hand, typeof(StrikeIronclad));
            for (int i = 0; i < 10; i++)
                fight.Add(PileType.Draw, typeof(DefendIronclad));

            try
            {
                give(fight, type);
                Comparison comparison = fight.Play();
                wrong.AddRange(comparison.Differences.Select(d => $"{type.Name} {d}"));
                if (comparison.Unread.Count > 0)
                    output.WriteLine($"{type.Name}: left out");
            }
            catch (GameStoppedException e)
            {
                output.WriteLine($"{type.Name}: the game stopped, {e.Message.Split('\n')[0]}");
            }
            catch (Exception e)
            {
                wrong.Add($"{type.Name}: {e.Message}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}

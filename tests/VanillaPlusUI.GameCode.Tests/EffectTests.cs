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

    /// <summary>
    ///     The powers the game never gives to a player.
    /// </summary>
    internal static IReadOnlyList<Type> ForEnemies =>
    [
        typeof(FlankingPower), typeof(KnockdownPower), typeof(NemesisPower), typeof(SlowPower),
        typeof(CrabRagePower), typeof(BattlewornDummyTimeLimitPower),
    ];

    /// <summary>
    ///     The powers the game never gives to an enemy.
    /// </summary>
    internal static IReadOnlyList<Type> ForPlayers =>
    [
        typeof(DemonFormPower), typeof(EnvenomPower), typeof(PrepTimePower), typeof(RollingBoulderPower),
        typeof(TheBombPower), typeof(InfernoPower), typeof(NeurosurgePower), typeof(NoxiousFumesPower),
        typeof(RupturePower), typeof(MagicBombPower), typeof(InsatiableDominionPower),
    ];

    public EffectTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameFact]
    public void EveryPowerOnYou()
    {
        Check(280, Models.All<PowerModel>().Except(ForEnemies), (fight, power) => fight.Give(fight.You, power, 3));
    }

    [GameFact]
    public void EveryPowerOnAnEnemy()
    {
        Check(
            268,
            Models.All<PowerModel>().Except(ForPlayers),
            (fight, power) => fight.Give(fight.Enemies[0], power, 3)
        );
    }

    [GameFact]
    public void EveryRelic()
    {
        Check(310, Models.All<RelicModel>(), (fight, relic) => fight.GiveRelic(relic));
    }

    /// <summary>
    ///     The game keeps a melted relic in the list and never asks it for anything.
    /// </summary>
    [GameFact]
    public void EveryMeltedRelic()
    {
        Check(
            314,
            Models.All<RelicModel>(),
            (fight, relic) =>
            {
                fight.GiveRelic(relic);
                fight.Me.Relics[^1].IsWax = true;
                fight.Me.MeltRelicInternal(fight.Me.Relics[^1]);
            }
        );
    }

    [GameFact]
    public void EveryRelicWithADoomedEnemy()
    {
        Check(
            310,
            Models.All<RelicModel>(),
            (fight, relic) =>
            {
                fight.GiveRelic(relic);
                fight.Give(fight.Enemies[0], typeof(DoomPower), 99);
            }
        );
    }

    [GameFact]
    public void EveryOrb()
    {
        Check(7, Models.All<OrbModel>(), (fight, orb) => fight.AddOrb(orb, 1));
    }

    [GameFact]
    public void EveryOrbWhileFocusIsLost()
    {
        Check(
            7,
            Models.All<OrbModel>(),
            (fight, orb) =>
            {
                fight.AddOrb(orb, 1);
                fight.Give(fight.You, typeof(LoopPower), 1);
                fight.Give(fight.You, typeof(HyperbeamFocusDownPower), 3);
            }
        );
    }

    [GameTheory]
    [InlineData("Hand")]
    [InlineData("Draw")]
    [InlineData("Discard")]
    [InlineData("Exhaust")]
    public void EveryCardInAPile(string pile)
    {
        Check(714, Models.All<CardModel>(), (fight, card) => fight.Add(Enum.Parse<PileType>(pile), card));
    }

    private void Check(int minimum, IEnumerable<Type> held, Action<Fight, Type> give)
    {
        Sweep.Check(
            output,
            minimum,
            held,
            type =>
            {
                using Fight fight = new(2, 6);
                fight.Add(PileType.Hand, typeof(StrikeIronclad));
                for (int i = 0; i < 10; i++)
                    fight.Add(PileType.Draw, typeof(DefendIronclad));

                give(fight, type);
                return fight.Play();
            }
        );
    }
}

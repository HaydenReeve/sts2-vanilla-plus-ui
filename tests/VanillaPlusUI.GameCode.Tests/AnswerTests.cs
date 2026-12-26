using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays a few cards of each kind with every relic and power in the game held in turn, because
///     many of them answer a card. Two more of the same card come first in some, for those that count.
/// </summary>
public class AnswerTests
{
    private readonly ITestOutputHelper output;

    /// <summary>
    ///     The cards to play, and how many of each come before it.
    /// </summary>
    public static TheoryData<string, int> Plays => new()
    {
        { nameof(StrikeIronclad), 0 },
        { nameof(StrikeIronclad), 2 },
        { nameof(DefendIronclad), 0 },
        { nameof(DefendIronclad), 2 },
        { nameof(Inflame), 0 },
        { nameof(Inflame), 2 },
        { nameof(Bash), 0 },
        { nameof(Thunderclap), 0 },
        { nameof(SwordBoomerang), 0 },
        { nameof(TrueGrit), 0 },
        { nameof(Bloodletting), 0 },
        { nameof(PommelStrike), 0 },
        { nameof(Zap), 0 },
    };

    public AnswerTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameTheory]
    [MemberData(nameof(Plays))]
    public void EveryRelic(string card, int before)
    {
        Check(288, Models.All<RelicModel>(), (fight, relic) => fight.GiveRelic(relic), card, before);
    }

    [GameTheory]
    [MemberData(nameof(Plays))]
    public void EveryPowerOnYou(string card, int before)
    {
        Check(
            214,
            Models.All<PowerModel>().Except(EffectTests.ForEnemies),
            (fight, power) => fight.Give(fight.You, power, 3),
            card,
            before
        );
    }

    [GameTheory]
    [MemberData(nameof(Plays))]
    public void EveryPowerOnAnEnemy(string card, int before)
    {
        Check(
            217,
            Models.All<PowerModel>().Except(EffectTests.ForPlayers),
            (fight, power) => fight.Give(fight.Enemies[0], power, 3),
            card,
            before
        );
    }

    /// <summary>
    ///     Bash makes an enemy Vulnerable, Vicious draws a card for that, and Corrosive Wave poisons every
    ///     enemy for the draw.
    /// </summary>
    [GameFact]
    public void AnAnswerToAnAnswerIsNotMissed()
    {
        using Fight fight = new(2);
        fight.Give<ViciousPower>(fight.You, 1).Give<CorrosiveWavePower>(fight.You, 2);
        fight.Add(PileType.Draw, typeof(DefendIronclad));

        Assert.Equal("CARD.BASH", fight.TryPlay(fight.Add(PileType.Hand, typeof(Bash)))!.Refused);
    }

    private void Check(int minimum, IEnumerable<Type> held, Action<Fight, Type> give, string card, int before)
    {
        Type played = Models.All<CardModel>().Single(c => c.Name == card);
        Sweep.Check(
            output,
            minimum,
            held,
            type =>
            {
                using Fight fight = new(2, 6);
                fight.AddOrb(typeof(FrostOrb), 3);
                for (int i = 0; i < 10; i++)
                    fight.Add(i < 2 ? PileType.Hand : PileType.Draw, typeof(DefendIronclad));

                give(fight, type);

                for (int i = 0; i < before; i++)
                {
                    CardModel first = fight.Add(PileType.Hand, played);
                    if (!first.CanPlayTargeting(fight.TargetFor(first)))
                        return null;

                    fight.PlayNow(first, fight.TargetFor(first));
                }

                return fight.TryPlay(fight.Add(PileType.Hand, played));
            }
        );
    }
}

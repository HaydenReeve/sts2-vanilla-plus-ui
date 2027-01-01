using System;
using System.Collections.Generic;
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
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Forecast;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Reads your receipt line by line. <see cref="Fight.Play"/> then checks everyone's against the
///     game.
/// </summary>
public class ReceiptTests
{
    private readonly ITestOutputHelper output;

    /// <summary>
    ///     What can hurt you in a round, or save you.
    /// </summary>
    private static Type[] Lethal =>
    [
        typeof(ConstrictPower), typeof(DemisePower), typeof(DisintegrationPower), typeof(DoomPower),
        typeof(VulnerablePower), typeof(PlatingPower), typeof(RegenPower), typeof(BufferPower),
    ];

    public ReceiptTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameFact]
    public void YourReceiptReadsAsTheGameRunsTheRound()
    {
        foreach ((string name, Action<Fight> setUp, string[] lines) in Rounds())
        {
            using Fight fight = new(2);
            setUp(fight);

            Assert.Equal((name, string.Join("\n", lines)), (name, string.Join("\n", Read(fight))));
            Assert.Empty(fight.Play().Differences);
        }
    }

    /// <summary>
    ///     Orichalcum gives its block after every early effect, and the rest act in the order you got
    ///     them. Each order leaves another trail of HP and block, and Doom kills only when it comes last
    ///     of the three that hurt.
    /// </summary>
    [GameFact]
    public void EffectsAtTheEndOfYourTurnReadInTheOrderTheyAct()
    {
        (Type Power, int Amount)[] powers =
        [
            (typeof(PlatingPower), 4), (typeof(RegenPower), 3), (typeof(ConstrictPower), 12),
            (typeof(DemisePower), 2), (typeof(DoomPower), 20),
        ];

        foreach ((Type Power, int Amount)[] order in Orders(powers))
        {
            using Fight fight = new(1, 5);
            Fight.SetHp(fight.You, 20, 80);
            fight.GiveRelic(typeof(Orichalcum));
            foreach ((Type power, int amount) in order)
                fight.Give(fight.You, power, amount);

            Assert.Empty(fight.Play().Differences);
            IEnumerable<Type> late = order.Select(p => p.Power).Except([typeof(PlatingPower), typeof(RegenPower)]);
            Assert.Equal(late.Last() == typeof(DoomPower), fight.You.IsDead);
        }

        static IEnumerable<T[]> Orders<T>(IReadOnlyList<T> all)
        {
            return all.Count == 0
                ? [[]]
                : all.SelectMany((first, i) =>
                    Orders(all.Where((_, j) => j != i).ToList()).Select(rest => (T[])[first, .. rest])
                );
        }
    }

    /// <summary>
    ///     These give or take 1 for each card left in your hand, which the next card you play changes.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(CloakClasp), 3)]
    [InlineData(typeof(ObsidianVice), 3)]
    [InlineData(typeof(Regret), 3)]
    [InlineData(typeof(RippleBasin), 0)]
    public void AReceiptSaysHowManyCardsAnAmountCounts(Type source, int cards)
    {
        using Fight fight = new();
        bool isCard = typeof(CardModel).IsAssignableFrom(source);
        for (int i = isCard ? 1 : 0; i < 3; i++)
            fight.Add(PileType.Hand, typeof(DefendIronclad));

        if (isCard)
            fight.Add(PileType.Hand, source);
        else
            fight.GiveRelic(source);

        ReceiptLine line = fight
            .Forecast()!
            .Receipts.Values.SelectMany(r => r.Lines)
            .Single(l => l.Source == ModelDb.GetId(source).ToString());

        line.Cards.ShouldBe(cards);
        if (cards > 0)
            line.Amount.ShouldBe(cards);
    }

    /// <summary>
    ///     A death shows how much more you need: with that much more HP the real round still kills you,
    ///     and with one more you live.
    /// </summary>
    [GameTheory]
    [InlineData(1, 440)]
    [InlineData(2, 440)]
    public void WhatADeathIsShortOfIsWhatWouldHaveSavedYou(int playerCount, int minimum)
    {
        Sweep.Check(output, minimum, Enumerable.Range(0, 1000), Play);

        Comparison? Play(int seed)
        {
            HpOutcome end;
            string read;

            // The game holds one fight at a time.
            using (Fight fight = SetUp(seed, 0))
            {
                end = fight.Forecast()!.For(CreatureMap.IdOf(fight.You)).Likeliest;
                read = string.Join("; ", Read(fight));
            }

            if (!end.Dies || !end.Certain)
                return null;

            return new Comparison(
                null,
                new[] { 0, 1 }
                    .Where(more => Survives(seed, end.Overkill + more) != (more == 1))
                    .Select(more => $"with {end.Overkill} + {more} more HP, you {(more == 1 ? "die" : "live")}: {read}")
                    .ToList()
            );
        }

        bool Survives(int seed, int more)
        {
            using Fight fight = SetUp(seed, more);
            fight.EndTurn();
            return fight.You.IsAlive;
        }

        Fight SetUp(int seed, int more)
        {
            Random random = new(seed);
            Fight fight = new(2, random.Next(1, 15), playerCount);
            Fight.SetHp(fight.You, random.Next(1, 30) + more, 500);
            fight.You.GainBlockInternal(random.Next(0, 10));
            fight.Attack(fight.Enemies[0], random.Next(1, 8), random.Next(2, 5));

            foreach (Type power in Lethal.Where(_ => random.Next(0, 4) == 0))
                fight.Give(fight.You, power, random.Next(1, 9));

            foreach (Type card in new[] { typeof(Burn), typeof(Decay) }.Where(_ => random.Next(0, 4) == 0))
                fight.Add(PileType.Hand, card);

            foreach (Type relic in new[] { typeof(BeatingRemnant), typeof(TungstenRod), typeof(Orichalcum) }.Where(_ =>
                         random.Next(0, 5) == 0
                     ))
                fight.GiveRelic(relic);

            return random.Next(0, 4) == 0 ? fight.SummonOsty(random.Next(2, 9)) : fight;
        }
    }

    /// <summary>
    ///     A known gap. Your Thorns would kill the attacker before its second hit, had you stood. The
    ///     forecast counts both hits, and asks for more than you need.
    /// </summary>
    [GameFact]
    public void WhatYouWouldHaveHitBackWithIsNotCounted()
    {
        using Fight fight = new(1, 0);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(fight.You, 5, 80);
        Fight.SetHp(enemy, 5, 40);
        fight.Give<ThornsPower>(fight.You, 3).Attack(enemy, 10, 3);

        Assert.Equal(["Hit ATTACK 10 x3 = 0/0, 25 past the death"], Read(fight));
    }

    private static IEnumerable<string> Read(Fight fight)
    {
        return fight.Forecast()!.Receipts[CreatureMap.IdOf(fight.You)].Lines.Select(RealRound.Text);
    }

    private static IEnumerable<(string Name, Action<Fight> SetUp, string[] Lines)> Rounds()
    {
        yield return ("everything at the end of your turn", f =>
            {
                Fight.SetHp(f.You, 20, 80);
                f.GiveRelic(typeof(Orichalcum)).Give<PlatingPower>(f.You, 4).Give<RegenPower>(f.You, 3);
                f.Give<ConstrictPower>(f.You, 12).Give<DemisePower>(f.You, 2).Give<DoomPower>(f.You, 20);
            },
            [
                "BlockGained POWER.PLATING_POWER 4 = 20/4", "Healed POWER.REGEN_POWER 3 = 23/4",
                "BlockGained RELIC.ORICHALCUM 6 = 23/10", "Hit POWER.CONSTRICT_POWER 12 = 21/0",
                "Hit POWER.DEMISE_POWER 2 = 19/0", "Killed POWER.DOOM_POWER 0 = 0/0, 1 past the death",
                "Hit ATTACK 10 = 0/0", "Hit ATTACK 10 = 0/0",
            ]);
        yield return ("Plating, Vulnerable, and Poison that comes after the forecast's end", f =>
            {
                f.You.GainBlockInternal(14);
                f.Give<PlatingPower>(f.You, 4).Give<VulnerablePower>(f.You, 2).Give<PoisonPower>(f.You, 3);
                f.Attack(f.Enemies[0], 8, 2);
            },
            [
                "BlockGained POWER.PLATING_POWER 4 = 80/18", "Hit ATTACK 8 +4 POWER.VULNERABLE_POWER x2 = 74/0",
                "Hit ATTACK 10 +5 POWER.VULNERABLE_POWER = 59/0",
            ]);
        yield return ("three modifiers on one hit",
            f => f
                .Give<VulnerablePower>(f.You, 2)
                .Give<StrengthPower>(f.Enemies[0], 3)
                .Give<WeakPower>(f.Enemies[0], 1),
            [
                "Hit ATTACK 10 +3 POWER.STRENGTH_POWER +6 POWER.VULNERABLE_POWER -5 POWER.WEAK_POWER = 66/0",
                "Hit ATTACK 10 +5 POWER.VULNERABLE_POWER = 51/0",
            ]);
        yield return ("an enemy that Poison kills", f =>
        {
            Fight.SetHp(f.Enemies[0], 6, 40);
            f.Give<PoisonPower>(f.Enemies[0], 6);
        }, ["Hit ATTACK 10 = 70/0"]);
        yield return ("left-over block and Poison", f =>
            {
                f.You.GainBlockInternal(40);
                f.Give<PoisonPower>(f.You, 3).Attack(f.Enemies[0], 12, 2);
            },
            ["Hit ATTACK 12 x2 = 80/16", "Hit ATTACK 10 = 80/6"]);
        yield return ("orbs, a card, and three attacks", f =>
            {
                Fight.SetHp(f.You, 46, 80);
                f.You.GainBlockInternal(12);
                f.AddOrb(typeof(FrostOrb), 2).AddOrb(typeof(FrostOrb), 2).Add(PileType.Hand, typeof(Burn));
                f.Give<PlatingPower>(f.You, 4).Give<PoisonPower>(f.You, 3);
                f.Give<StrengthPower>(f.Enemies[0], 4).Give<WeakPower>(f.Enemies[0], 1).Attack(f.Enemies[1], 5, 4);
            },
            [
                "BlockGained POWER.PLATING_POWER 4 = 46/16", "BlockGained ORB.FROST_ORB 2 x2 = 46/20",
                "Hit CARD.BURN 2 = 46/18", "Hit ATTACK 10 +4 POWER.STRENGTH_POWER -4 POWER.WEAK_POWER = 46/8",
                "Hit ATTACK 5 x4 = 34/0",
            ]);
        yield return ("Buffer and Tungsten Rod",
            f => f.GiveRelic(typeof(TungstenRod)).Give<BufferPower>(f.You, 1).Attack(f.Enemies[0], 10, 3),
            [
                "Hit ATTACK 10 x3 (-3 RELIC.TUNGSTEN_ROD) (-9 POWER.BUFFER_POWER) = 62/0",
                "Hit ATTACK 10 (-1 RELIC.TUNGSTEN_ROD) = 53/0",
            ]);
        yield return ("Intangible", f => f.Give<IntangiblePower>(f.You, 1).Attack(f.Enemies[0], 10, 3),
            ["Hit ATTACK 10 -9 POWER.INTANGIBLE_POWER x3 = 77/0", "Hit ATTACK 10 -9 POWER.INTANGIBLE_POWER = 76/0"]);
        yield return ("Shadowmeld", f => f.Give<PlatingPower>(f.You, 4).Give<ShadowmeldPower>(f.You, 1),
        [
            "BlockGained POWER.PLATING_POWER 4 +4 POWER.SHADOWMELD_POWER = 80/8", "Hit ATTACK 10 = 78/0",
            "Hit ATTACK 10 = 68/0",
        ]);
        yield return ("Osty behind your block", f =>
        {
            f.You.GainBlockInternal(5);
            f.SummonOsty(7).Attack(f.Enemies[0], 12, 3);
        }, ["Hit ATTACK 12 x3 = 56/0", "Hit ATTACK 10 = 46/0"]);
        yield return ("Osty with Buffer", f =>
        {
            f.You.GainBlockInternal(5);
            f.SummonOsty(7).Give<BufferPower>(f.Me.Osty!, 1);
        }, ["Hit ATTACK 10 (-5 POWER.BUFFER_POWER) = 80/0", "Hit ATTACK 10 = 77/0"]);
        yield return ("Regen at the cap", f =>
        {
            Fight.SetHp(f.You, 78, 80);
            f.Give<RegenPower>(f.You, 5);
        }, ["Healed POWER.REGEN_POWER 5 = 80/0", "Hit ATTACK 10 = 70/0", "Hit ATTACK 10 = 60/0"]);
        yield return ("a death partway through an attack", f =>
            {
                Fight.SetHp(f.You, 10, 80);
                f.You.GainBlockInternal(4);
                f.Give<VulnerablePower>(f.You, 2).Give<PoisonPower>(f.You, 3).Attack(f.Enemies[0], 8, 3);
            },
            [
                "Hit ATTACK 8 +4 POWER.VULNERABLE_POWER x3 = 0/0, 22 past the death",
                "Hit ATTACK 10 +5 POWER.VULNERABLE_POWER = 0/0, 15 past the death",
            ]);
        yield return ("Strength below zero and Leadership",
            f => f.Give<StrengthPower>(f.Enemies[0], -14).Give<LeadershipPower>(f.Enemies[1], 5),
            ["Hit ATTACK 10 -10 POWER.STRENGTH_POWER +1 POWER.LEADERSHIP_POWER = 79/0", "Hit ATTACK 10 = 69/0"]);
    }
}

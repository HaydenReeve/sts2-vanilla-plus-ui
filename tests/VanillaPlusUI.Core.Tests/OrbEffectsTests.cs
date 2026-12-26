using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeOrbStages;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Channels, evokes, and triggers orbs as your next turn starts, with the expected numbers worked out
///     by hand from the game's rules.
/// </summary>
public class OrbEffectsTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);

    [Fact]
    public void ANewOrbTakesTheFirstEmptySlot()
    {
        Orb frost = Held("Frost", OrbKind.Block, 2, 5);

        CreatureState end = End(Row(2, frost), new ChannelOrb(you, Held("Dark", OrbKind.HitWeakest, 6, 6)))[you];

        Names(end).ShouldBe(["Frost", "Dark"]);
        end.Block.ShouldBe(0);
        end.PowerAmount(CHANNELLED).ShouldBe(1);
    }

    [Fact]
    public void AFullRowEvokesItsFirstOrb()
    {
        Orb frost = Held("Frost", OrbKind.Block, 2, 5);
        Orb dark = Held("Dark", OrbKind.HitWeakest, 6, 6);

        CreatureState end = End(Row(2, frost, dark), new ChannelOrb(you, Held("Glass", OrbKind.HitAll, 4, 0)))[you];

        Names(end).ShouldBe(["Dark", "Glass"]);
        end.Block.ShouldBe(5);
        end.PowerAmount(EVOKED).ShouldBe(1);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void APlayerWithoutSlotsGetsOneOnlyWhereTheGameAddsIt(bool opens, int held)
    {
        CreatureState end = End(new OrbRow([], 0, opens), new ChannelOrb(you, Held("Frost", OrbKind.Block, 2, 5)))[you];

        end.Orbs!.Slots.ShouldBe(held);
        end.Orbs.Orbs.Length.ShouldBe(held);
    }

    [Fact]
    public void DarkHitsTheEnemyWithTheLeastHpForAllItHasGathered()
    {
        Orb dark = Held("Dark", OrbKind.HitWeakest, 6, 6);

        Ledger end = End(
            Row(1, dark),
            new TriggerOrb(you, dark.Model, null, false),
            new TriggerOrb(you, dark.Model, null, true),
            new EvokeOrb(you, false, true)
        );

        end[enemyA].Hp.ShouldBe(30);
        end[enemyB].Hp.ShouldBe(2);
    }

    /// <summary>
    ///     Glass deals 4, and is then down to 3, so two evokes deal 6 each. It stays for the first.
    /// </summary>
    [Fact]
    public void GlassHitsTwiceAsHardWhenItIsEvoked()
    {
        Orb glass = Held("Glass", OrbKind.HitAll, 4, 0);

        Ledger end = End(
            Row(1, glass),
            new TriggerOrb(you, glass.Model, null, false),
            new EvokeOrb(you, false, false),
            new EvokeOrb(you, false, true),
            new EvokeOrb(you, false, true)
        );

        (end[enemyA].Hp, end[enemyB].Hp).ShouldBe((14, 4));
        end[enemyA].PowerAmount(EVOKED).ShouldBe(2);
    }

    [Fact]
    public void AnEvokeCanTakeTheLastOrb()
    {
        Orb frost = Held("Frost", OrbKind.Block, 2, 5);
        Orb plasma = Held("Plasma", OrbKind.None, 0, 0);

        CreatureState end = End(Row(2, plasma, frost), new EvokeOrb(you, true, true))[you];

        Names(end).ShouldBe(["Plasma"]);
        end.Block.ShouldBe(5);
    }

    /// <summary>
    ///     Lightning picks its target at random, and what answers it reaches the same one.
    /// </summary>
    [Fact]
    public void WhatAnswersLightningKnowsWhomItHit()
    {
        Orb bolt = Held("Lightning", OrbKind.HitRandom, 3, 8);

        ForecastResult result = Run(Row(1, bolt), new EvokeOrb(you, false, true));

        result
            .Outcomes.Select(o => (o.Probability, o.Ledger[enemyA].Hp, o.Ledger[enemyA].PowerAmount(EVOKED)))
            .ShouldBe([(0.5, 22, 1), (0.5, 30, 0)], true);
    }

    [Fact]
    public void AnOrbCanBeAimed()
    {
        Orb bolt = Held("Lightning", OrbKind.HitRandom, 3, 8);

        Ledger end = End(Row(1, bolt), new TriggerOrb(you, bolt.Model, enemyB, false));

        (end[enemyA].Hp, end[enemyB].Hp).ShouldBe((30, 17));
    }

    [Theory]
    [InlineData(-1, 1, 1)]
    [InlineData(-5, 0, 0)]
    [InlineData(3, 5, 2)]
    [InlineData(20, 10, 2)]
    public void SlotsTakeTheLastOrbsWithThem(int amount, int slots, int held)
    {
        Orb frost = Held("Frost", OrbKind.Block, 2, 5);
        Orb plasma = Held("Plasma", OrbKind.None, 0, 0);

        OrbRow end = End(Row(2, frost, plasma), new ChangeOrbSlots(you, amount))[you].Orbs!;

        (end.Slots, end.Orbs.Length).ShouldBe((slots, held));
        end.Orbs.ShouldAllBe(o => o == frost || o == plasma);
        end.Orbs.FirstOrDefault().ShouldBe(held > 0 ? frost : null);
    }

    /// <summary>
    ///     The forecast says what it leaves out: an orb nobody can read, and whether it comes or
    ///     goes.
    /// </summary>
    [Fact]
    public void AStrangeOrbLeavesAMark()
    {
        Orb strange = Held("Odd", OrbKind.Unknown, 0, 0);

        Run(Row(1, strange), new EvokeOrb(you, false, true)).For(you).NotPreviewed.ShouldBe(["Odd"]);
        Run(Row(1), new ChannelOrb(you, STRANGE)).For(enemyA).NotPreviewed.ShouldBe([STRANGE]);
    }

    /// <summary>
    ///     The evoke wins the fight, so the new orb never comes.
    /// </summary>
    [Fact]
    public void NothingIsChannelledOnceTheFightIsWon()
    {
        Orb glass = Held("Glass", OrbKind.HitAll, 20, 0);

        Names(End(Row(1, glass), new ChannelOrb(you, glass))[you]).ShouldBeEmpty();
    }

    private static Orb Held(string name, OrbKind kind, int passive, int evoke)
    {
        return new Orb(name, kind, passive, evoke, new FakeOrb());
    }

    private static OrbRow Row(int slots, params Orb[] orbs)
    {
        return new OrbRow([.. orbs], slots);
    }

    private static IEnumerable<string> Names(CreatureState state)
    {
        return state.Orbs!.Orbs.Select(o => o.Source);
    }

    private static Ledger End(OrbRow row, params OrbCommand[] commands)
    {
        return Run(row, commands).Outcomes.Single().Ledger;
    }

    private static ForecastResult Run(OrbRow row, params OrbCommand[] commands)
    {
        OrbEffects orbs = new(new FakeOrbStages(), new TurnEffects(new Stages()), "Hibernate");
        StepReader reader = new(RoundStep.PlayerSetUp, you, _ => commands.Select(c => orbs.Do(c, RoundStep.PlayerSetUp)));
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 50, 50) { Orbs = row }, new CreatureState(enemyA, Side.Enemy, 30, 30),
                new CreatureState(enemyB, Side.Enemy, 20, 20),
            ]
        );
        return FakeRound.Run(start, [reader]);
    }

    private sealed class Stages : ITurnStages
    {
        public decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger)
        {
            return amount;
        }

        public bool CanBeHit(CreatureId target, Ledger ledger)
        {
            return true;
        }

        public bool FightContinues(Ledger ledger)
        {
            return ledger.Alive(Side.Enemy).Any();
        }
    }
}

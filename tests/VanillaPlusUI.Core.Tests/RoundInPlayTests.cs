using System;
using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What is still to come of a forecast while its round is played.
/// </summary>
public class RoundInPlayTests
{
    private const string PLATING = "Plating";
    private const string POISON = "Poison";

    private static readonly CreatureId you = new(1);
    private static readonly CreatureId friend = new(2);
    private static readonly CreatureId first = new(10);
    private static readonly CreatureId second = new(11);

    private static readonly FakeGame game = new();

    /// <summary>
    ///     You have 30 HP and 3 block. The first enemy only gives a debuff, and the second one is Weak and
    ///     hits twice for 3, which Weak makes 2.
    /// </summary>
    [Fact]
    public void EachHitTakesItsPartOfTheLine()
    {
        RoundInPlay round = Start(
            [Attack(second, 3, 2)],
            Player(you, 30, 3),
            Enemy(first),
            Enemy(second, FakeGame.WEAK)
        );
        Line(round).ShouldBe("3 ATTACK 3x2 Weak -1x2 = -1");

        // The turn ends and the first enemy acts, and neither touches your HP or block.
        round.Reach(ReceiptMoment.EnemyActions).ShouldBeFalse();
        round.FinishMove(first).ShouldBeFalse();
        Line(round).ShouldBe("3 ATTACK 3x2 Weak -1x2 = -1");

        round.Follow(you, 30, 1).ShouldBeTrue();
        Line(round).ShouldBe("1 ATTACK 3 Weak -1 = -1");

        // The game takes the block of a hit first.
        round.Follow(you, 30, 0);
        Line(round).ShouldBe("1 ATTACK 3 Weak -1 = -1");
        round.Follow(you, 29, 0).ShouldBeTrue();
        round.Left.For(you).Likeliest.Loss.ShouldBe(0);
        round.FinishMove(second).ShouldBeFalse();
    }

    [Fact]
    public void BlockThatHasComeIsInTheShieldAndNotOnTheLine()
    {
        StepReader plating = new(RoundStep.PlayerTurnEndEarly, you, _ => [new GainBlock(you, 4, Source: PLATING)]);
        RoundInPlay round = Start([plating, Attack(first, 10)], Player(you, 30, 2), Enemy(first));
        Line(round).ShouldBe("2 Plating 4 ATTACK 10 = -4");

        round.Follow(you, 30, 6);

        Line(round).ShouldBe("6 ATTACK 10 = -4");
        round.Left.For(you).Likeliest.BlockArriving.ShouldBe(0);
    }

    /// <summary>
    ///     A hit that costs no HP is still to come until it lands, and nothing is left after it.
    /// </summary>
    [Fact]
    public void AHitThatBlockStopsStaysUntilItLands()
    {
        StepReader plating = new(RoundStep.PlayerTurnEndEarly, you, _ => [new GainBlock(you, 4, Source: PLATING)]);
        RoundInPlay round = Start([plating, Attack(first, 5)], Player(you, 30, 2), Enemy(first));

        round.Follow(you, 30, 6).ShouldBeTrue();
        Line(round).ShouldBe("6 ATTACK 5 = -0");

        round.Follow(you, 30, 1).ShouldBeTrue();
        round.Left.For(you).Likeliest.Loss.ShouldBe(0);
    }

    /// <summary>
    ///     The game clears your block before Poison hits, and that leaves the Poison to come.
    /// </summary>
    [Fact]
    public void PoisonStaysOnceTheBlockBeforeItIsCleared()
    {
        StepReader poison = new(
            RoundStep.PlayerTurnStart,
            you,
            _ => [new Hit(new DamageRequest(you, 4, Flags: DamageFlags.Unblockable, Source: POISON))]
        );
        RoundInPlay round = Start([Attack(first, 5), poison], Player(you, 30, 7), Enemy(first));
        round.Follow(you, 30, 2);
        Line(round).ShouldBe("2 Poison 4 = -4");

        round.Follow(you, 30, 0);
        Line(round).ShouldBe("0 Poison 4 = -4");

        round.Follow(you, 26, 0);
        Line(round).ShouldBe("0 = -0");
    }

    [Theory]
    // More damage than the forecast said, then less, and block from nowhere.
    [InlineData(23, 0)]
    [InlineData(27, 0)]
    [InlineData(30, 5)]
    public void ARoundThatGoesAnotherWayLeavesNothing(int hp, int block)
    {
        RoundInPlay round = Start([Attack(first, 5), Attack(second, 5)], Player(you, 30), Enemy(first), Enemy(second));

        round.Follow(you, hp, block).ShouldBeTrue();

        round.Left.Creatures.ShouldNotContainKey(you);
        round.Left.Receipts.ShouldNotContainKey(you);
    }

    [Fact]
    public void AnAttackThatNeverCameLeavesNothing()
    {
        RoundInPlay round = Start([Attack(first, 5), Attack(second, 5)], Player(you, 30), Enemy(first), Enemy(second));

        round.FinishMove(first).ShouldBeTrue();

        round.Left.Creatures.ShouldNotContainKey(you);
    }

    [Fact]
    public void AnAttackerThatDiesFirstLeavesNothing()
    {
        RoundInPlay round = Start([Attack(first, 5)], Player(you, 30), Enemy(first));

        round.Follow(first, 0, 0).ShouldBeTrue();

        round.Left.Creatures.ShouldNotContainKey(you);
    }

    /// <summary>
    ///     Something you have kills the enemy as it hits you, and its hit goes on to the next player.
    /// </summary>
    [Fact]
    public void AnAttackerThatDiesInItsMoveStillLandsTheHit()
    {
        RoundInPlay round = Start([Attack(first, 5)], Player(you, 30), Player(friend, 30), Enemy(first));

        round.Follow(you, 25, 0);
        round.Follow(first, 0, 0, true);

        Line(round, friend).ShouldBe("0 ATTACK 5 = -5");
        round.Follow(friend, 25, 0).ShouldBeTrue();
        round.FinishMove(first).ShouldBeFalse();
    }

    [Fact]
    public void WhatShouldHaveHappenedByNowLeavesNothing()
    {
        RoundInPlay round = Start([Poison(first, 3)], Player(you, 30), Enemy(first));
        round.Reach(ReceiptMoment.EnemyTurnStart).ShouldBeFalse();

        round.Reach(ReceiptMoment.EnemyActions).ShouldBeTrue();

        round.Left.Creatures.ShouldNotContainKey(first);
    }

    /// <summary>
    ///     An orb kills one of two enemies at random, and each would have attacked.
    /// </summary>
    [Fact]
    public void ChanceSettlesAsTheGameDecidesIt()
    {
        StepReader orb = new(RoundStep.PlayerTurnEndActions, you, _ => [Lightning(40)]);
        RoundInPlay round = Start(
            [orb, Attack(first, 5), Attack(second, 7)],
            Player(you, 30),
            Enemy(first),
            Enemy(second)
        );
        Line(round).ShouldBe("0 ATTACK 7? = -7");
        round.Left.For(first).DeathBeforeActingChance.ShouldBe(0.5);

        round.Follow(second, 0, 0);

        Line(round).ShouldBe("0 ATTACK 5 = -5");
        round.Left.For(you).Likeliest.Certain.ShouldBeTrue();
        round.Reach(ReceiptMoment.EnemyTurnStart).ShouldBeTrue();
        round.Left.For(first).Likeliest.Loss.ShouldBe(0);
    }

    /// <summary>
    ///     Plating has given its block. A heal of 8 is still to come, and then damage of no more than
    ///     that.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    public void AHealStaysUntilItComes(int damage)
    {
        StepReader plating = new(RoundStep.PlayerTurnEndVeryEarly, you, _ => [new GainBlock(you, 4, Source: PLATING)]);
        StepReader regen = new(RoundStep.PlayerTurnEndEarly, you, _ => [new Heal(you, 8, "Regen")]);
        StepReader curse = new(
            RoundStep.PlayerTurnEnd,
            you,
            _ => [new Hit(new DamageRequest(you, damage, Flags: DamageFlags.Unblockable, Source: "Curse"))]
        );
        RoundInPlay round = Start([plating, regen, curse], Player(you, 30), Enemy(first));

        round.Follow(you, 30, 4);
        round.Left.For(you).Likeliest.Loss.ShouldBe(damage - 8);

        round.Follow(you, 38, 4);
        round.Left.For(you).Likeliest.Loss.ShouldBe(damage);
        round.Follow(you, 38 - damage, 4);
        round.Left.For(you).Likeliest.Loss.ShouldBe(0);
    }

    [Fact]
    public void EveryPlayerFollowsTheirOwnRound()
    {
        RoundInPlay round = Start([Attack(first, 5, 2)], Player(you, 30), Player(friend, 20, 5), Enemy(first));

        round.Follow(you, 20, 0);

        round.Left.Creatures.ShouldNotContainKey(you);
        Line(round, friend).ShouldBe("5 ATTACK 5x2 = -5");
        round.Follow(friend, 20, 0);
        Line(round, friend).ShouldBe("0 ATTACK 5 = -5");
    }

    /// <summary>
    ///     A death shows how much more HP you needed, for as long as you live.
    /// </summary>
    [Fact]
    public void ADeathKeepsWhatIsStillMissing()
    {
        RoundInPlay round = Start([Attack(first, 8, 2)], Player(you, 10), Enemy(first));
        Line(round).ShouldBe("0 ATTACK 8x2 = -16");

        round.Follow(you, 2, 0);

        Line(round).ShouldBe("0 ATTACK 8 = -8");
        round.Follow(you, 0, 0);
        round.Left.Creatures.ShouldNotContainKey(you);
    }

    /// <summary>
    ///     The loss of the whole round would stay beside HP that the round has taken already.
    /// </summary>
    [Fact]
    public void ACreatureWithoutAReceiptHasNoNumberLeft()
    {
        Ledger start = new([Player(you, 30), Player(friend, 30), Enemy(first)]);
        ReceiptRecorder recorder = new([friend, first], game, game);
        ForecastRun run
            = new ForecastRunner(new DamageResolver(recorder), [Attack(first, 5)], []).Start(
                start,
                Steps,
                recorder: recorder
            );
        run.Advance(TimeSpan.MaxValue);
        run.Result!.For(you).Likeliest.Loss.ShouldBe(5);

        RoundInPlay round = new(run.Result);

        round.Left.Creatures.Keys.ShouldBe([friend, first], true);
        round.Follow(you, 25, 0).ShouldBeFalse();
    }

    [Fact]
    public void NoChangeAllocatesNothing()
    {
        RoundInPlay round = Start([Attack(first, 5)], Player(you, 30), Enemy(first));
        ForecastResult before = round.Left;
        round.Follow(you, 30, 0);
        long bytes = GC.GetAllocatedBytesForCurrentThread();

        round.Follow(you, 30, 0).ShouldBeFalse();
        round.Follow(new CreatureId(99), 1, 0).ShouldBeFalse();

        (GC.GetAllocatedBytesForCurrentThread() - bytes).ShouldBe(0);
        round.Left.ShouldBeSameAs(before);
    }

    private static RoundInPlay Start(IReadOnlyList<IEffectReader> readers, params CreatureState[] creatures)
    {
        Ledger start = new(creatures);
        ReceiptRecorder recorder = new(creatures.Select(c => c.Id).ToList(), game, game);
        ForecastRun run = new ForecastRunner(new DamageResolver(recorder), readers, []).Start(
            start,
            Steps,
            recorder: recorder
        );
        run.Advance(TimeSpan.MaxValue);
        return new RoundInPlay(run.Result!);
    }

    /// <summary>
    ///     Writes the block, everything still to come, and the loss.
    /// </summary>
    private static string Line(RoundInPlay round, CreatureId? of = null)
    {
        Receipt receipt = round.Left.Receipts[of ?? you];
        int loss = receipt.Lines.Sum(l => l.Overkill - l.HpChange);
        round.Left.For(of ?? you).Outcomes.Max(o => o.Loss).ShouldBe(loss);
        return string.Join(" ", [$"{receipt.Block}", .. receipt.Lines.Select(Text), $"= -{loss}"]);
    }

    private static string Text(ReceiptLine line)
    {
        string times = line.Times > 1 ? $"x{line.Times}" : "";
        string modifiers = string.Concat(line.Modifiers.Select(m => $" {m.Source} {m.Share}{times}"));
        return $"{line.Source} {line.Amount}{times}{(line.Certain ? "" : "?")}{modifiers}";
    }

    private static CreatureState Player(CreatureId id, int hp, int block = 0)
    {
        return new CreatureState(id, Side.Player, hp, 80, block);
    }

    private static CreatureState Enemy(CreatureId id, string? power = null)
    {
        CreatureState enemy = new(id, Side.Enemy, 40, 40);
        return power is null ? enemy : enemy.WithPowerDelta(power, 1);
    }
}

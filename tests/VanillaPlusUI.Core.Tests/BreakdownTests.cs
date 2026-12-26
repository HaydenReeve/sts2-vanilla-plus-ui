using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

public class BreakdownTests
{
    private const string BURN = "Burn";
    private const string DOOM = "Doom";

    private static readonly CreatureId you = new(1);
    private static readonly CreatureId pet = new(3);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);
    private static readonly CreatureId enemyC = new(12);

    [Fact]
    public void EachSourceShowsTheHpItCostsAfterBlock()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 40, 70, 5), new CreatureState(enemyA, Side.Enemy, 30, 30),
                new CreatureState(enemyB, Side.Enemy, 30, 30),
            ]
        );
        StepReader burn = new(RoundStep.PlayerTurnEndActions, you, _ => [Strike(you, 2, BURN)]);
        StepReader poison = new(RoundStep.PlayerTurnStart, you, _ => [Strike(you, 4, POISON)]);

        CreatureForecast yours = Run(start, [poison, Attack(enemyA, 9), burn, Attack(enemyB, 1)]).For(you);

        // The Burn takes 2 of the 5 block, so 3 block meets the first attack.
        Assert.Equal([new HpLoss(HpLoss.ATTACK, 7), new HpLoss(POISON, 4)], yours.Likeliest.HpLosses);
        Assert.Equal(40 - yours.Likeliest.Hp, yours.Likeliest.HpLosses.Sum(l => l.Amount));
    }

    [Fact]
    public void SourcesKeepTheOrderTheyFirstHitIn()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 40, 70)]);
        StepReader effects = new(
            RoundStep.PlayerTurnEnd,
            you,
            _ => [Strike(you, 1, BURN), Strike(you, 2, null), Strike(you, 3, "MYMOD.CURSE"), Strike(you, 4, BURN)]
        );

        Assert.Equal(
            [new HpLoss(BURN, 5), new HpLoss(null, 2), new HpLoss("MYMOD.CURSE", 3)],
            Run(start, [effects]).For(you).Likeliest.HpLosses
        );
    }

    [Fact]
    public void AKillCostsTheHpThatWasLeft()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        StepReader doom = new(RoundStep.EnemyTurnEnd, enemyA, _ => [new Kill(enemyA, DOOM)]);

        Assert.Equal(
            [new HpLoss(POISON, 6), new HpLoss(DOOM, 14)],
            Run(start, [Poison(enemyA, 6), doom]).For(enemyA).Likeliest.HpLosses
        );
        Assert.Equal(0, Run(start, [Poison(enemyA, 6), doom]).For(enemyA).Likeliest.Overkill);
    }

    [Theory]
    [InlineData(18, 6)]
    [InlineData(12, 0)]
    [InlineData(5, 0)]
    public void DamagePastZeroHpIsSeparateFromTheHpLost(int damage, int overkill)
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 9, 80, 3), new CreatureState(enemyA, Side.Enemy, 44, 44)]
        );

        CreatureForecast yours = Run(start, [Attack(enemyA, damage)]).For(you);

        int lost = Math.Min(9, damage - 3);
        Assert.Equal(9 - lost, yours.Likeliest.Hp);
        Assert.Equal([new HpLoss(HpLoss.ATTACK, lost)], yours.Likeliest.HpLosses);
        Assert.Equal(overkill, yours.Likeliest.Overkill);
    }

    [Fact]
    public void HitsAfterTheOneThatKillsAddToTheOverkillOnly()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 9, 80, 3),
                new CreatureState(pet, Side.Player, 7, 7, OwnerId: you).WithPowerDelta(FakeStages.GUARD, 1),
                new CreatureState(enemyA, Side.Enemy, 44, 44), new CreatureState(enemyB, Side.Enemy, 44, 44),
            ]
        );
        StepReader burn = new(RoundStep.PlayerTurnEnd, you, _ => [new Kill(pet), Strike(you, 5, BURN)]);

        ForecastResult result = Run(start, [burn, Attack(enemyA, 6, 3), Attack(enemyB, 4)]);

        // Burn leaves 7 HP, and 22 damage follows.
        Assert.Equal(0, result.For(you).Likeliest.Hp);
        Assert.Equal([new HpLoss(BURN, 2), new HpLoss(HpLoss.ATTACK, 7)], result.For(you).Likeliest.HpLosses);
        Assert.Equal(15, result.For(you).Likeliest.Overkill);
        Assert.Single(result.Outcomes);
    }

    /// <summary>
    ///     The first hit goes 11 past zero, you come back with 20 HP, and the second goes 1 past.
    /// </summary>
    [Fact]
    public void OnlyTheHitsAfterARevivalCountAsOverkill()
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 10, 80), new CreatureState(enemyA, Side.Enemy, 44, 44)]
        );
        LambdaReactor revival = new((change, ledger) => change is Died && ledger[you].PowerAmount("Spent") == 0
            ? [new Heal(you, 20, "Tail", true), new ChangePower(you, "Spent", 1)]
            : []
        );

        HpOutcome yours = Run(start, [Attack(enemyA, 21, 2)], [revival]).For(you).Likeliest;

        Assert.Equal(1, yours.Overkill);
        Assert.Equal([new HpLoss(HpLoss.ATTACK, 30), new HpLoss("Tail", -20)], yours.HpLosses);
    }

    /// <summary>
    ///     The attack goes 2 past zero HP. The dead do nothing, and Poison would have taken 3 more had you
    ///     stood. What would have hit the enemy still doesn't.
    /// </summary>
    [Fact]
    public void WhatWouldStillHaveComeCountsAsOverkill()
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 10, 80, 5), new CreatureState(enemyA, Side.Enemy, 44, 44)]
        );
        StepReader poison = new(
            RoundStep.PlayerTurnStart,
            you,
            ledger => ledger[you].IsAlive ? [Strike(you, 3, POISON), Strike(enemyA, 9, BURN)] : []
        );

        ForecastResult result = Run(start, [Attack(enemyA, 17), poison]);

        Assert.Equal((5, 2), (result.For(you).Likeliest.Overkill, result.For(you).Likeliest.AttackOverkill));
        Assert.Equal(15, result.For(you).Likeliest.Loss);
        Assert.Equal(44, result.For(enemyA).Likeliest.Hp);
    }

    /// <summary>
    ///     Doom of 12 kills you on 10 HP, so you need 3 more. The attack of 5 would leave you above zero.
    ///     One of 15 leaves you 5 short, so you need 6 more.
    /// </summary>
    [Theory]
    [InlineData(5, 2)]
    [InlineData(15, 5)]
    public void DoomAsksForMoreHpThanItCounts(int attack, int overkill)
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 10, 80), new CreatureState(enemyA, Side.Enemy, 44, 44)]
        );
        StepReader doom = new(RoundStep.PlayerAfterTurnEnd, you, _ => [new Kill(you, DOOM, Above: 12)]);

        Assert.Equal(overkill, Run(start, [doom, Attack(enemyA, attack)]).For(you).Likeliest.Overkill);
    }

    [Fact]
    public void AHitOnADeadOwnerLeavesItsSummonAlone()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 1, 80, 4),
                new CreatureState(pet, Side.Player, 7, 7, OwnerId: you).WithPowerDelta(FakeStages.GUARD, 1),
                new CreatureState(enemyA, Side.Enemy, 44, 44),
            ]
        );
        StepReader doom = new(RoundStep.PlayerAfterTurnEnd, you, _ => [new Kill(you, DOOM)]);

        ForecastResult result = Run(start, [doom, Attack(enemyA, 10, 2)]);

        // Block takes 4 of the 20. The summon takes 6 of the first hit and 7 of the second, and 1 HP goes first.
        Assert.Equal(7, result.For(pet).Likeliest.Hp);
        Assert.Equal([new HpLoss(DOOM, 1)], result.For(you).Likeliest.HpLosses);
        Assert.Equal(2, result.For(you).Likeliest.Overkill);
    }

    [Fact]
    public void DamageASummonPassesOnCountsAgainstItsOwnerOnly()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 9, 70),
                new CreatureState(pet, Side.Player, 7, 7, OwnerId: you).WithPowerDelta(FakeStages.GUARD, 1),
                new CreatureState(enemyA, Side.Enemy, 30, 30),
            ]
        );

        ForecastResult result = Run(start, [Attack(enemyA, 20)]);

        Assert.Equal(0, result.For(pet).Likeliest.Overkill);
        Assert.Equal(4, result.For(you).Likeliest.Overkill);
    }

    [Fact]
    public void OverkillDoesNotSplitABreakdown()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 5, 20)]);

        // Burn kills three times in five, and Poison twice, always with the same overkill.
        RandomChoice choice = Chances(5, c => [c < 3 ? Strike(enemyA, 6 + c, BURN) : Strike(enemyA, 9, POISON)]);
        StepReader effect = new(RoundStep.PlayerTurnEnd, enemyA, _ => [choice]);

        Assert.Equal([new HpLoss(BURN, 5)], Run(start, [effect]).For(enemyA).Likeliest.HpLosses);
    }

    [Fact]
    public void OverkillComesFromTheLikeliestOutcome()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 5, 20)]);
        RandomChoice choice = Chances(3, c => [Strike(enemyA, c == 0 ? 6 : 8, BURN)]);
        StepReader effect = new(RoundStep.PlayerTurnEnd, enemyA, _ => [choice]);

        ForecastResult result = Run(start, [effect]);

        Assert.Single(result.Outcomes);
        Assert.Equal(3, result.For(enemyA).Likeliest.Overkill);
    }

    [Fact]
    public void AnAttackASummonTakesCountsAgainstBoth()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 40, 70, 4),
                new CreatureState(pet, Side.Player, 7, 7, OwnerId: you).WithPowerDelta(FakeStages.GUARD, 1),
                new CreatureState(enemyA, Side.Enemy, 30, 30),
            ]
        );

        ForecastResult result = Run(start, [Attack(enemyA, 15)]);

        Assert.Equal([new HpLoss(HpLoss.ATTACK, 7)], result.For(pet).Likeliest.HpLosses);
        Assert.Equal([new HpLoss(HpLoss.ATTACK, 4)], result.For(you).Likeliest.HpLosses);
    }

    [Fact]
    public void BlockThatArrivesBeforeTheEnemiesActIsSeparateFromBlockNow()
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 40, 70, 10), new CreatureState(enemyA, Side.Enemy, 30, 30)]
        );
        StepReader plating = new(RoundStep.PlayerTurnEndEarly, you, _ => [new GainBlock(you, 2)]);
        StepReader frost = new(RoundStep.PlayerTurnEndActions, you, _ => [new GainBlock(you, 6)]);
        StepReader late = new(RoundStep.EnemyActions, enemyA, _ => [new GainBlock(you, 100)]);

        ForecastResult result = Run(start, [plating, frost, Attack(enemyA, 20), late]);

        Assert.Equal(8, result.For(you).Likeliest.BlockArriving);
        Assert.Equal(38, result.For(you).Likeliest.Hp);
        Assert.Equal(0, result.For(enemyA).Likeliest.BlockArriving);
    }

    [Fact]
    public void TheChanceOfDyingBeforeActingCountsOnlyEarlierDeaths()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 70, 70), new CreatureState(enemyA, Side.Enemy, 3, 20),
                new CreatureState(enemyB, Side.Enemy, 5, 20), new CreatureState(enemyC, Side.Enemy, 50, 50),
            ]
        );
        StepReader orb = new(RoundStep.PlayerTurnEndActions, you, _ => [Lightning(3)]);
        StepReader doom = new(RoundStep.EnemyTurnEnd, enemyC, _ => [new Kill(enemyC, DOOM)]);

        ForecastResult result = Run(start, [orb, Poison(enemyB, 5), doom]);

        Assert.Equal(1d / 3, result.For(enemyA).DeathBeforeActingChance, 9);
        Assert.Equal(1d, result.For(enemyB).DeathBeforeActingChance, 9);
        Assert.Equal(0d, result.For(enemyC).DeathBeforeActingChance);
        Assert.True(result.For(enemyC).Death?.Certain);
    }

    [Fact]
    public void TheBreakdownComesFromTheLikeliestOutcome()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 40, 70), new CreatureState(enemyA, Side.Enemy, 3, 20),
                new CreatureState(enemyB, Side.Enemy, 50, 50), new CreatureState(enemyC, Side.Enemy, 50, 50),
            ]
        );
        StepReader orb = new(RoundStep.PlayerTurnEndActions, you, _ => [Lightning(3)]);

        CreatureForecast yours = Run(start, [orb, Attack(enemyA, 5), Attack(enemyB, 6)]).For(you);

        // Two times in three the Lightning misses enemy A, and both attacks land.
        Assert.Equal(29, yours.Likeliest.Hp);
        Assert.Equal([new HpLoss(HpLoss.ATTACK, 11)], yours.Likeliest.HpLosses);
    }

    [Fact]
    public void AMergedOutcomeKeepsItsLikeliestBreakdown()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20)]);
        CreatureId burn = new(100);
        CreatureId orb = new(101);

        // Both sources take 3 HP, so the outcomes merge. The orb comes up twice in three.
        RandomChoice either = new(_ => [burn, orb, orb], c => [Strike(enemyA, 3, c == orb ? LIGHTNING : BURN)]);
        StepReader effect = new(RoundStep.PlayerTurnEnd, enemyA, _ => [either]);

        ForecastResult result = Run(start, [effect]);

        Assert.Single(result.Outcomes);
        Assert.Equal(1d, result.Outcomes[0].Probability, 9);
        Assert.Equal([new HpLoss(LIGHTNING, 3)], result.For(enemyA).Likeliest.HpLosses);
    }

    [Fact]
    public void ABreakdownThatLosesOneMergeCanStillWinOverall()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20)]);

        // Burn takes the first merge, 4 chances to 3, and Lightning then takes the 3 chances left.
        RandomChoice first = Chances(
            10,
            c => c < 4 ? [Strike(enemyA, 3, BURN)] : c < 7 ? [Strike(enemyA, 3, LIGHTNING)] : []
        );
        Deferred second = new(ledger => ledger[enemyA].Hp == 20 ? [Strike(enemyA, 3, LIGHTNING)] : []);
        StepReader effects = new(RoundStep.PlayerTurnEnd, enemyA, _ => [first, second]);

        Assert.Equal([new HpLoss(LIGHTNING, 3)], Run(start, [effects]).For(enemyA).Likeliest.HpLosses);
    }

    [Fact]
    public void WhatHappensToOtherCreaturesDoesNotSplitABreakdown()
    {
        Ledger start = new(
            [
                new CreatureState(enemyA, Side.Enemy, 6, 20), new CreatureState(enemyB, Side.Enemy, 40, 40),
                new CreatureState(enemyC, Side.Enemy, 40, 40),
                new CreatureState(new CreatureId(13), Side.Enemy, 40, 40),
                new CreatureState(new CreatureId(14), Side.Enemy, 40, 40),
            ]
        );
        StepReader orb = new(RoundStep.PlayerTurnEndActions, enemyA, _ => [Lightning(3)]);

        CreatureForecast forecast = Run(start, [orb, Poison(enemyA, 6)]).For(enemyA);

        // Poison alone kills enemy A four times in five, once for each other enemy the Lightning hits.
        Assert.Equal(0, forecast.Likeliest.Hp);
        Assert.Equal([new HpLoss(POISON, 6)], forecast.Likeliest.HpLosses);
    }

    [Fact]
    public void TheOrderSourcesHitInDoesNotSplitABreakdown()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20)]);
        Hit burn = Strike(enemyA, 3, BURN);
        Hit lightning = Strike(enemyA, 3, LIGHTNING);
        RandomChoice choice = Chances(
            10,
            c => c < 4 ? [Strike(enemyA, 6, POISON)] : c < 7 ? [burn, lightning] : [lightning, burn]
        );
        StepReader effect = new(RoundStep.PlayerTurnEnd, enemyA, _ => [choice]);

        Assert.Equal(
            [new HpLoss(BURN, 3), new HpLoss(LIGHTNING, 3)],
            Run(start, [effect]).For(enemyA).Likeliest.HpLosses
        );
    }

    [Fact]
    public void BlockThatClearsBeforeTheEnemiesActDoesNotArrive()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20, 3)]);
        StepReader gain = new(RoundStep.PlayerTurnEnd, enemyA, _ => [new GainBlock(enemyA, 5)]);
        StepReader clear = new(RoundStep.EnemyBlockClear, enemyA, _ => [new ClearBlock(enemyA)]);
        StepReader regain = new(RoundStep.EnemyTurnStart, enemyA, _ => [new GainBlock(enemyA, 2)]);

        Assert.Equal(0, Run(start, [gain, clear]).For(enemyA).Likeliest.BlockArriving);
        Assert.Equal(2, Run(start, [gain, clear, regain]).For(enemyA).Likeliest.BlockArriving);
    }

    [Theory]
    [InlineData(5, 0, 5)]
    [InlineData(4, 0, 4)]
    [InlineData(2, 0, 2)]
    [InlineData(2, 3, 0)]
    [InlineData(4, 3, 1)]
    public void BlockUsedBeforeTheRestClearsStillArrived(int damage, int blockNow, int arriving)
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20, blockNow)]);
        StepReader effects = new(
            RoundStep.PlayerTurnEnd,
            enemyA,
            _ => [new GainBlock(enemyA, 5), Strike(enemyA, damage, BURN), new ClearBlock(enemyA)]
        );

        // Damage uses up the block the creature starts with first.
        Assert.Equal(arriving, Run(start, [effects]).For(enemyA).Likeliest.BlockArriving);
    }

    [Fact]
    public void ARunFromAnEarlierOutcomeForgetsHowItCameAbout()
    {
        Ledger start = new(
            [new CreatureState(enemyA, Side.Enemy, 20, 20), new CreatureState(enemyB, Side.Enemy, 3, 20)]
        );
        StepReader block = new(RoundStep.EnemyTurnStart, enemyA, _ => [new GainBlock(enemyA, 4)]);
        Ledger later = Run(start, [Poison(enemyA, 6), Poison(enemyB, 3), block]).Outcomes[0].Ledger;

        ForecastResult result = Run(later, [Poison(enemyA, 5)]);

        Assert.Equal([new HpLoss(POISON, 5)], result.For(enemyA).Likeliest.HpLosses);
        Assert.Equal(0, result.For(enemyA).Likeliest.BlockArriving);
        Assert.Empty(result.For(enemyB).Likeliest.HpLosses);
    }

    [Fact]
    public void AnEvenChanceShowsTheLowerHpDespiteRounding()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20)]);

        // Six chances of a twelfth sum to a little less than one chance of a half.
        RandomChoice sixths = Chances(6, c => [Strike(enemyA, 2, BURN), new ChangePower(enemyA, "Path", c + 1)]);
        RandomChoice either = Chances(2, c => c == 0 ? [sixths] : [Strike(enemyA, 1, BURN)]);
        StepReader effects = new(RoundStep.PlayerTurnEnd, enemyA, _ => [either]);

        CreatureForecast forecast = Run(start, [effects]).For(enemyA);

        Assert.NotEqual(forecast.ChanceOf(18), forecast.ChanceOf(19));
        Assert.Equal(18, forecast.Likeliest.Hp);
    }

    [Fact]
    public void ManySourcesKeepEveryChanceExactWithinTheHistoryLimit()
    {
        CreatureId[] enemies = [enemyA, enemyB, enemyC, new(13), new(14)];
        Ledger start = new(enemies.Select(e => new CreatureState(e, Side.Enemy, 9, 20)));

        ForecastResult WithSources(int sources)
        {
            StepReader orbs = new(
                RoundStep.PlayerTurnEndActions,
                enemyA,
                _ => Enumerable.Range(0, 8).Select(hit => Lightning(3, $"SOURCE.{hit % sources}"))
            );
            return Run(start, [orbs]);
        }

        ForecastResult one = WithSources(1);
        ForecastResult many = WithSources(8);

        // The number of sources changes no chance, only how many breakdowns lead to it.
        foreach (CreatureId enemy in enemies)
        {
            CreatureForecast expected = one.For(enemy);
            CreatureForecast actual = many.For(enemy);
            Assert.Equal(
                expected.Outcomes.Select(o => (o.Hp, o.Chance)),
                actual.Outcomes.Select(o => (o.Hp, o.Chance))
            );
            Assert.True(actual.DeathBeforeActingChance > 0d);
            Assert.Equal(expected.DeathBeforeActingChance, actual.DeathBeforeActingChance, 9);
            Assert.Equal(9 - actual.Likeliest.Hp, actual.Likeliest.HpLosses.Sum(l => l.Amount));
        }

        // The fight reaches the limit and never passes it.
        Assert.Equal(History.MOST, many.Outcomes.Max(o => o.Ledger.Creatures.Max(c => c.Histories.Length)));
    }

    [Fact]
    public void ALikelyBreakdownInManyPiecesOutlastsTheHistoryLimit()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 20)]);
        RandomChoice choice = Chances(40, c => [Strike(enemyA, 3, c < 16 ? $"RARE.{c}" : "MAIN")]);
        StepReader effect = new(RoundStep.PlayerTurnEnd, enemyA, _ => [choice]);

        ForecastResult result = Run(start, [effect]);

        Assert.Equal([new HpLoss("MAIN", 3)], result.For(enemyA).Likeliest.HpLosses);
        Assert.Equal(History.MOST, result.Outcomes[0].Ledger[enemyA].Histories.Length);
    }

    [Fact]
    public void DyingBeforeActingIsNeverLikelierThanDyingInATruncatedForecast()
    {
        CreatureId[] enemies = [enemyA, enemyB, enemyC];
        Ledger start = new(enemies.Select(e => new CreatureState(e, Side.Enemy, 3, 20)));
        StepReader orb = new(RoundStep.PlayerTurnEndActions, enemyA, _ => [Lightning(3)]);
        StepReader late = new(RoundStep.PlayerTurnStart, enemyA, _ => [Lightning(1)]);

        ForecastResult result = Run(start, [orb, late], maxBranches: 3);

        Assert.True(result.Truncated);
        Assert.All(
            enemies.Select(result.For),
            f => Assert.InRange(f.DeathBeforeActingChance, 0d, f.ChanceOf(0) + 1e-9)
        );
        Assert.Contains(enemies.Select(result.For), f => f.DeathBeforeActingChance > 0d);
    }

    /// <summary>
    ///     A choice between <paramref name="count"/> equal chances, numbered from zero.
    /// </summary>
    private static RandomChoice Chances(int count, Func<int, IReadOnlyList<ForecastEffect>> then)
    {
        return new RandomChoice(
            _ => Enumerable.Range(0, count).Select(c => new CreatureId(c)).ToList(),
            c => then(c.Value)
        );
    }

    private static Hit Strike(CreatureId target, int damage, string? source)
    {
        return new Hit(new DamageRequest(target, damage, Source: source));
    }
}

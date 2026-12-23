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

public class ForecastRunTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);
    private static readonly CreatureId enemyC = new(12);

    private static readonly Ledger start = new(
        [
            new CreatureState(you, Side.Player, 70, 70, 5), new CreatureState(enemyA, Side.Enemy, 5, 20),
            new CreatureState(enemyB, Side.Enemy, 50, 50).WithPowerDelta(FakeStages.SLIPPERY, 2),
            new CreatureState(enemyC, Side.Enemy, 9, 20),
        ]
    );

    [Fact]
    public void ASlicedRunGivesTheSameResultAsAWholeRun()
    {
        ForecastRunner runner = BranchingRound();
        ForecastResult whole = runner.Run(start, Steps);

        // A budget of zero still makes progress, one effect at a time.
        ForecastRun run = runner.Start(start, Steps);
        int slices = 1;

        while (!run.Advance(TimeSpan.Zero))
        {
            Assert.Null(run.Result);
            slices++;
        }

        ForecastResult sliced = Assert.IsType<ForecastResult>(run.Result);
        Assert.True(slices > 100);
        Assert.True(whole.Outcomes.Count > 10);
        Assert.Equal(whole.Outcomes, sliced.Outcomes);

        foreach (CreatureId id in start.Creatures.Select(c => c.Id))
        {
            CreatureForecast expected = whole.For(id);
            CreatureForecast actual = sliced.For(id);
            Assert.Equal(expected.HpChances, actual.HpChances);
            Assert.Equal(expected.HpLosses, actual.HpLosses);
            Assert.Equal(expected.BlockArriving, actual.BlockArriving);
            Assert.Equal(expected.DeathBeforeActingChance, actual.DeathBeforeActingChance);
        }
    }

    [Fact]
    public void ASliceCanEndBetweenTheEffectsOfOneReader()
    {
        int hits = 0;
        Deferred hit = new(_ =>
            {
                hits++;
                return [new Hit(new DamageRequest(you, 1))];
            }
        );
        StepReader flurry = new(RoundStep.EnemyActions, enemyA, _ => [hit, hit, hit]);
        ForecastRun run = Runner([flurry]).Start(start, Steps);

        List<int> hitsAfterEachSlice = new();
        while (!run.Advance(TimeSpan.Zero))
            hitsAfterEachSlice.Add(hits);

        Assert.Equal([0, 1, 2, 3], hitsAfterEachSlice.Distinct());
    }

    [Fact]
    public void AReaderMayReuseOneListForEveryCandidate()
    {
        List<ForecastEffect> shared = new();

        IReadOnlyList<ForecastEffect> Reused(CreatureId target)
        {
            shared.Clear();
            shared.Add(new Hit(new DamageRequest(target, 3)));
            return shared;
        }

        RandomChoice orb = new(ledger => ledger.Alive(Side.Enemy).Select(e => e.Id).ToList(), Reused);
        StepReader effects = new(RoundStep.PlayerTurnEnd, you, _ => [new Deferred(_ => [orb]), orb]);

        ForecastResult result = Run(start, [effects]);

        Assert.Equal(4d / 9, result.For(enemyC).HpChances[9], 9);
        Assert.Equal(4d / 9, result.For(enemyC).HpChances[6], 9);
        Assert.Equal(1d / 9, result.For(enemyC).HpChances[3], 9);
    }

    [Fact]
    public void AnAbandonedRunLeavesTheNextRunAlone()
    {
        ForecastRunner runner = BranchingRound();
        ForecastRun abandoned = runner.Start(start, Steps);
        for (int slice = 0; slice < 50; slice++)
            Assert.False(abandoned.Advance(TimeSpan.Zero));

        Assert.Equal(BranchingRound().Run(start, Steps).Outcomes, runner.Run(start, Steps).Outcomes);
    }

    [Fact]
    public void AFinishedRunStaysFinished()
    {
        ForecastRun run = BranchingRound().Start(start, Steps);

        Assert.True(run.Advance(TimeSpan.MaxValue));
        ForecastResult? result = run.Result;

        Assert.True(run.Advance(TimeSpan.Zero));
        Assert.Same(result, run.Result);
    }

    [Fact]
    public void ASliceCanEndWhileAReaderIsAskedAboutManyBranches()
    {
        int reads = 0;
        Ledger sturdy = new(start.Creatures.Select(c => c with { Hp = 50 }));
        StepReader orbs = new(RoundStep.PlayerTurnEndActions, you, _ => Enumerable.Repeat(Lightning(1), 14));
        StepReader idle = new(
            RoundStep.EnemyActions,
            enemyA,
            _ =>
            {
                reads++;
                return [];
            }
        );
        ForecastRun run = Runner([orbs, idle]).Start(sturdy, Steps);

        int most = 0;

        for (bool finished = false; !finished;)
        {
            int before = reads;
            finished = run.Advance(TimeSpan.Zero);
            most = Math.Max(most, reads - before);
        }

        Assert.True(reads > 2 * ForecastRun.PACE);
        Assert.InRange(most, 1, ForecastRun.PACE);
    }

    [Fact]
    public void TheBranchLimitAppliesAfterEachEffectAndEachReader()
    {
        int most = 0;
        Dictionary<string, int> seen = new();

        Deferred Counted(string name)
        {
            return new Deferred(_ =>
                {
                    seen[name] = seen.GetValueOrDefault(name) + 1;
                    most = Math.Max(most, seen[name]);
                    return [];
                }
            );
        }

        StepReader orbs = new(
            RoundStep.PlayerTurnEndActions,
            you,
            _ => [Lightning(1), Lightning(2), Counted("effect"), Lightning(3)]
        );
        StepReader next = new(RoundStep.PlayerTurnEndActions, you, _ => [Counted("reader")]);

        ForecastResult result = Run(start, [orbs, next], maxBranches: 5);

        Assert.True(result.Truncated);
        Assert.Equal(5, result.Outcomes.Count);
        Assert.Equal(5, most);
    }

    private static ForecastRunner BranchingRound()
    {
        StepReader orbs = new(
            RoundStep.PlayerTurnEndActions,
            you,
            _ => [Lightning(3), Lightning(3), new GainBlock(you, 4), Lightning(5)]
        );
        LambdaReactor slippery = new((change, ledger) =>
            change is HpLost lost && ledger[lost.Creature].PowerAmount(FakeStages.SLIPPERY) > 0
                ? [new ChangePower(lost.Creature, FakeStages.SLIPPERY, -1)]
                : []
        );
        return Runner([orbs, Poison(enemyC, 4), Attack(enemyA, 6, 2), Attack(enemyC, 3)], [slippery]);
    }
}

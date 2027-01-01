using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

public class CreatureForecastTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId robot = new(2);
    private static readonly CreatureId fabricator = new(3);

    [Theory]
    [InlineData(0d, "0%")]
    [InlineData(1e-6, "<1%")]
    [InlineData(0.0099, "<1%")]
    [InlineData(0.01, "1%")]
    [InlineData(0.36, "36%")]
    [InlineData(0.99, "99%")]
    [InlineData(0.996, ">99%")]
    [InlineData(1d - 1e-6, ">99%")]
    [InlineData(1d - 1e-12, "100%")]
    [InlineData(1d, "100%")]
    public void OddsReadZeroOrOneHundredOnlyWhenTheyAre(double chance, string odds)
    {
        Assert.Equal(odds, new HpOutcome(5, chance, []).Odds);
    }

    [Fact]
    public void ALossYouSurviveIsTheHpLost()
    {
        HpOutcome plain = new(71, 1d, [new HpLoss(HpLoss.ATTACK, 6), new HpLoss(POISON, 3)], 4);

        Assert.Equal(9, plain.Loss);
        Assert.False(plain.Dies);
    }

    [Fact]
    public void ALossThatKillsCountsTheDamagePastZero()
    {
        CreatureForecast yours = Run(
                new Ledger(
                    [new CreatureState(you, Side.Player, 9, 80, 3), new CreatureState(robot, Side.Enemy, 44, 44)]
                ),
                [Attack(robot, 18)]
            )
            .For(you);

        Assert.True(yours.Death?.Certain);
        Assert.Equal(15, yours.Likeliest.Loss);
    }

    [Fact]
    public void EachOutcomeKeepsItsOwnCauses()
    {
        CreatureForecast yours = Crowd(20).For(you);
        CreatureForecast dying = Crowd(20).For(robot);

        Assert.Equal([(0, 27, "64%"), (9, 11, "36%")], yours.Outcomes.Select(o => (o.Hp, o.Loss, o.Odds)));
        Assert.Equal([(3, 0, "64%"), (0, 3, "36%")], dying.Outcomes.Select(o => (o.Hp, o.Loss, o.Odds)));
        Assert.Equal([new HpLoss(LIGHTNING, 3)], dying.Death?.HpLosses);
    }

    [Fact]
    public void TheHpBetweenTheBestAndWorstOutcomesDependsOnChance()
    {
        CreatureForecast yours = Crowd(80).For(you);

        Assert.Equal(69, yours.BestHp);
        Assert.Equal(53, yours.WorstHp);
        Assert.Null(yours.Death);
    }

    [Fact]
    public void AnEnemyNeverActsOnlyWhenItCertainlyDiesFirst()
    {
        Ledger start = new(
            [new CreatureState(robot, Side.Enemy, 6, 21), new CreatureState(fabricator, Side.Enemy, 17, 17)]
        );
        StepReader doom = new(RoundStep.EnemyTurnEnd, fabricator, _ => [new Kill(fabricator)]);

        ForecastResult result = Run(start, [Poison(robot, 7), doom]);

        Assert.True(result.For(robot).NeverActs);
        Assert.False(result.For(fabricator).NeverActs);
        Assert.True(result.For(fabricator).Death?.Certain);
        Assert.False(Crowd(80).For(robot).NeverActs);
    }

    /// <summary>
    ///     Its move brings it back, and may be one that the forecast can't read.
    /// </summary>
    [Fact]
    public void AnEnemyThatLayDeadBeforeTheRoundStillActs()
    {
        Ledger start = new(
            [new CreatureState(robot, Side.Enemy, 0, 21), new CreatureState(fabricator, Side.Enemy, 17, 17)]
        );

        Assert.False(Run(start, []).For(robot).NeverActs);
    }

    [Fact]
    public void OnlyTheCreatureThatHoldsAnUnreadEffectIsMarked()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 50, 80), new CreatureState(robot, Side.Enemy, 21, 21)]);
        Dictionary<CreatureId, IReadOnlyList<string>> unread = new() { [you] = ["RELIC.EMOTION_CHIP"] };

        ForecastRun run = Runner([]).Start(start, Steps, unread);
        run.Advance(TimeSpan.MaxValue);

        Assert.Equal(["RELIC.EMOTION_CHIP"], run.Result!.For(you).NotPreviewed);
        Assert.Empty(run.Result.For(robot).NotPreviewed);
    }

    /// <summary>
    ///     Two Lightning orbs among five enemies, one of which dies to a single hit before its attack.
    /// </summary>
    private static ForecastResult Crowd(int hp)
    {
        CreatureId[] others = [new(4), new(5), new(6)];
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, hp, 80), new CreatureState(robot, Side.Enemy, 3, 23),
                new CreatureState(fabricator, Side.Enemy, 150, 150),
                .. others.Select(o => new CreatureState(o, Side.Enemy, 18, 18)),
            ]
        );
        StepReader orbs = new(RoundStep.PlayerTurnEndActions, you, _ => [Lightning(3), Lightning(3)]);
        return Run(start, [orbs, Attack(robot, 16), Attack(fabricator, 11)]);
    }
}

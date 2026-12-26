using System;
using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

public class ForecastRunnerTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId ally = new(2);
    private static readonly CreatureId pet = new(3);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);
    private static readonly CreatureId enemyC = new(12);

    [Fact]
    public void EveryPlayerTakesTheAttackAfterTheirBlock()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 60, 73, 18), new CreatureState(ally, Side.Player, 77, 111),
                new CreatureState(enemyA, Side.Enemy, 487, 579),
            ]
        );

        ForecastResult result = Run(start, [Attack(enemyA, 17)]);

        Assert.Equal(60, result.For(you).Likeliest.Hp);
        Assert.True(result.For(you).Likeliest.Certain);
        Assert.Equal(60, result.For(ally).Likeliest.Hp);
    }

    [Fact]
    public void PoisonIgnoresBlock()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 22, 10)]);

        Assert.Equal(14, Run(start, [Poison(enemyA, 6)]).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void AnEnemyThatDiesToPoisonDoesNotAttack()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 39, 75), new CreatureState(enemyA, Side.Enemy, 5, 22)]);

        ForecastResult result = Run(start, [Poison(enemyA, 6), Attack(enemyA, 5)]);

        Assert.True(result.For(enemyA).Death?.Certain);
        Assert.Equal(39, result.For(you).Likeliest.Hp);
    }

    [Fact]
    public void WeakOnTheEnemyLowersItsDamage()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 39, 75),
                new CreatureState(enemyA, Side.Enemy, 16, 22).WithPowerDelta(FakeStages.WEAK, 1),
            ]
        );

        Assert.Equal(36, Run(start, [Attack(enemyA, 5)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void LightningSplitsItsOddsAcrossTheEnemies()
    {
        Ledger start = new(
            [
                Player(), new CreatureState(enemyA, Side.Enemy, 33, 33), new CreatureState(enemyB, Side.Enemy, 74, 74),
                new CreatureState(enemyC, Side.Enemy, 3, 22),
            ]
        );

        ForecastResult result = Run(start, [Orbs(Lightning(3))]);

        CreatureForecast c = result.For(enemyC);
        Assert.Equal(1d / 3, c.ChanceOf(0), 9);
        Assert.Equal(3, c.Likeliest.Hp);
        Assert.Equal(1d / 3, result.For(enemyA).ChanceOf(30), 9);
    }

    [Fact]
    public void ARandomTargetSkipsEnemiesAnEarlierHitKilled()
    {
        Ledger start = new(
            [Player(), new CreatureState(enemyA, Side.Enemy, 3, 20), new CreatureState(enemyB, Side.Enemy, 50, 50)]
        );

        ForecastResult result = Run(start, [Orbs(Lightning(3), Lightning(3))]);

        Assert.Equal(0.75, result.For(enemyA).ChanceOf(0), 9);
        Assert.Equal(0.25, result.For(enemyB).ChanceOf(44), 9);
    }

    [Fact]
    public void IdenticalOutcomesMerge()
    {
        Ledger start = new(
            [Player(), new CreatureState(enemyA, Side.Enemy, 50, 50), new CreatureState(enemyB, Side.Enemy, 50, 50)]
        );

        ForecastResult result = Run(start, [Orbs(Lightning(3), Lightning(3))]);

        Assert.Equal(3, result.Outcomes.Count);
        Assert.Equal(0.5, result.Outcomes.Single(b => b.Ledger[enemyA].Hp == 47).Probability, 9);
    }

    [Fact]
    public void AKillBeforeTheAttackLowersTheChanceOfTakingDamage()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 39, 75), new CreatureState(enemyA, Side.Enemy, 33, 33),
                new CreatureState(enemyB, Side.Enemy, 74, 74), new CreatureState(enemyC, Side.Enemy, 3, 22),
            ]
        );

        CreatureForecast yours = Run(start, [Orbs(Lightning(3)), Attack(enemyC, 5)]).For(you);

        Assert.Equal(34, yours.Likeliest.Hp);
        Assert.Equal(1d / 3, yours.ChanceOf(39), 9);
    }

    [Fact]
    public void TheLowerHpWinsATie()
    {
        Ledger start = new(
            [Player(), new CreatureState(enemyA, Side.Enemy, 50, 50), new CreatureState(enemyB, Side.Enemy, 50, 50)]
        );

        Assert.Equal(47, Run(start, [Orbs(Lightning(3))]).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void SlipperyLosesAStackOnEachHitThatLands()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 50, 50),
                new CreatureState(enemyA, Side.Enemy, 20, 20).WithPowerDelta(FakeStages.SLIPPERY, 1),
            ]
        );
        StepReader strikes = new(
            RoundStep.PlayerTurnEnd,
            you,
            _ => [new Hit(new DamageRequest(enemyA, 10, you)), new Hit(new DamageRequest(enemyA, 10, you))]
        );

        Assert.Equal(9, Run(start, [strikes], [SlipperyWearsOff]).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void BufferIsSpentByTheHitItCancels()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 30, 30),
                new CreatureState(enemyA, Side.Enemy, 40, 40).WithPowerDelta(FakeStages.BUFFER, 1),
            ]
        );
        StepReader strikes = new(
            RoundStep.PlayerTurnEnd,
            you,
            _ => [new Hit(new DamageRequest(enemyA, 6, you)), new Hit(new DamageRequest(enemyA, 6, you))]
        );
        LambdaReactor buffer = new((change, _) => change is HpLossModified
            {
                PowerId: FakeStages.BUFFER,
            } used
                ? [new ChangePower(used.Creature, FakeStages.BUFFER, -1)]
                : []
        );

        Assert.Equal(34, Run(start, [strikes], [buffer]).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void BlockAPlayerGainsCanBeSharedByAReaction()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 60, 73), new CreatureState(ally, Side.Player, 40, 80),
                new CreatureState(enemyA, Side.Enemy, 30, 30),
            ]
        );
        StepReader frost = new(RoundStep.PlayerTurnEndActions, you, _ => [new GainBlock(you, 6)]);
        LambdaReactor beacon = new((change, _) =>
            change is BlockGained gained && gained.Creature == you ? [new GainBlock(ally, gained.Amount / 2)] : []
        );

        ForecastResult result = Run(start, [frost, Attack(enemyA, 10)], [beacon]);

        Assert.Equal(56, result.For(you).Likeliest.Hp);
        Assert.Equal(33, result.For(ally).Likeliest.Hp);
    }

    [Fact]
    public void BlockClearsAtItsStep()
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 40, 70, 12), new CreatureState(enemyA, Side.Enemy, 30, 30)]
        );
        StepReader clear = new(RoundStep.PlayerBlockClear, you, _ => [new ClearBlock(you)]);

        ForecastResult result = Run(start, [clear, Attack(enemyA, 10)]);

        Assert.Equal(40, result.For(you).Likeliest.Hp);
        Assert.Equal(0, result.Outcomes.Single().Ledger[you].Block);
    }

    [Fact]
    public void ASummonBehindItsOwnerTakesTheUnblockedDamage()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 40, 70, 4),
                new CreatureState(pet, Side.Player, 7, 7, OwnerId: you).WithPowerDelta(FakeStages.GUARD, 1),
                new CreatureState(enemyA, Side.Enemy, 30, 30),
            ]
        );

        ForecastResult result = Run(start, [Attack(enemyA, 15)]);

        Assert.True(result.For(pet).Death?.Certain);
        Assert.Equal(36, result.For(you).Likeliest.Hp);
    }

    [Fact]
    public void ASummonInFrontTakesTheHitBeforeBlock()
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 40, 70, 4),
                new CreatureState(pet, Side.Player, 5, 5, OwnerId: you).WithPowerDelta(FakeStages.WALL, 1),
                new CreatureState(enemyA, Side.Enemy, 30, 30),
            ]
        );

        ForecastResult result = Run(start, [Attack(enemyA, 12)]);

        Assert.True(result.For(pet).Death?.Certain);
        Assert.Equal(37, result.For(you).Likeliest.Hp);
    }

    [Fact]
    public void ASummonUsesItsOwnersBlock()
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 40, 70, 4), new CreatureState(pet, Side.Player, 7, 7, OwnerId: you)]
        );
        StepReader hit = new(RoundStep.EnemyActions, you, _ => [new Hit(new DamageRequest(pet, 6))]);

        Ledger end = Run(start, [hit]).Outcomes.Single().Ledger;

        Assert.Equal(0, end[you].Block);
        Assert.Equal(5, end[pet].Hp);
    }

    [Fact]
    public void DoomKillsOutright()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        StepReader doom = new(RoundStep.EnemyTurnEnd, enemyA, _ => [new Kill(enemyA)]);

        Assert.True(Run(start, [doom]).For(enemyA).Death?.Certain);
    }

    [Fact]
    public void TheRunnerKeepsItsLikeliestBranchesPastItsLimit()
    {
        Ledger start = new(
            [
                Player(), new CreatureState(enemyA, Side.Enemy, 50, 50), new CreatureState(enemyB, Side.Enemy, 50, 50),
                new CreatureState(enemyC, Side.Enemy, 50, 50),
            ]
        );
        RandomChoice coin = new(_ => [enemyA, enemyA, enemyB, enemyC], t => [new Hit(new DamageRequest(t, 1))]);

        ForecastResult result = Run(start, [Orbs(coin)], maxBranches: 1);

        Assert.True(result.Truncated);
        Assert.Equal(49, result.Outcomes.Single().Ledger[enemyA].Hp);
        Assert.Equal(0.5, result.Outcomes.Single().Probability, 9);
    }

    [Fact]
    public void AReaderThatFeedsItselfStops()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 40, 70)]);
        StepReader gain = new(RoundStep.PlayerTurnEnd, you, _ => [new GainBlock(you, 1)]);
        LambdaReactor echo = new((change, _) => change is BlockGained ? [new GainBlock(you, 1)] : []);

        Assert.Throws<InvalidOperationException>(() => Run(start, [gain], [echo]));
    }

    [Fact]
    public void EachPlayerEndsTheirTurnBeforeTheNextPlayerStarts()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 50, 50), new CreatureState(ally, Side.Player, 50, 50)]);
        StepReader burn = new(RoundStep.PlayerTurnEndActions, you, _ => [new Hit(new DamageRequest(you, 2))]);
        StepReader sharedFrost = new(RoundStep.PlayerTurnEndActions, ally, _ => [new GainBlock(you, 2)]);

        Assert.Equal(48, Run(start, [sharedFrost, burn]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void NothingAnswersAHitBeforeItHasLandedOnEveryone()
    {
        Ledger start = new([Player(), new CreatureState(ally, Side.Player, 10, 10)]);
        StepReader hit = new(
            RoundStep.EnemyActions,
            you,
            _ => [new Hit([new DamageRequest(you, 70), new DamageRequest(ally, 3)])]
        );
        List<string> seen = [];
        LambdaReactor watch = new((change, ledger) =>
            {
                seen.Add($"{change.GetType().Name} {change.Creature.Value}, ally on {ledger[ally].Hp}");
                return [];
            }
        );

        Run(start, [hit], [watch]);

        Assert.Equal(
            [
                "HpLost 1, ally on 7", "HitLanded 1, ally on 7", "HpLost 2, ally on 7", "HitLanded 2, ally on 7",
                "Died 1, ally on 7",
                // Once everything is answered, the hit counts towards what would have saved you.
                "HitLanded 1, ally on 7",
            ],
            seen
        );
    }

    [Fact]
    public void AHitAndBlockSayWhereTheyComeFrom()
    {
        Ledger start = new([Player()]);
        StepReader both = new(
            RoundStep.PlayerTurnEnd,
            you,
            _ => [new GainBlock(you, 2, Source: "Plating"), new Hit(new DamageRequest(you, 3, Source: "Constrict"))]
        );
        List<string?> seen = [];
        LambdaReactor watch = new((change, _) =>
            {
                if (change is BlockGained or HitLanded)
                    seen.Add((change as BlockGained)?.Source ?? (change as HitLanded)?.Source);

                return [];
            }
        );

        Run(start, [both], [watch]);

        seen.ShouldBe(["Plating", "Constrict"]);
    }

    /// <summary>
    ///     Each hit gives its target 5 block, had they stood, so the second hit of 10 leaves both 5 short.
    /// </summary>
    [Fact]
    public void AHitThatKillsTwoPlayersIsAnsweredForBoth()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 10, 10), new CreatureState(ally, Side.Player, 10, 10)]);
        StepReader hits = new(
            RoundStep.EnemyActions,
            you,
            _ =>
            [
                new Hit([new DamageRequest(you, 10), new DamageRequest(ally, 10)]),
                new Hit([new DamageRequest(you, 10), new DamageRequest(ally, 10)]),
            ]
        );
        LambdaReactor clay = new((change, ledger) =>
            change is HitLanded && ledger[change.Creature].IsAlive ? [new GainBlock(change.Creature, 5)] : []
        );

        ForecastResult result = Run(start, [hits], [clay]);

        Assert.Equal((5, 5), (result.For(you).Likeliest.Overkill, result.For(ally).Likeliest.Overkill));
    }

    [Fact]
    public void ACreatureThatLeavesTakesNothingMore()
    {
        Ledger start = new([Player(), new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        StepReader escape = new(RoundStep.EnemyActions, enemyA, _ => [new Leave(enemyA)]);
        StepReader hit = new(RoundStep.PlayerTurnStart, you, _ => [new Hit(new DamageRequest(enemyA, 3))]);

        CreatureForecast forecast = Run(start, [escape, hit]).For(enemyA);

        Assert.Equal(20, forecast.Likeliest.Hp);
        Assert.Null(forecast.Death);
    }

    [Fact]
    public void ARevivalReachesTheDead()
    {
        Ledger start = new(
            [Player(), new CreatureState(enemyA, Side.Enemy, 20, 30), new CreatureState(enemyB, Side.Enemy, 20, 30)]
        );
        StepReader dies = new(RoundStep.EnemyTurnStart, enemyA, _ => [new Kill(enemyA)]);
        StepReader revives = new(
            RoundStep.EnemyActions,
            enemyA,
            _ => [new SetMaxHp(enemyA, 50), new Heal(enemyA, 5), new Heal(enemyA, 50, Revives: true)]
        );

        CreatureState end = Run(start, [dies, revives]).Outcomes.Single().Ledger[enemyA];

        Assert.Equal((50, 50), (end.Hp, end.MaxHp));
    }

    [Fact]
    public void WhatTheRoundLeavesOutIsNamedOnceForWhomItReaches()
    {
        Ledger start = new([Player(), new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        StepReader unknown = new(
            RoundStep.EnemyActions,
            enemyA,
            _ => [new LeaveOut(enemyA, "A"), new LeaveOut(enemyA, "A"), new Hit(new DamageRequest(you, 3))]
        );

        ForecastResult result = Run(start, [unknown]);

        Assert.Equal(["A"], result.For(enemyA).NotPreviewed);
        Assert.Empty(result.For(you).NotPreviewed);
        Assert.Equal(67, result.For(you).Likeliest.Hp);
    }

    /// <summary>
    ///     A reader fails, or something that only runs as its effect applies, or what answers a change. The
    ///     hit on the player still counts, and everyone is in doubt.
    /// </summary>
    [Theory]
    [InlineData("reader")]
    [InlineData("effect")]
    [InlineData("answer")]
    public void AnEffectThatFailsCostsOnlyItself(string part)
    {
        Ledger start = new([Player(), new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        List<Exception> faults = [];
        ForecastRunner runner = Failing(part, RoundStep.PlayerTurnEnd, faults.Add);

        ForecastResult result = runner.Run(start, Steps);

        result.For(you).Likeliest.Hp.ShouldBe(67);
        result.For(you).NotPreviewed.ShouldBe([ForecastRun.FAULT]);
        result.For(enemyA).NotPreviewed.ShouldBe([ForecastRun.FAULT]);
        faults.ShouldHaveSingleItem().Message.ShouldBe("broken");
        Should.Throw<InvalidOperationException>(() => Failing(part, RoundStep.PlayerTurnEnd, null).Run(start, Steps));
    }

    [Theory]
    [InlineData("reader")]
    [InlineData("effect")]
    [InlineData("answer")]
    public void ACardWithAPartThatFailsHasNoPreview(string part)
    {
        Ledger start = new([Player(), new CreatureState(enemyA, Side.Enemy, 20, 30)]);

        ForecastRun run = Failing(part, RoundStep.CardPlay, _ => { }).Start(start, [RoundStep.CardPlay, .. Steps]);
        run.Advance(TimeSpan.MaxValue);

        (run.Result, run.NotPreviewed).ShouldBe((null, ForecastRun.FAULT));
    }

    private static ForecastRunner Failing(string part, RoundStep step, Action<Exception>? onFault)
    {
        StepReader fails = new(
            step,
            enemyA,
            _ => part switch
            {
                "reader" => throw new InvalidOperationException("broken"),
                "effect" => [new Deferred(_ => throw new InvalidOperationException("broken"))],
                _ => [new GainBlock(enemyA, 1)],
            }
        );
        LambdaReactor answers = new((change, _) =>
            change is BlockGained ? throw new InvalidOperationException("broken") : []
        );
        StepReader attack = new(RoundStep.EnemyActions, enemyA, _ => [new Hit(new DamageRequest(you, 3))]);
        return new ForecastRunner(new DamageResolver(new FakeStages()), [fails, attack], [answers])
        {
            OnFault = onFault,
        };
    }

    /// <summary>
    ///     What is left out about the enemy may keep it alive, whether the round hears of that before the
    ///     enemy dies or after.
    /// </summary>
    [Theory]
    [InlineData(20, true)]
    [InlineData(20, false)]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public void AnEnemyThatMayLiveOnLeavesEveryoneInDoubt(int damage, bool isFirst)
    {
        Ledger start = new([Player(), new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        Hit hit = new(new DamageRequest(enemyA, damage));
        LeaveOut missed = new(enemyA, "A");
        StepReader poison = new(RoundStep.EnemyTurnStart, enemyA, _ => isFirst ? [missed, hit] : [hit, missed]);

        Run(start, [poison]).For(you).NotPreviewed.ShouldBe(damage == 20 ? ["A"] : []);
    }

    [Theory]
    [InlineData(70, "A")]
    [InlineData(69, null)]
    public void APlayerWhoMayLiveOnLeavesTheirPetInDoubt(int damage, string? source)
    {
        CreatureId pet = new(2);
        CreatureId friend = new(3);
        Ledger start = new(
            [
                Player(), new CreatureState(pet, Side.Player, 7, 7, OwnerId: you),
                new CreatureState(friend, Side.Player, 70, 70), new CreatureState(enemyA, Side.Enemy, 20, 30),
            ]
        );
        StepReader attack = new(
            RoundStep.EnemyActions,
            enemyA,
            _ => [new Hit(new DamageRequest(you, damage)), new LeaveOut(you, "A")]
        );

        ForecastResult result = Run(start, [attack]);

        result.For(pet).NotPreviewed.ShouldBe(source is null ? [] : [source]);
        result.For(friend).NotPreviewed.ShouldBeEmpty();
    }

    [Fact]
    public void ANewEnemyLeavesARandomHitInDoubt()
    {
        Ledger start = new([Player(), new CreatureState(enemyA, Side.Enemy, 20, 30)]);
        StepReader summon = new(RoundStep.PlayerTurnEnd, you, _ => [new Join("A")]);
        RandomChoice hit = new(_ => [enemyA], t => [new Hit(new DamageRequest(t, 1))]);

        Assert.Equal(["A"], Run(start, [summon, Orbs(hit)]).For(enemyA).NotPreviewed);
        Assert.Empty(Run(start, [summon]).For(enemyA).NotPreviewed);
        Assert.Empty(Run(start, [Orbs(hit)]).For(enemyA).NotPreviewed);
    }

    private static CreatureState Player()
    {
        return new CreatureState(you, Side.Player, 70, 70);
    }

    private static StepReader Orbs(params ForecastEffect[] effects)
    {
        return new StepReader(RoundStep.PlayerTurnEndActions, you, _ => effects);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class ForecastRunnerTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId ally = new(2);
    private static readonly CreatureId pet = new(3);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);
    private static readonly CreatureId enemyC = new(12);

    private static readonly RoundStep[] round = Enum.GetValues<RoundStep>();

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

        Assert.Equal(60, result.For(you).LikeliestHp);
        Assert.False(result.For(you).Uncertain);
        Assert.Equal(60, result.For(ally).LikeliestHp);
    }

    [Fact]
    public void PoisonIgnoresBlock()
    {
        Ledger start = new([new CreatureState(enemyA, Side.Enemy, 20, 22, 10)]);

        Assert.Equal(14, Run(start, [Poison(enemyA, 6)]).For(enemyA).LikeliestHp);
    }

    [Fact]
    public void AnEnemyThatDiesToPoisonDoesNotAttack()
    {
        Ledger start = new([new CreatureState(you, Side.Player, 39, 75), new CreatureState(enemyA, Side.Enemy, 5, 22)]);

        ForecastResult result = Run(start, [Poison(enemyA, 6), Attack(enemyA, 5)]);

        Assert.True(result.For(enemyA).CertainDeath);
        Assert.Equal(39, result.For(you).LikeliestHp);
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

        Assert.Equal(36, Run(start, [Attack(enemyA, 5)]).For(you).LikeliestHp);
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
        Assert.Equal(1d / 3, c.DeathChance, 9);
        Assert.Equal(3, c.LikeliestHp);
        Assert.Equal(1d / 3, result.For(enemyA).HpChances[30], 9);
    }

    [Fact]
    public void ARandomTargetSkipsEnemiesAnEarlierHitKilled()
    {
        Ledger start = new(
            [Player(), new CreatureState(enemyA, Side.Enemy, 3, 20), new CreatureState(enemyB, Side.Enemy, 50, 50)]
        );

        ForecastResult result = Run(start, [Orbs(Lightning(3), Lightning(3))]);

        Assert.Equal(0.75, result.For(enemyA).DeathChance, 9);
        Assert.Equal(0.25, result.For(enemyB).HpChances[44], 9);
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

        Assert.Equal(34, yours.LikeliestHp);
        Assert.Equal(1d / 3, yours.HpChances[39], 9);
    }

    [Fact]
    public void TheLowerHpWinsATie()
    {
        Ledger start = new(
            [Player(), new CreatureState(enemyA, Side.Enemy, 50, 50), new CreatureState(enemyB, Side.Enemy, 50, 50)]
        );

        Assert.Equal(47, Run(start, [Orbs(Lightning(3))]).For(enemyA).LikeliestHp);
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
        LambdaReactor slippery = new((change, ledger) =>
            change is HpLost lost && ledger[lost.Creature].PowerAmount(FakeStages.SLIPPERY) > 0
                ? [new ChangePower(lost.Creature, FakeStages.SLIPPERY, -1)]
                : []
        );

        Assert.Equal(9, Run(start, [strikes], [slippery]).For(enemyA).LikeliestHp);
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

        Assert.Equal(34, Run(start, [strikes], [buffer]).For(enemyA).LikeliestHp);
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

        Assert.Equal(56, result.For(you).LikeliestHp);
        Assert.Equal(33, result.For(ally).LikeliestHp);
    }

    [Fact]
    public void BlockClearsAtItsStep()
    {
        Ledger start = new(
            [new CreatureState(you, Side.Player, 40, 70, 12), new CreatureState(enemyA, Side.Enemy, 30, 30)]
        );
        StepReader clear = new(RoundStep.PlayerBlockClear, you, _ => [new ClearBlock(you)]);

        ForecastResult result = Run(start, [clear, Attack(enemyA, 10)]);

        Assert.Equal(40, result.For(you).LikeliestHp);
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

        Assert.True(result.For(pet).CertainDeath);
        Assert.Equal(36, result.For(you).LikeliestHp);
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

        Assert.True(result.For(pet).CertainDeath);
        Assert.Equal(37, result.For(you).LikeliestHp);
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

        Assert.True(Run(start, [doom]).For(enemyA).CertainDeath);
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

        Assert.Equal(48, Run(start, [sharedFrost, burn]).For(you).LikeliestHp);
    }

    private static CreatureState Player()
    {
        return new CreatureState(you, Side.Player, 70, 70);
    }

    private static ForecastResult Run(
        Ledger start,
        IEnumerable<IEffectReader> readers,
        IEnumerable<IReactiveReader>? reactors = null,
        int maxBranches = 4096
    )
    {
        ForecastRunner runner = new(
            new DamageResolver(new FakeStages()),
            readers.ToList(),
            (reactors ?? []).ToList(),
            maxBranches
        );
        return runner.Run(start, round);
    }

    /// <summary>
    ///     An enemy attack that hits every living player, read from the enemy's state when it acts.
    /// </summary>
    private static StepReader Attack(CreatureId enemy, int damage)
    {
        return new StepReader(
            RoundStep.EnemyActions,
            enemy,
            ledger => ledger[enemy].IsAlive
                ? ledger
                    .Alive(Side.Player)
                    .Where(p => p.OwnerId is null)
                    .Select(p => new Hit(new DamageRequest(p.Id, damage, enemy)))
                    .ToList()
                : []
        );
    }

    private static StepReader Poison(CreatureId target, int amount)
    {
        return new StepReader(
            RoundStep.EnemyTurnStart,
            target,
            _ => [new Hit(new DamageRequest(target, amount, Flags: DamageFlags.Unblockable | DamageFlags.Unpowered))]
        );
    }

    private static StepReader Orbs(params ForecastEffect[] effects)
    {
        return new StepReader(RoundStep.PlayerTurnEndActions, you, _ => effects);
    }

    private static RandomChoice Lightning(int damage)
    {
        return new RandomChoice(
            ledger => ledger.Alive(Side.Enemy).Select(e => e.Id).ToList(),
            target => [new Hit(new DamageRequest(target, damage, Flags: DamageFlags.Unpowered))]
        );
    }
}

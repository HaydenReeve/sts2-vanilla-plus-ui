using System;
using System.Collections.Generic;
using System.Linq;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using Xunit;

namespace VanillaPlusUI.Core.Tests
{
    public class ForecastRunnerTests
    {
        private static readonly CreatureId You = new(1);
        private static readonly CreatureId Ally = new(2);
        private static readonly CreatureId Pet = new(3);
        private static readonly CreatureId EnemyA = new(10);
        private static readonly CreatureId EnemyB = new(11);
        private static readonly CreatureId EnemyC = new(12);

        private static readonly RoundStep[] Round = Enum.GetValues<RoundStep>();

        [Fact]
        public void EveryPlayerTakesTheAttackAfterTheirBlock()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 60, 73, Block: 18),
                new CreatureState(Ally, Side.Player, 77, 111),
                new CreatureState(EnemyA, Side.Enemy, 487, 579),
            ]);

            ForecastResult result = Run(start, [Attack(EnemyA, 17)]);

            Assert.Equal(60, result.For(You).LikeliestHp);
            Assert.False(result.For(You).Uncertain);
            Assert.Equal(60, result.For(Ally).LikeliestHp);
        }

        [Fact]
        public void PoisonIgnoresBlock()
        {
            var start = new Ledger([new CreatureState(EnemyA, Side.Enemy, 20, 22, Block: 10)]);

            Assert.Equal(14, Run(start, [Poison(EnemyA, 6)]).For(EnemyA).LikeliestHp);
        }

        [Fact]
        public void AnEnemyThatDiesToPoisonDoesNotAttack()
        {
            var start = new Ledger([new CreatureState(You, Side.Player, 39, 75), new CreatureState(EnemyA, Side.Enemy, 5, 22)]);

            ForecastResult result = Run(start, [Poison(EnemyA, 6), Attack(EnemyA, 5)]);

            Assert.True(result.For(EnemyA).CertainDeath);
            Assert.Equal(39, result.For(You).LikeliestHp);
        }

        [Fact]
        public void WeakOnTheEnemyLowersItsDamage()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 39, 75),
                new CreatureState(EnemyA, Side.Enemy, 16, 22).WithPowerDelta(FakeStages.Weak, 1),
            ]);

            Assert.Equal(36, Run(start, [Attack(EnemyA, 5)]).For(You).LikeliestHp);
        }

        [Fact]
        public void LightningSplitsItsOddsAcrossTheEnemies()
        {
            var start = new Ledger([Player(), 
                new CreatureState(EnemyA, Side.Enemy, 33, 33),
                new CreatureState(EnemyB, Side.Enemy, 74, 74),
                new CreatureState(EnemyC, Side.Enemy, 3, 22),
            ]);

            ForecastResult result = Run(start, [Orbs(Lightning(3))]);

            CreatureForecast c = result.For(EnemyC);
            Assert.Equal(1d / 3, c.DeathChance, 9);
            Assert.Equal(3, c.LikeliestHp);
            Assert.Equal(1d / 3, result.For(EnemyA).HpChances[30], 9);
        }

        [Fact]
        public void ARandomTargetSkipsEnemiesAnEarlierHitKilled()
        {
            var start = new Ledger([Player(), new CreatureState(EnemyA, Side.Enemy, 3, 20), new CreatureState(EnemyB, Side.Enemy, 50, 50)]);

            ForecastResult result = Run(start, [Orbs(Lightning(3), Lightning(3))]);

            Assert.Equal(0.75, result.For(EnemyA).DeathChance, 9);
            Assert.Equal(0.25, result.For(EnemyB).HpChances[44], 9);
        }

        [Fact]
        public void IdenticalOutcomesMerge()
        {
            var start = new Ledger([Player(), new CreatureState(EnemyA, Side.Enemy, 50, 50), new CreatureState(EnemyB, Side.Enemy, 50, 50)]);

            ForecastResult result = Run(start, [Orbs(Lightning(3), Lightning(3))]);

            Assert.Equal(3, result.Outcomes.Count);
            Assert.Equal(0.5, result.Outcomes.Single(b => b.Ledger[EnemyA].Hp == 47).Probability, 9);
        }

        [Fact]
        public void AKillBeforeTheAttackLowersTheChanceOfTakingDamage()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 39, 75),
                new CreatureState(EnemyA, Side.Enemy, 33, 33),
                new CreatureState(EnemyB, Side.Enemy, 74, 74),
                new CreatureState(EnemyC, Side.Enemy, 3, 22),
            ]);

            CreatureForecast you = Run(start, [Orbs(Lightning(3)), Attack(EnemyC, 5)]).For(You);

            Assert.Equal(34, you.LikeliestHp);
            Assert.Equal(1d / 3, you.HpChances[39], 9);
        }

        [Fact]
        public void TheLowerHpWinsATie()
        {
            var start = new Ledger([Player(), new CreatureState(EnemyA, Side.Enemy, 50, 50), new CreatureState(EnemyB, Side.Enemy, 50, 50)]);

            Assert.Equal(47, Run(start, [Orbs(Lightning(3))]).For(EnemyA).LikeliestHp);
        }

        [Fact]
        public void SlipperyLosesAStackOnEachHitThatLands()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 50, 50),
                new CreatureState(EnemyA, Side.Enemy, 20, 20).WithPowerDelta(FakeStages.Slippery, 1),
            ]);
            var strikes = new StepReader(RoundStep.PlayerTurnEnd, You, _ => [
                new Hit(new DamageRequest(EnemyA, 10, You)),
                new Hit(new DamageRequest(EnemyA, 10, You)),
            ]);
            var slippery = new LambdaReactor((change, ledger) =>
                change is HpLost lost && ledger[lost.Creature].PowerAmount(FakeStages.Slippery) > 0
                    ? [new ChangePower(lost.Creature, FakeStages.Slippery, -1)]
                    : []);

            Assert.Equal(9, Run(start, [strikes], [slippery]).For(EnemyA).LikeliestHp);
        }

        [Fact]
        public void BufferIsSpentByTheHitItCancels()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 30, 30),
                new CreatureState(EnemyA, Side.Enemy, 40, 40).WithPowerDelta(FakeStages.Buffer, 1),
            ]);
            var strikes = new StepReader(RoundStep.PlayerTurnEnd, You, _ => [
                new Hit(new DamageRequest(EnemyA, 6, You)),
                new Hit(new DamageRequest(EnemyA, 6, You)),
            ]);
            var buffer = new LambdaReactor((change, _) =>
                change is HpLossModified { PowerId: FakeStages.Buffer } used ? [new ChangePower(used.Creature, FakeStages.Buffer, -1)] : []);

            Assert.Equal(34, Run(start, [strikes], [buffer]).For(EnemyA).LikeliestHp);
        }

        [Fact]
        public void BlockAPlayerGainsCanBeSharedByAReaction()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 60, 73),
                new CreatureState(Ally, Side.Player, 40, 80),
                new CreatureState(EnemyA, Side.Enemy, 30, 30),
            ]);
            var frost = new StepReader(RoundStep.PlayerTurnEndActions, You, _ => [new GainBlock(You, 6)]);
            var beacon = new LambdaReactor((change, _) =>
                change is BlockGained gained && gained.Creature == You ? [new GainBlock(Ally, gained.Amount / 2)] : []);

            ForecastResult result = Run(start, [frost, Attack(EnemyA, 10)], [beacon]);

            Assert.Equal(56, result.For(You).LikeliestHp);
            Assert.Equal(33, result.For(Ally).LikeliestHp);
        }

        [Fact]
        public void BlockClearsAtItsStep()
        {
            var start = new Ledger([new CreatureState(You, Side.Player, 40, 70, Block: 12), new CreatureState(EnemyA, Side.Enemy, 30, 30)]);
            var clear = new StepReader(RoundStep.PlayerBlockClear, You, _ => [new ClearBlock(You)]);

            ForecastResult result = Run(start, [clear, Attack(EnemyA, 10)]);

            Assert.Equal(40, result.For(You).LikeliestHp);
            Assert.Equal(0, result.Outcomes.Single().Ledger[You].Block);
        }

        [Fact]
        public void ASummonBehindItsOwnerTakesTheUnblockedDamage()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 40, 70, Block: 4),
                new CreatureState(Pet, Side.Player, 7, 7, OwnerId: You).WithPowerDelta(FakeStages.Guard, 1),
                new CreatureState(EnemyA, Side.Enemy, 30, 30),
            ]);

            ForecastResult result = Run(start, [Attack(EnemyA, 15)]);

            Assert.True(result.For(Pet).CertainDeath);
            Assert.Equal(36, result.For(You).LikeliestHp);
        }

        [Fact]
        public void ASummonInFrontTakesTheHitBeforeBlock()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 40, 70, Block: 4),
                new CreatureState(Pet, Side.Player, 5, 5, OwnerId: You).WithPowerDelta(FakeStages.Wall, 1),
                new CreatureState(EnemyA, Side.Enemy, 30, 30),
            ]);

            ForecastResult result = Run(start, [Attack(EnemyA, 12)]);

            Assert.True(result.For(Pet).CertainDeath);
            Assert.Equal(37, result.For(You).LikeliestHp);
        }

        [Fact]
        public void ASummonUsesItsOwnersBlock()
        {
            var start = new Ledger([
                new CreatureState(You, Side.Player, 40, 70, Block: 4),
                new CreatureState(Pet, Side.Player, 7, 7, OwnerId: You),
            ]);
            var hit = new StepReader(RoundStep.EnemyActions, You, _ => [new Hit(new DamageRequest(Pet, 6))]);

            Ledger end = Run(start, [hit]).Outcomes.Single().Ledger;

            Assert.Equal(0, end[You].Block);
            Assert.Equal(5, end[Pet].Hp);
        }

        [Fact]
        public void DoomKillsOutright()
        {
            var start = new Ledger([new CreatureState(EnemyA, Side.Enemy, 20, 30)]);
            var doom = new StepReader(RoundStep.EnemyTurnEnd, EnemyA, _ => [new Kill(EnemyA)]);

            Assert.True(Run(start, [doom]).For(EnemyA).CertainDeath);
        }

        [Fact]
        public void TheRunnerKeepsItsLikeliestBranchesPastItsLimit()
        {
            var start = new Ledger([Player(), 
                new CreatureState(EnemyA, Side.Enemy, 50, 50),
                new CreatureState(EnemyB, Side.Enemy, 50, 50),
                new CreatureState(EnemyC, Side.Enemy, 50, 50),
            ]);
            var coin = new RandomChoice(_ => [EnemyA, EnemyA, EnemyB, EnemyC], t => [new Hit(new DamageRequest(t, 1))]);

            ForecastResult result = Run(start, [Orbs(coin)], maxBranches: 1);

            Assert.True(result.Truncated);
            Assert.Equal(49, result.Outcomes.Single().Ledger[EnemyA].Hp);
            Assert.Equal(0.5, result.Outcomes.Single().Probability, 9);
        }

        [Fact]
        public void AReaderThatFeedsItselfStops()
        {
            var start = new Ledger([new CreatureState(You, Side.Player, 40, 70)]);
            var gain = new StepReader(RoundStep.PlayerTurnEnd, You, _ => [new GainBlock(You, 1)]);
            var echo = new LambdaReactor((change, _) => change is BlockGained ? [new GainBlock(You, 1)] : []);

            Assert.Throws<InvalidOperationException>(() => Run(start, [gain], [echo]));
        }

        [Fact]
        public void EachPlayerEndsTheirTurnBeforeTheNextPlayerStarts()
        {
            var start = new Ledger([new CreatureState(You, Side.Player, 50, 50), new CreatureState(Ally, Side.Player, 50, 50)]);
            var burn = new StepReader(RoundStep.PlayerTurnEndActions, You, _ => [new Hit(new DamageRequest(You, 2))]);
            var sharedFrost = new StepReader(RoundStep.PlayerTurnEndActions, Ally, _ => [new GainBlock(You, 2)]);

            Assert.Equal(48, Run(start, [sharedFrost, burn]).For(You).LikeliestHp);
        }

        private static CreatureState Player() => new(You, Side.Player, 70, 70);

        private static ForecastResult Run(Ledger start, IEnumerable<IEffectReader> readers, IEnumerable<IReactiveReader>? reactors = null, int maxBranches = 4096)
        {
            var runner = new ForecastRunner(new DamageResolver(new FakeStages()), readers.ToList(), (reactors ?? []).ToList(), maxBranches);
            return runner.Run(start, Round);
        }

        /// <summary>An enemy attack that hits every living player, read from the enemy's state when it acts.</summary>
        private static StepReader Attack(CreatureId enemy, int damage) =>
            new(RoundStep.EnemyActions, enemy, ledger =>
                ledger[enemy].IsAlive
                    ? ledger.Alive(Side.Player).Where(p => p.OwnerId is null).Select(p => new Hit(new DamageRequest(p.Id, damage, enemy))).ToList()
                    : []);

        private static StepReader Poison(CreatureId target, int amount) =>
            new(RoundStep.EnemyTurnStart, target, _ => [new Hit(new DamageRequest(target, amount, Flags: DamageFlags.Unblockable | DamageFlags.Unpowered))]);

        private static StepReader Orbs(params ForecastEffect[] effects) => new(RoundStep.PlayerTurnEndActions, You, _ => effects);

        private static RandomChoice Lightning(int damage) =>
            new(
                ledger => ledger.Alive(Side.Enemy).Select(e => e.Id).ToList(),
                target => [new Hit(new DamageRequest(target, damage, Flags: DamageFlags.Unpowered))]);
    }
}

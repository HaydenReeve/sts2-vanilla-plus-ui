using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using CombatForecast.Core.Damage;
using CombatForecast.Core.Ledgers;
using CombatForecast.Core.Odds;
using CombatForecast.Core.Rounds;
using Xunit;

namespace CombatForecast.Core.Tests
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

        private static ImmutableSortedDictionary<string, int> NoPowers =>
            ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal);

        [Fact]
        public void BlockCoversTheHit()
        {
            var start = new Ledger(new[] { new CreatureState(You, Side.Player, 60, 73, block: 18), new CreatureState(EnemyA, Side.Enemy, 487, 579) });

            CreatureForecast you = Run(start, new[] { Attack(EnemyA, 17) }).For(You);

            Assert.Equal(60, you.LikeliestHp);
            Assert.False(you.Uncertain);
        }

        [Fact]
        public void EveryPlayerTakesTheAttack()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(You, Side.Player, 60, 73, block: 18),
                new CreatureState(Ally, Side.Player, 77, 111),
                new CreatureState(EnemyA, Side.Enemy, 487, 579),
            });

            ForecastResult result = Run(start, new[] { Attack(EnemyA, 17) });

            Assert.Equal(60, result.For(You).LikeliestHp);
            Assert.Equal(60, result.For(Ally).LikeliestHp);
        }

        [Fact]
        public void AnEnemyThatDiesToPoisonDoesNotAttack()
        {
            var start = new Ledger(new[] { new CreatureState(You, Side.Player, 39, 75), new CreatureState(EnemyA, Side.Enemy, 5, 22) });

            ForecastResult result = Run(start, new[] { Poison(EnemyA, 6), Attack(EnemyA, 5) });

            Assert.True(result.For(EnemyA).CertainDeath);
            Assert.Equal(39, result.For(You).LikeliestHp);
        }

        [Fact]
        public void WeakOnTheEnemyLowersItsDamage()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(You, Side.Player, 39, 75),
                new CreatureState(EnemyA, Side.Enemy, 16, 22) { Powers = NoPowers.SetItem(FakeStages.Weak, 1) },
            });

            Assert.Equal(36, Run(start, new[] { Attack(EnemyA, 5) }).For(You).LikeliestHp);
        }

        [Fact]
        public void LightningSplitsItsOddsAcrossTheEnemies()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(EnemyA, Side.Enemy, 33, 33),
                new CreatureState(EnemyB, Side.Enemy, 74, 74),
                new CreatureState(EnemyC, Side.Enemy, 3, 22),
            });
            var orb = new StepReader(RoundStep.PlayerOrbsTurnEnd, _ => new[] { Lightning(3) });

            ForecastResult result = Run(start, new[] { orb });

            CreatureForecast c = result.For(EnemyC);
            Assert.Equal(1d / 3, c.DeathChance, 9);
            Assert.Equal(3, c.LikeliestHp);
            Assert.Equal(1d / 3, result.For(EnemyA).HpChances[30], 9);
        }

        [Fact]
        public void ARandomTargetSkipsEnemiesAnEarlierHitKilled()
        {
            var start = new Ledger(new[] { new CreatureState(EnemyA, Side.Enemy, 3, 20), new CreatureState(EnemyB, Side.Enemy, 50, 50) });
            var orbs = new StepReader(RoundStep.PlayerOrbsTurnEnd, _ => new[] { Lightning(3), Lightning(3) });

            ForecastResult result = Run(start, new[] { orbs });

            Assert.Equal(0.75, result.For(EnemyA).DeathChance, 9);
            Assert.Equal(0.25, result.For(EnemyB).HpChances[44], 9);
        }

        [Fact]
        public void AKillBeforeTheAttackLowersTheChanceOfTakingDamage()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(You, Side.Player, 39, 75),
                new CreatureState(EnemyA, Side.Enemy, 33, 33),
                new CreatureState(EnemyB, Side.Enemy, 74, 74),
                new CreatureState(EnemyC, Side.Enemy, 3, 22),
            });
            var orb = new StepReader(RoundStep.PlayerOrbsTurnEnd, _ => new[] { Lightning(3) });

            CreatureForecast you = Run(start, new[] { orb, Attack(EnemyC, 5) }).For(You);

            Assert.Equal(34, you.LikeliestHp);
            Assert.Equal(1d / 3, you.HpChances[39], 9);
        }

        [Fact]
        public void SlipperyLosesAStackOnEachHitThatLands()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(You, Side.Player, 50, 50),
                new CreatureState(EnemyA, Side.Enemy, 20, 20) { Powers = NoPowers.SetItem(FakeStages.Slippery, 1) },
            });
            var strikes = new StepReader(RoundStep.PlayerTurnEnd, _ => new[]
            {
                new Hit(new DamageRequest(EnemyA, 10, You)),
                new Hit(new DamageRequest(EnemyA, 10, You)),
            });
            var slippery = new LambdaReactor((change, ledger) =>
                change is HpLost lost && ledger[lost.Creature].PowerAmount(FakeStages.Slippery) > 0
                    ? new[] { new ChangePower(lost.Creature, FakeStages.Slippery, -1) }
                    : Array.Empty<ForecastEffect>());

            Assert.Equal(9, Run(start, new[] { strikes }, new[] { slippery }).For(EnemyA).LikeliestHp);
        }

        [Fact]
        public void BlockAPlayerGainsCanBeSharedByAReaction()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(You, Side.Player, 60, 73),
                new CreatureState(Ally, Side.Player, 40, 80),
                new CreatureState(EnemyA, Side.Enemy, 30, 30),
            });
            var frost = new StepReader(RoundStep.PlayerOrbsTurnEnd, _ => new[] { new GainBlock(You, 6) });
            var beacon = new LambdaReactor((change, _) =>
                change is BlockGained gained && gained.Creature == You
                    ? new[] { new GainBlock(Ally, gained.Amount / 2) }
                    : Array.Empty<ForecastEffect>());

            ForecastResult result = Run(start, new[] { frost, Attack(EnemyA, 10) }, new[] { beacon });

            Assert.Equal(56, result.For(You).LikeliestHp);
            Assert.Equal(33, result.For(Ally).LikeliestHp);
        }

        [Fact]
        public void ASummonUsesItsOwnersBlockAndTakesTheOwnersUnblockedDamage()
        {
            var start = new Ledger(new[]
            {
                new CreatureState(You, Side.Player, 40, 70, block: 4),
                new CreatureState(Pet, Side.Player, 7, 7, ownerId: You) { Powers = NoPowers.SetItem(FakeStages.Guard, 1) },
                new CreatureState(EnemyA, Side.Enemy, 30, 30),
            });

            ForecastResult result = Run(start, new[] { Attack(EnemyA, 15) });

            Assert.True(result.For(Pet).CertainDeath);
            Assert.Equal(36, result.For(You).LikeliestHp);
        }

        [Fact]
        public void DoomKillsOutright()
        {
            var start = new Ledger(new[] { new CreatureState(EnemyA, Side.Enemy, 20, 30) });
            var doom = new StepReader(RoundStep.EnemyTurnEnd, _ => new[] { new Kill(EnemyA) });

            Assert.True(Run(start, new[] { doom }).For(EnemyA).CertainDeath);
        }

        [Fact]
        public void TheRunnerKeepsOnlyItsLikeliestBranchesPastItsLimit()
        {
            var start = new Ledger(new[] { new CreatureState(EnemyA, Side.Enemy, 50, 50), new CreatureState(EnemyB, Side.Enemy, 50, 50) });
            var orbs = new StepReader(RoundStep.PlayerOrbsTurnEnd, _ => new[] { Lightning(3), Lightning(4) });

            ForecastResult result = Run(start, new[] { orbs }, maxBranches: 2);

            Assert.True(result.Truncated);
            Assert.Equal(2, result.Outcomes.Count);
        }

        private static ForecastResult Run(Ledger start, IEnumerable<IEffectReader> readers, IEnumerable<IReactiveReader>? reactors = null, int maxBranches = 4096)
        {
            var runner = new ForecastRunner(new DamageResolver(new FakeStages()), readers.ToList(), (reactors ?? Enumerable.Empty<IReactiveReader>()).ToList(), maxBranches);
            return runner.Run(start, Round);
        }

        /// <summary>An enemy attack that hits every living player, read from the enemy's state when it acts.</summary>
        private static IEffectReader Attack(CreatureId enemy, int damage) =>
            new StepReader(RoundStep.EnemyActions, ledger =>
                ledger[enemy].IsAlive
                    ? ledger.Alive(Side.Player).Where(p => p.OwnerId is null).Select(p => (ForecastEffect)new Hit(new DamageRequest(p.Id, damage, enemy))).ToList()
                    : Enumerable.Empty<ForecastEffect>());

        private static IEffectReader Poison(CreatureId target, int amount) =>
            new StepReader(RoundStep.EnemyTurnStart, _ => new ForecastEffect[] { new Hit(new DamageRequest(target, amount, Flags: DamageFlags.Unblockable | DamageFlags.Unpowered)) });

        private static ForecastEffect Lightning(int damage) =>
            new RandomChoice(
                ledger => ledger.Alive(Side.Enemy).Select(e => e.Id).ToList(),
                target => new ForecastEffect[] { new Hit(new DamageRequest(target, damage, Flags: DamageFlags.Unpowered)) });
    }
}

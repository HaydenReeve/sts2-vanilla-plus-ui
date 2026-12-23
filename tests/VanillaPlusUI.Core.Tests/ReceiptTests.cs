using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Runs a round over the fakes for one creature's receipt.
/// </summary>
internal static class FakeGameReceipts
{
    /// <summary>
    ///     Runs a round and returns the receipt of <paramref name="creature"/>, after checking that the
    ///     forecast without one comes to the same outcomes.
    /// </summary>
    public static Receipt Receipt(
        this FakeGame game,
        CreatureId creature,
        Ledger start,
        IReadOnlyList<IEffectReader> readers,
        IReadOnlyList<IReactiveReader>? reactors = null,
        int maxBranches = ForecastRunner.MAX_BRANCHES
    )
    {
        ReceiptRecorder recorder = new(creature, game, game);
        ForecastRun run = new ForecastRunner(new DamageResolver(recorder), readers, reactors ?? [], maxBranches).Start(
            start,
            Steps,
            recorder: recorder
        );
        run.Advance(TimeSpan.MaxValue);

        ForecastResult plain = new ForecastRunner(new DamageResolver(game), readers, reactors ?? [], maxBranches).Run(
            start,
            Steps
        );
        Assert.Null(plain.Receipt);
        Assert.Equal(
            plain.Outcomes.Select(o => (o.Ledger, o.Probability)),
            run.Result!.Outcomes.Select(o => (o.Ledger, o.Probability))
        );
        Assert.Equal(
            plain.For(creature).Likeliest.Hp,
            run.Result.Receipt!.Lines.LastOrDefault()?.HpAfter ?? start[creature].Hp
        );
        return run.Result.Receipt;
    }
}

/// <summary>
///     Each receipt line by line, with the numbers worked out by hand from the game's rules.
/// </summary>
public class ReceiptTests
{
    private const string PLATING = "Plating";
    private const string BURN = "Burn";
    private const string DOOM = "Doom";
    private const string REGEN = "Regen";

    private static readonly CreatureId you = new(1);
    private static readonly CreatureId pet = new(3);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);
    private static readonly CreatureId enemyC = new(12);

    private static readonly FakeGame game = new();

    [Fact]
    public void TheRoundReadsInTheOrderTheGameRunsIt()
    {
        Ledger start = new([Player(80, 14, (PLATING, 4)), Enemy(enemyA, 40)]);
        TurnReader plating = new(new PowerRules(new TurnEffects(new PlainStages())).Plating(PLATING, _ => 1), []);

        Receipt receipt = game.Receipt(you, start, [plating, Attack(enemyA, 12, 2), Clear(you), YourPoison(3)]);

        // The attack uses up all 18 block, so none is left to clear.
        Assert.Equal((80, 14), (receipt.Hp, receipt.Block));
        Assert.Equal(
            [
                "BlockGained Plating 4: +0 HP +4 block = 80/18", "Hit ATTACK by 10 12 x2: -6 HP -18 block = 74/0",
                "Hit Poison 3: -3 HP +0 block = 71/0",
            ],
            Text(receipt.Lines)
        );
        Assert.Equal(
            [ReceiptMoment.PlayerTurnEnd, ReceiptMoment.EnemyActions, ReceiptMoment.PlayerTurnStart],
            receipt.Lines.Select(l => l.Moment)
        );
        Assert.Equal([false, false, true], receipt.Lines.Select(l => l.IgnoresBlock));
        Assert.All(receipt.Lines, l => Assert.True(l.Certain));
        Assert.Empty(receipt.Possible);
    }

    [Fact]
    public void EachStepBelongsToItsMoment()
    {
        // The same hit at every step of the round makes one line for each moment, because lines stay in theirs.
        Ledger start = new([Player(80), Enemy(enemyA, 40)]);
        IEffectReader[] readers = [.. Steps.Select(s => new StepReader(s, you, _ => [Strike(you, 1, BURN)]))];

        Assert.Equal(
            [
                (ReceiptMoment.PlayerTurnEnd, 6), (ReceiptMoment.EnemyTurnStart, 3), (ReceiptMoment.EnemyActions, 1),
                (ReceiptMoment.EnemyTurnEnd, 4), (ReceiptMoment.PlayerTurnStart, 4),
            ],
            game.Receipt(you, start, readers).Lines.Select(l => (l.Moment, l.Times))
        );
    }

    [Theory]
    // 8 becomes 12 with Vulnerable, which so adds 4 to each hit.
    [InlineData(8, 0, 0, new[] { 4 }, 12)]
    // 10, 13, 19.5, and 14.625 drop their fractions to 10, 13, 19, and 14.
    [InlineData(10, 3, 1, new[] { 3, 6, -5 }, 14)]
    // 7, 10.5, and 7.875 drop theirs to 7, 10, and 7.
    [InlineData(7, 0, 1, new[] { 3, -3 }, 7)]
    public void TheWholeSharesAddUpToTheDamage(int damage, int strength, int weak, int[] shares, int total)
    {
        Ledger start = new(
            [
                Player(80, 0, (FakeGame.VULNERABLE, 1)),
                Enemy(enemyA, 40, (FakeGame.STRENGTH, strength), (FakeGame.WEAK, weak)),
            ]
        );

        ReceiptLine hit = Assert.Single(game.Receipt(you, start, [Attack(enemyA, damage, 2)]).Lines);

        Assert.Equal(shares, hit.Modifiers.Select(m => m.Share));
        Assert.Equal((2, damage, total), (hit.Times, (int)hit.Unmodified, (int)hit.Amount));
        Assert.Equal(-2 * total, hit.HpChange);
    }

    [Fact]
    public void LeftoverBlockClearsBeforeYourPoison()
    {
        Ledger start = new([Player(80, 30), Enemy(enemyA, 40)]);

        Receipt receipt = game.Receipt(you, start, [Attack(enemyA, 12, 2), Clear(you), YourPoison(3)]);

        Assert.Equal(
            [
                "Hit ATTACK by 10 12 x2: +0 HP -24 block = 80/6", "BlockCleared - 6: +0 HP -6 block = 80/0",
                "Hit Poison 3: -3 HP +0 block = 77/0",
            ],
            Text(receipt.Lines)
        );
    }

    [Fact]
    public void EachModifierShowsTheDamageBeforeAndAfterIt()
    {
        Ledger start = new(
            [Player(80, 0, (FakeGame.VULNERABLE, 2)), Enemy(enemyA, 40, (FakeGame.STRENGTH, 3), (FakeGame.WEAK, 1))]
        );

        ReceiptLine hit = Assert.Single(game.Receipt(you, start, [Attack(enemyA, 10)]).Lines);

        Assert.Equal(
            [
                new Modifier(FakeGame.STRENGTH, enemyA, 10m, 13m), new Modifier(FakeGame.VULNERABLE, you, 13m, 19.5m),
                new Modifier(FakeGame.WEAK, enemyA, 19.5m, 14.625m),
            ],
            hit.Modifiers
        );
        Assert.Equal((10m, 14.625m, -14), (hit.Unmodified, hit.Amount, hit.HpChange));
    }

    [Fact]
    public void ModifiersThatCancelOutBothShow()
    {
        Ledger start = new([Player(80, 0, (FakeGame.SHELL, 3)), Enemy(enemyA, 40, (FakeGame.STRENGTH, 3))]);

        ReceiptLine hit = Assert.Single(game.Receipt(you, start, [Attack(enemyA, 10)]).Lines);

        Assert.Equal(
            [new Modifier(FakeGame.SHELL, you, 10m, 7m), new Modifier(FakeGame.STRENGTH, enemyA, 7m, 10m)],
            hit.Modifiers
        );
    }

    [Fact]
    public void AChangeOutsideTheListenersShowsFirstWithNoSource()
    {
        Ledger start = new([Player(80, 0, (FakeGame.INTANGIBLE, 1)), Enemy(enemyA, 40, (FakeGame.STRENGTH, 3))]);

        Receipt receipt = new FakeGame { Patch = 2m }.Receipt(you, start, [Attack(enemyA, 10)]);

        Assert.Equal(
            [
                new Modifier(null, null, 10m, 12m), new Modifier(FakeGame.STRENGTH, enemyA, 12m, 15m),
                new Modifier(FakeGame.INTANGIBLE, you, 15m, 3m),
            ],
            Assert.Single(receipt.Lines).Modifiers
        );
    }

    [Fact]
    public void BlockShowsWhatChangedIt()
    {
        Ledger start = new([Player(80, 0, (FakeGame.SHADOWMELD, 1)), Enemy(enemyA, 40)]);
        StepReader frost = new(
            RoundStep.PlayerTurnEndActions,
            you,
            _ => [new GainBlock(you, 8, Source: "Frost") { Unmodified = 4m }]
        );

        ReceiptLine gain = Assert.Single(game.Receipt(you, start, [frost]).Lines);

        Assert.Equal((4m, 8m, 8), (gain.Unmodified, gain.Amount, gain.BlockChange));
        Assert.Equal([new Modifier(FakeGame.SHADOWMELD, you, 4m, 8m)], gain.Modifiers);
    }

    [Fact]
    public void AnEnemyThatDiesToPoisonNeverAttacks()
    {
        Ledger start = new([Player(80), Enemy(enemyA, 6)]);
        IEffectReader[] readers = [Poison(enemyA, 6), Attack(enemyA, 12)];

        Assert.Equal(
            ["Hit Poison 6: -6 HP +0 block = 0/0", "Died Poison 0: +0 HP +0 block = 0/0"],
            Text(game.Receipt(enemyA, start, readers).Lines)
        );
        Assert.Empty(game.Receipt(you, start, readers).Lines);
    }

    [Fact]
    public void AKillTakesTheHpThatWasLeft()
    {
        Ledger start = new([Player(80), Enemy(enemyA, 20)]);
        StepReader doom = new(RoundStep.EnemyTurnEnd, enemyA, _ => [new Kill(enemyA, DOOM)]);

        Assert.Equal(
            [
                "Hit Poison 6: -6 HP +0 block = 14/0", "Killed Doom 14: -14 HP +0 block = 0/0",
                "Died Doom 0: +0 HP +0 block = 0/0",
            ],
            Text(game.Receipt(enemyA, start, [Poison(enemyA, 6), doom]).Lines)
        );
    }

    [Fact]
    public void HitsAfterDeathLeaveNoLines()
    {
        Ledger start = new([Player(10), Enemy(enemyA, 40)]);

        Assert.Equal(
            ["Hit ATTACK by 10 12: -10 HP +0 block = 0/0", "Died ATTACK by 10 0: +0 HP +0 block = 0/0"],
            Text(game.Receipt(you, start, [Attack(enemyA, 12, 3), YourPoison(3)]).Lines)
        );
    }

    [Fact]
    public void AFullyBlockedAttackIsStillALine()
    {
        Ledger start = new([Player(80, 50), Enemy(enemyA, 40)]);

        Assert.Equal(
            ["Hit ATTACK by 10 12 x2: +0 HP -24 block = 80/26"],
            Text(game.Receipt(you, start, [Attack(enemyA, 12, 2)]).Lines)
        );
    }

    [Fact]
    public void AHitThatBufferCancelsStandsApartFromTheRest()
    {
        Ledger start = new([Player(80, 0, (FakeGame.BUFFER, 1)), Enemy(enemyA, 40)]);
        LambdaReactor spend = new((change, _) =>
            change is HpLossModified used ? [new ChangePower(used.Creature, used.PowerId, -1)] : []
        );

        Receipt receipt = game.Receipt(you, start, [Attack(enemyA, 12, 3)], [spend]);

        Assert.Equal(
            ["Hit ATTACK by 10 12: +0 HP +0 block = 80/0", "Hit ATTACK by 10 12 x2: -24 HP +0 block = 56/0"],
            Text(receipt.Lines)
        );
        Assert.Equal([new Modifier(FakeGame.BUFFER, you, 12m, 0m)], receipt.Lines[0].HpModifiers);
        Assert.Empty(receipt.Lines[1].HpModifiers);
    }

    [Fact]
    public void AHitASummonTakesShowsOnBothReceipts()
    {
        Ledger start = new(
            [
                Player(80, 5),
                new CreatureState(pet, Side.Player, 30, 30, OwnerId: you).WithPowerDelta(FakeStages.GUARD, 1),
                Enemy(enemyA, 40),
            ]
        );

        ReceiptLine yours = Assert.Single(game.Receipt(you, start, [Attack(enemyA, 12)]).Lines);
        ReceiptLine pets = Assert.Single(game.Receipt(pet, start, [Attack(enemyA, 12)]).Lines);

        Assert.Equal((0, -5, you, pet), (yours.HpChange, yours.BlockChange, yours.AimedAt, yours.TakenBy));
        Assert.Equal((-7, 0, you, null), (pets.HpChange, pets.BlockChange, pets.AimedAt, pets.TakenBy));
        Assert.Equal((12m, 12m), (yours.Amount, pets.Amount));
    }

    [Fact]
    public void ARandomOrbThatProbablyMissesIsListedApart()
    {
        // One Lightning among three enemies leaves each at full HP two times in three.
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 40), Enemy(enemyC, 40)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3)), Poison(enemyA, 5)]);

        ReceiptLine poison = Assert.Single(receipt.Lines);
        Assert.Equal("Hit Poison 5: -5 HP +0 block = 35/0", Text(poison));
        Assert.True(poison.Certain);
        ReceiptLine lightning = Assert.Single(receipt.Possible);
        Assert.Equal((LIGHTNING, -3), (lightning.Source, lightning.HpChange));
        Assert.Equal(1d / 3d, lightning.Chance, 9);
        Assert.Equal(2d / 3d, receipt.Chance, 9);
        Assert.False(receipt.Approximate);
    }

    [Fact]
    public void ARandomOrbInTheLikeliestOutcomeHasItsChance()
    {
        // The two enemies tie, and the bar shows the lower HP.
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 40)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3)), Poison(enemyA, 5)]);

        Assert.Equal(
            ["Hit Lightning 3: -3 HP +0 block = 37/0", "Hit Poison 5: -5 HP +0 block = 32/0"],
            Text(receipt.Lines)
        );
        Assert.Equal([0.5, 1d], receipt.Lines.Select(l => l.Chance));
    }

    [Fact]
    public void TheSameLineTwiceHasTheChanceOfEach()
    {
        // Each Lightning hits two times in three, so both hit 4/9, at least one hits 8/9, and both ties with one.
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 40)]);
        RandomChoice lightning = new(_ => [enemyA, enemyA, enemyB], t => [Strike(t, 3, LIGHTNING)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(lightning, Strike(enemyA, 1, BURN), lightning)]);

        Assert.Equal([LIGHTNING, BURN, LIGHTNING], receipt.Lines.Select(l => l.Source));
        Assert.Equal([0.8889, 1d, 0.4444], receipt.Lines.Select(l => Math.Round(l.Chance, 4)));
    }

    [Fact]
    public void TheReceiptCostsWhatTheIconsShow()
    {
        // Doom takes 6 two times in five, more often than any one of the three ways that Lightning and Burn take 3
        // each. Together those come three times in five, so the icons show them.
        Ledger start = new([Player(80), Enemy(enemyA, 40)]);
        RandomChoice ways = new(
            _ => [new CreatureId(0), new CreatureId(1), new CreatureId(2), new CreatureId(3), new CreatureId(4)],
            way => way.Value switch
            {
                0 => [Strike(enemyA, 3, LIGHTNING), Strike(enemyA, 3, BURN)],
                1 => [Strike(enemyA, 3, BURN), Strike(enemyA, 3, LIGHTNING)],
                2 => [Strike(enemyA, 1, BURN), Strike(enemyA, 3, LIGHTNING), Strike(enemyA, 2, BURN)],
                _ => [Strike(enemyA, 6, DOOM)],
            }
        );

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(ways)]);

        Assert.Equal([LIGHTNING, BURN], receipt.Lines.Select(l => l.Source).Distinct().OrderDescending());
        Assert.Equal((DOOM, 0.4), (receipt.Possible[0].Source, receipt.Possible[0].Chance));
    }

    [Fact]
    public void ACertainLineStaysCertainWhenBranchesAreDropped()
    {
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 40), Enemy(enemyC, 40)]);
        IEffectReader[] readers = [Orbs(Lightning(1), Lightning(2), Lightning(4), Lightning(8)), Poison(enemyA, 5)];

        Receipt receipt = game.Receipt(enemyA, start, readers, maxBranches: 4);

        Assert.True(receipt.Approximate);
        Assert.True(receipt.Lines[^1].Certain);
        Assert.Equal(POISON, receipt.Lines[^1].Source);
    }

    [Fact]
    public void EveryReceiptAddsUp()
    {
        for (int seed = 0; seed < 400; seed++)
        {
            Random random = new(seed);
            (Ledger start, List<IEffectReader> readers) = RandomRound(random, 3 + random.Next(4));

            foreach (CreatureState creature in start.Creatures)
            {
                Receipt receipt = game.Receipt(creature.Id, start, readers, [], random.Next(2) == 0 ? 6 : 512);
                (int hp, int block) = (receipt.Hp, receipt.Block);
                Assert.Equal((creature.Hp, creature.Block), (hp, block));

                foreach (ReceiptLine line in receipt.Lines)
                {
                    hp += line.HpChange;
                    block += line.BlockChange;
                    Assert.Equal((line.HpAfter, line.BlockAfter), (hp, block));
                    Assert.InRange(line.Chance, receipt.Chance - 1e-9, 1d + 1e-9);
                    AssertAddsUp(creature.Id, line);
                }

                IEnumerable<CreatureState> ends = Outcomes(start, readers).Select(o => o[creature.Id]);
                Assert.Contains(ends, end => end.Hp == hp && (hp == 0 || end.Block == block));
            }
        }
    }

    [Fact]
    public void EveryChanceMatchesPlayingOutEachPick()
    {
        for (int seed = 0; seed < 150; seed++)
        {
            Random random = new(seed);
            Picks picks = new();
            (Ledger start, List<IEffectReader> readers) = RandomRound(random, 4, picks);
            CreatureId creature = start.Creatures[random.Next(start.Creatures.Length)].Id;
            picks.Script = null;
            Receipt receipt = game.Receipt(creature, start, readers);

            Dictionary<string, double> chances = new();

            foreach (int[] script in picks.Scripts())
            {
                picks.Begin(script);
                IReadOnlyList<ReceiptLine> lines = One(creature, start, readers);
                foreach (string line in Numbered(lines))
                    chances[line] = chances.GetValueOrDefault(line) + picks.Chance;
            }

            foreach ((string line, ReceiptLine told) in Numbered(receipt.Lines).Zip(receipt.Lines))
                Assert.Equal(chances[line], told.Chance, 9);
        }

        // The HP and block after a line depend on the lines before it, so they aren't part of what repeats.
        static List<string> Numbered(IReadOnlyList<ReceiptLine> lines)
        {
            List<string> texts = lines.Select(l => $"{l.Moment} {l.IgnoresBlock} {Text(l).Split(" = ")[0]}").ToList();
            return texts.Select((t, i) => $"{t} #{texts.Take(i).Count(o => o == t)}").ToList();
        }
    }

    private static IReadOnlyList<ReceiptLine> One(CreatureId creature, Ledger start, List<IEffectReader> readers)
    {
        ReceiptRecorder recorder = new(creature, game, game);
        ForecastRun run = new ForecastRunner(new DamageResolver(recorder), readers, []).Start(
            start,
            Steps,
            recorder: recorder
        );
        run.Advance(TimeSpan.MaxValue);
        return run.Result!.Receipt!.Lines;
    }

    private static IEnumerable<Ledger> Outcomes(Ledger start, List<IEffectReader> readers)
    {
        return new ForecastRunner(new DamageResolver(game), readers, [])
            .Run(start, Steps)
            .Outcomes.Select(o => o.Ledger);
    }

    private static void AssertAddsUp(CreatureId creature, ReceiptLine line)
    {
        decimal amount = line.Unmodified;

        foreach (Modifier modifier in line.Modifiers)
        {
            Assert.Equal(amount, modifier.Before);
            amount = modifier.After;
        }

        Assert.Equal(line.Amount, amount);
        Assert.Equal((int)line.Amount, (int)line.Unmodified + line.Modifiers.Sum(m => m.Share));

        // What a hit costs is its whole damage, unless a summon shares it or it takes the last HP.
        if (line is { Event: ReceiptEvent.Hit, HpAfter: > 0, TakenBy: null } && line.AimedAt == creature)
        {
            int each = (int)line.Amount + line.HpModifiers.Sum(m => m.Share);
            Assert.Equal(line.Times * each, -line.HpChange - line.BlockChange);
        }
    }

    /// <summary>
    ///     Makes a round of random effects at random steps, with <paramref name="picks"/> able to script
    ///     where each random hit lands.
    /// </summary>
    private static (Ledger Start, List<IEffectReader> Readers) RandomRound(
        Random random,
        int effects,
        Picks? picks = null
    )
    {
        string[] powers = [FakeGame.STRENGTH, FakeGame.WEAK, FakeGame.VULNERABLE, FakeGame.SHELL, FakeGame.INTANGIBLE];
        CreatureId[] ids = [you, pet, enemyA, enemyB, enemyC];
        Ledger start = new(
            ids.Select(id =>
                {
                    CreatureState state = new(
                        id,
                        id.Value < 10 ? Side.Player : Side.Enemy,
                        random.Next(1, 30),
                        30,
                        id == pet ? 0 : random.Next(8),
                        id == pet ? you : null
                    );
                    if (id == pet && random.Next(2) == 0)
                        state = state.WithPowerDelta(random.Next(2) == 0 ? FakeStages.GUARD : FakeStages.WALL, 1);

                    return random.Next(2) == 0
                        ? state.WithPowerDelta(powers[random.Next(powers.Length)], random.Next(1, 4))
                        : state;
                }
            )
        );
        List<IEffectReader> readers = [];

        for (int i = 0; i < effects; i++)
        {
            CreatureId target = ids[random.Next(ids.Length)];
            CreatureId dealer = ids[random.Next(ids.Length)];
            int amount = random.Next(1, 12);
            ForecastEffect effect = random.Next(8) switch
            {
                0 => new GainBlock(target, amount, Source: PLATING),
                1 => new Heal(target, amount, REGEN),
                2 => new ClearBlock(target, random.Next(4)),
                3 when random.Next(3) == 0 => new Kill(target, DOOM),
                4 => new Hit(new DamageRequest(target, amount, null, DamageFlags.Unblockable, POISON)),
                5 or 6 => picks?.Lightning(amount) ?? Lightning(amount),
                _ => new Hit(new DamageRequest(target, amount, dealer, DamageFlags.Move, HpLoss.ATTACK)),
            };
            RoundStep step = Steps[random.Next(Steps.Count)];
            int times = effect is RandomChoice ? 1 : random.Next(1, 3);
            readers.Add(new StepReader(step, you, _ => Enumerable.Repeat(effect, times)));
        }

        return (start, readers);
    }

    private static CreatureState Player(int hp, int block = 0, params (string Id, int Amount)[] powers)
    {
        return powers.Aggregate(
            new CreatureState(you, Side.Player, hp, 80, block),
            (state, power) => state.WithPowerDelta(power.Id, power.Amount)
        );
    }

    private static CreatureState Enemy(CreatureId id, int hp, params (string Id, int Amount)[] powers)
    {
        return powers.Aggregate(
            new CreatureState(id, Side.Enemy, hp, 40),
            (state, power) => state.WithPowerDelta(power.Id, power.Amount)
        );
    }

    private static StepReader Clear(CreatureId creature)
    {
        return new StepReader(RoundStep.PlayerBlockClear, creature, _ => [new ClearBlock(creature)]);
    }

    private static StepReader YourPoison(int amount)
    {
        return new StepReader(
            RoundStep.PlayerTurnStart,
            you,
            _ => [new Hit(new DamageRequest(you, amount, Flags: DamageFlags.Unblockable, Source: POISON))]
        );
    }

    private static Hit Strike(CreatureId target, int damage, string source)
    {
        return new Hit(new DamageRequest(target, damage, Source: source));
    }

    private static StepReader Orbs(params ForecastEffect[] orbs)
    {
        return new StepReader(RoundStep.PlayerTurnEndActions, you, _ => orbs);
    }

    private static IEnumerable<string> Text(IEnumerable<ReceiptLine> lines)
    {
        return lines.Select(Text);
    }

    private static string Text(ReceiptLine line)
    {
        string dealer = line.Dealer is
            { } by
            ? $" by {by.Value}"
            : "";
        string times = line.Times > 1 ? $" x{line.Times}" : "";
        return
            $"{line.Event} {line.Source ?? "-"}{dealer} {line.Amount:0.###}{times}: {line.HpChange:+0;-0;+0} HP {line.BlockChange:+0;-0;+0} block = {line.HpAfter}/{line.BlockAfter}";
    }

    /// <summary>
    ///     Random hits that can each be told where to land, so a test can play out every combination.
    /// </summary>
    private sealed class Picks
    {
        private int hits;

        /// <summary>
        ///     Which candidate each hit takes, or <see langword="null"/> to leave them random.
        /// </summary>
        public int[]? Script { get; set; }

        /// <summary>
        ///     The chance of the script played since <see cref="Begin"/>.
        /// </summary>
        public double Chance { get; private set; }

        public void Begin(int[] script)
        {
            Script = script;
            Chance = 1d;
        }

        public RandomChoice Lightning(int damage)
        {
            int hit = hits++;
            return new RandomChoice(
                ledger => Pick(hit, ledger.Alive(Side.Enemy).Select(e => e.Id).ToList()),
                target => [new Hit(new DamageRequest(target, damage, Source: LIGHTNING))]
            );
        }

        /// <summary>Every combination of three candidates.</summary>
        public IEnumerable<int[]> Scripts()
        {
            return Enumerable
                .Range(0, (int)Math.Pow(3, hits))
                .Select(n => Enumerable.Range(0, hits).Select(hit => (n / (int)Math.Pow(3, hit)) % 3).ToArray());
        }

        private List<CreatureId> Pick(int hit, List<CreatureId> candidates)
        {
            if (Script is null)
                return candidates;

            if (candidates.Count == 0)
            {
                // Nothing to pick, so the three scripts that differ here are one.
                Chance /= 3d;
                return candidates;
            }

            Chance = Script[hit] < candidates.Count ? Chance / candidates.Count : 0d;
            return [candidates[Math.Min(Script[hit], candidates.Count - 1)]];
        }
    }

    private sealed class PlainStages : ITurnStages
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

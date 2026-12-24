using System;
using System.Collections.Generic;
using System.Linq;

using Shouldly;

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
        ReceiptRecorder recorder = new([creature], game, game);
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
        Assert.Empty(plain.Receipts);
        Assert.Equal(
            plain.Outcomes.Select(o => (o.Ledger, o.Probability)),
            run.Result!.Outcomes.Select(o => (o.Ledger, o.Probability))
        );
        Receipt receipt = run.Result.Receipts[creature];
        Assert.Equal(plain.For(creature).Likeliest.Hp, receipt.Lines.LastOrDefault()?.HpAfter ?? start[creature].Hp);
        Assert.Equal(plain.For(creature).Likeliest.Loss, receipt.Lines.Sum(l => l.Overkill - l.HpChange));
        return receipt;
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

    private static readonly LambdaReactor spendBuffer = new((change, _) =>
        change is HpLossModified used ? [new ChangePower(used.Creature, used.PowerId, -1)] : []
    );

    [Fact]
    public void TheRoundReadsInTheOrderTheGameRunsIt()
    {
        Ledger start = new([Player(80, 14, (PLATING, 4), (FakeGame.VULNERABLE, 2)), Enemy(enemyA, 40)]);
        TurnReader plating = new(
            new PowerRules(new TurnEffects(new PlainStages())).Plating(PLATING, _ => 1),
            [],
            new Dictionary<CreatureId, IReadOnlyList<string>>()
        );

        Receipt receipt = game.Receipt(you, start, [plating, Attack(enemyA, 8, 2), Clear(you), YourPoison(3)]);

        // The attack uses up all 18 block, so none is left to clear.
        Assert.Equal((80, 14), (receipt.Hp, receipt.Block));
        Assert.Equal(
            [
                "BlockGained Plating 4: +0 HP +4 block = 80/18",
                "Hit ATTACK by 10 8 +4 Vulnerable x2: -6 HP -18 block = 74/0", "Hit Poison 3: -3 HP +0 block = 71/0",
            ],
            Text(receipt.Lines)
        );
        Assert.Equal(
            [ReceiptMoment.PlayerTurnEnd, ReceiptMoment.EnemyActions, ReceiptMoment.PlayerTurnStart],
            receipt.Lines.Select(l => l.Moment)
        );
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
                (ReceiptMoment.PlayerTurnEnd, 7), (ReceiptMoment.EnemyTurnStart, 3), (ReceiptMoment.EnemyActions, 1),
                (ReceiptMoment.EnemyTurnEnd, 4), (ReceiptMoment.PlayerTurnStart, 5),
            ],
            game.Receipt(you, start, readers).Lines.Select(l => (l.Moment, l.Times))
        );
    }

    [Theory]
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
        Assert.Equal((2, damage), (hit.Times, hit.Amount));
        Assert.Equal(-2 * total, hit.HpChange);
    }

    [Fact]
    public void LeftoverBlockClearsBeforeYourPoison()
    {
        Ledger start = new([Player(80, 30), Enemy(enemyA, 40)]);

        Receipt receipt = game.Receipt(you, start, [Attack(enemyA, 12, 2), Clear(you), YourPoison(3)]);

        Assert.Equal(
            [
                "Hit ATTACK by 10 12 x2: +0 HP -24 block = 80/6", "BlockCleared - 0: +0 HP -6 block = 80/0",
                "Hit Poison 3: -3 HP +0 block = 77/0",
            ],
            Text(receipt.Lines)
        );
    }

    [Fact]
    public void ModifiersThatCancelOutBothShow()
    {
        Ledger start = new([Player(80, 0, (FakeGame.SHELL, 3)), Enemy(enemyA, 40, (FakeGame.STRENGTH, 3))]);

        ReceiptLine hit = Assert.Single(game.Receipt(you, start, [Attack(enemyA, 10)]).Lines);

        Assert.Equal([new Modifier(FakeGame.SHELL, -3), new Modifier(FakeGame.STRENGTH, 3)], hit.Modifiers);
    }

    [Fact]
    public void ARunningTotalBelowZeroCountsAsZero()
    {
        Ledger start = new([Player(80, 0, (FakeGame.SHELL, 8)), Enemy(enemyA, 40, (FakeGame.STRENGTH, 5))]);

        ReceiptLine hit = Assert.Single(game.Receipt(you, start, [Attack(enemyA, 5)]).Lines);

        Assert.Equal([new Modifier(FakeGame.SHELL, -5), new Modifier(FakeGame.STRENGTH, 2)], hit.Modifiers);
        Assert.Equal(-2, hit.HpChange);
    }

    [Fact]
    public void AChangeOutsideTheListenersShowsFirstWithNoSource()
    {
        Ledger start = new([Player(80, 0, (FakeGame.INTANGIBLE, 1)), Enemy(enemyA, 40, (FakeGame.STRENGTH, 3))]);

        Receipt receipt = new FakeGame(2m).Receipt(you, start, [Attack(enemyA, 10)]);

        Assert.Equal(
            [new Modifier(null, 2), new Modifier(FakeGame.STRENGTH, 3), new Modifier(FakeGame.INTANGIBLE, -12)],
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

        Assert.Equal((4, 8), (gain.Amount, gain.BlockChange));
        Assert.Equal([new Modifier(FakeGame.SHADOWMELD, 4)], gain.Modifiers);
    }

    [Fact]
    public void AnEnemyThatDiesToPoisonNeverAttacks()
    {
        Ledger start = new([Player(80), Enemy(enemyA, 6)]);
        IEffectReader[] readers = [Poison(enemyA, 6), Attack(enemyA, 12)];

        Assert.Equal(["Hit Poison 6: -6 HP +0 block = 0/0"], Text(game.Receipt(enemyA, start, readers).Lines));
        Assert.Empty(game.Receipt(you, start, readers).Lines);
    }

    [Fact]
    public void AKillTakesTheHpThatWasLeft()
    {
        Ledger start = new([Player(80), Enemy(enemyA, 20)]);
        StepReader doom = new(RoundStep.EnemyTurnEnd, enemyA, _ => [new Kill(enemyA, DOOM)]);

        Assert.Equal(
            ["Hit Poison 6: -6 HP +0 block = 14/0", "Killed Doom 0: -14 HP +0 block = 0/0"],
            Text(game.Receipt(enemyA, start, [Poison(enemyA, 6), doom]).Lines)
        );
    }

    [Fact]
    public void AnAttackThatKillsYouShowsAllItsHits()
    {
        // 4 block and 10 HP take the first hit and 2 of the second. The bar shows 37 more than the block.
        Ledger start = new([Player(10, 4, (FakeGame.VULNERABLE, 1)), Enemy(enemyA, 40), Enemy(enemyB, 40)]);

        Receipt receipt = game.Receipt(you, start, [Attack(enemyA, 8, 3), Attack(enemyB, 4)]);

        Assert.Equal(
            [
                "Hit ATTACK by 10 8 +4 Vulnerable x3: -10 HP -4 block = 0/0",
                "Hit ATTACK by 11 4 +2 Vulnerable: +0 HP +0 block = 0/0",
            ],
            Text(receipt.Lines)
        );
        Assert.Equal([22, 6], receipt.Lines.Select(l => l.Overkill));
        Assert.All(receipt.Lines, l => Assert.True(l.Certain));
    }

    [Fact]
    public void AnAttackIsCertainWhenChanceDecidesWhichHitKills()
    {
        // The orb may shield you, and the attack kills you either way.
        Ledger start = new([Player(10), Enemy(enemyA, 40)]);
        RandomChoice frost = new(_ => [you, enemyA], t => t == you ? [new GainBlock(you, 5, Source: "Frost")] : []);

        Receipt receipt = game.Receipt(you, start, [Orbs(frost), Attack(enemyA, 12, 3)]);

        ReceiptLine attack = Assert.Single(receipt.Lines, l => l.Event == ReceiptEvent.Hit);
        Assert.Equal((3, true), (attack.Times, attack.Certain));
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
    public void AHitForNothingLeavesNoLine()
    {
        // A card such as Doubt acts as the turn ends, and declares no damage.
        Assert.Empty(game.Receipt(you, new Ledger([Player(80)]), [Orbs(Strike(you, 0, "Doubt"))]).Lines);
    }

    [Fact]
    public void AnAttackStaysOneLineWhenBufferCancelsOneHit()
    {
        Ledger start = new([Player(80, 0, (FakeGame.BUFFER, 2)), Enemy(enemyA, 40)]);

        ReceiptLine attack = Assert.Single(game.Receipt(you, start, [Attack(enemyA, 12, 3)], [spendBuffer]).Lines);

        Assert.Equal("Hit ATTACK by 10 12 x3: -12 HP +0 block = 68/0", Text(attack));
        Assert.Equal([new Modifier(FakeGame.BUFFER, -24)], attack.HpModifiers);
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

        Assert.Equal((0, -5), (yours.HpChange, yours.BlockChange));
        Assert.Equal((-7, 0), (pets.HpChange, pets.BlockChange));
        Assert.Equal((12, 12), (yours.Amount, pets.Amount));
    }

    [Theory]
    // 7 of the 12 damage gets past your block. With 4 HP the summon leaves you 3, and with Buffer it cancels all 7.
    [InlineData(4, 0, 3, 0)]
    [InlineData(30, 1, 0, -7)]
    public void AHitThatASummonStandsInForSaysWhereItsDamageWent(int hp, int buffer, int yourLoss, int cancelled)
    {
        CreatureState summon = new CreatureState(pet, Side.Player, hp, 30, OwnerId: you)
            .WithPowerDelta(FakeStages.GUARD, 1)
            .WithPowerDelta(FakeGame.BUFFER, buffer);

        ReceiptLine yours = Assert.Single(
            game.Receipt(you, new Ledger([Player(80, 5), summon, Enemy(enemyA, 40)]), [Attack(enemyA, 12)]).Lines
        );

        Assert.Equal((-yourLoss, -5), (yours.HpChange, yours.BlockChange));
        Assert.Equal(cancelled, yours.HpModifiers.Sum(m => m.Share));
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
    }

    [Fact]
    public void ASecondOrbThatMayHitIsListedApart()
    {
        // The other enemy has 3 HP. The orbs hit this one once three times in four, and twice otherwise.
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 3)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3), Lightning(3)), Poison(enemyA, 5)]);

        Assert.Equal(
            ["Hit Lightning 3: -3 HP +0 block = 37/0", "Hit Poison 5: -5 HP +0 block = 32/0"],
            Text(receipt.Lines)
        );
        Assert.All(receipt.Lines, l => Assert.True(l.Certain));
        Assert.All(receipt.Lines, l => Assert.False(l.HpCertain));
        Assert.All(receipt.Lines, l => Assert.True(l.BlockCertain));
        ReceiptLine second = Assert.Single(receipt.Possible);
        Assert.Equal("Hit Lightning 3: -3 HP +0 block = 34/0", Text(second));
        Assert.Equal(0.25, second.Chance, 9);
    }

    /// <summary>
    ///     The display asks for every creature's receipt, which takes no more of the round than one.
    /// </summary>
    [Fact]
    public void OneForecastWritesTheReceiptOfEveryCreature()
    {
        Ledger start = new([Player(80, 5), Enemy(enemyA, 4), Enemy(enemyB, 40), Enemy(enemyC, 40)]);
        CreatureId[] all = [you, enemyA, enemyB, enemyC];
        List<CreatureId> reads = [];
        StepReader counter = new(
            RoundStep.EnemyTurnEnd,
            you,
            _ =>
            {
                reads.Add(you);
                return [];
            }
        );

        ForecastResult together = Forecast(all);
        int once = reads.Count;

        foreach (CreatureId creature in all)
        {
            reads.Clear();
            Read(Forecast(creature), creature).ShouldBe(Read(together, creature));
            reads.Count.ShouldBe(once);
        }

        ForecastResult Forecast(params CreatureId[] creatures)
        {
            ReceiptRecorder recorder = new(creatures, game, game, true);
            ForecastRun run = new ForecastRunner(
                new DamageResolver(recorder),
                [Orbs(Lightning(3), Lightning(3)), Poison(enemyA, 3), Attack(enemyB, 9, 2), counter],
                []
            ).Start(start, Steps, recorder: recorder);
            run.Advance(TimeSpan.MaxValue);
            return run.Result!;
        }

        static IEnumerable<(string, double)> Read(ForecastResult result, CreatureId creature)
        {
            Receipt receipt = result.Receipts[creature];
            return receipt.Lines.Concat(receipt.Possible).Select(l => (Text(l), Math.Round(l.Chance, 9)));
        }
    }

    /// <summary>
    ///     A hit that lands one time in three is in the worst receipt with that chance, and the Poison
    ///     after it kills.
    /// </summary>
    [Fact]
    public void TheWorstReceiptTellsWhatMayNotHappen()
    {
        // One Lightning hits this enemy one time in three, and the likeliest receipt leaves it out.
        Ledger start = new([Player(80), Enemy(enemyA, 4), Enemy(enemyB, 40), Enemy(enemyC, 40)]);
        ReceiptRecorder recorder = new([enemyA], game, game, true);
        ForecastRun run
            = new ForecastRunner(new DamageResolver(recorder), [Orbs(Lightning(3)), Poison(enemyA, 3)], []).Start(
                start,
                Steps,
                recorder: recorder
            );
        run.Advance(TimeSpan.MaxValue);

        IReadOnlyList<ReceiptLine> lines = run.Result!.Receipts[enemyA].Lines;
        Assert.Equal(["Hit Lightning 3: -3 HP +0 block = 1/0", "Hit Poison 3: -1 HP +0 block = 0/0"], Text(lines));
        Assert.Equal(1d / 3d, lines[0].Chance, 9);
        Assert.True(lines[1].Certain);
        Assert.Equal(2, lines[1].Overkill);
    }

    [Fact]
    public void AnotherAmountFromTheSameCauseIsListedApart()
    {
        // Two times in three the orb leaves the attacker Weak.
        Ledger start = new([Player(80), Enemy(enemyA, 40)]);
        RandomChoice weaken = new(
            _ => [you, enemyA, enemyB],
            t => t == you ? [] : [new ChangePower(enemyA, FakeGame.WEAK, 1)]
        );

        Receipt receipt = game.Receipt(you, start, [Orbs(weaken), Attack(enemyA, 12)]);

        Assert.Equal(["Hit ATTACK by 10 12 -3 Weak: -9 HP +0 block = 71/0"], Text(receipt.Lines));
        Assert.Equal(["Hit ATTACK by 10 12: -12 HP +0 block = 68/0"], Text(receipt.Possible));
        Assert.Equal((2d / 3d, 1d / 3d), (receipt.Lines[0].Chance, receipt.Possible[0].Chance));
    }

    [Fact]
    public void AnAttackerThatAnOrbMayKillHasTheChanceItSurvives()
    {
        // The orb kills the second enemy one time in three.
        Ledger start = new([Player(20), Enemy(enemyA, 40), Enemy(enemyB, 3, (FakeGame.STRENGTH, 2))]);
        IEffectReader[] readers =
        [
            Orbs(new RandomChoice(_ => [enemyA, enemyA, enemyB], t => [Strike(t, 3, LIGHTNING)])),
            Attack(enemyA, 11), Attack(enemyB, 14),
        ];

        Receipt receipt = game.Receipt(you, start, readers);

        Assert.Equal(
            ["Hit ATTACK by 10 11: -11 HP +0 block = 9/0", "Hit ATTACK by 11 14 +2 Strength: -9 HP +0 block = 0/0"],
            Text(receipt.Lines)
        );
        Assert.True(receipt.Lines[0].Certain);
        Assert.Equal(2d / 3d, receipt.Lines[1].Chance, 9);
        Assert.Empty(receipt.Possible);
    }

    [Fact]
    public void AnAttackerThatAnOrbProbablyKillsIsListedApart()
    {
        Ledger start = new([Player(20), Enemy(enemyA, 40), Enemy(enemyB, 3, (FakeGame.STRENGTH, 2))]);
        IEffectReader[] readers =
        [
            Orbs(new RandomChoice(_ => [enemyA, enemyB, enemyB], t => [Strike(t, 3, LIGHTNING)])),
            Attack(enemyA, 11), Attack(enemyB, 14),
        ];

        Receipt receipt = game.Receipt(you, start, readers);

        Assert.Equal(["Hit ATTACK by 10 11: -11 HP +0 block = 9/0"], Text(receipt.Lines));
        Assert.True(receipt.Lines[0].Certain);
        Assert.Equal(["Hit ATTACK by 11 14 +2 Strength: -9 HP +0 block = 0/0"], Text(receipt.Possible));
        Assert.Equal(1d / 3d, receipt.Possible[0].Chance, 9);
    }

    [Fact]
    public void ACertainHitStaysCertainWhenChanceDecidesWhatItCosts()
    {
        // The orb hits one enemy or the other, so the burn finds either 5 block or 2. It hits for 4 every time.
        Ledger start = new([Player(80), Enemy(enemyA, 40) with { Block = 5 }, Enemy(enemyB, 40)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3), Strike(enemyA, 4, BURN))]);

        ReceiptLine burn = Assert.Single(receipt.Lines, l => l.Source == BURN);
        Assert.True(burn.Certain);
    }

    [Fact]
    public void AKillIsAsCertainAsTheDeathWhateverHpWasLeft()
    {
        // The other enemy has 3 HP, so the orbs hit this one once or twice, and Doom kills it either way.
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 3)]);
        StepReader doom = new(RoundStep.EnemyTurnEnd, enemyA, _ => [new Kill(enemyA, DOOM)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3), Lightning(3)), doom]);

        ReceiptLine kill = Assert.Single(receipt.Lines, l => l.Event == ReceiptEvent.Killed);
        Assert.True(kill.Certain);
    }

    [Fact]
    public void BlockThatAlwaysClearsIsCertainHoweverMuchIsLeft()
    {
        // The orb takes 3 of the 8 block, or hits the other enemy.
        Ledger start = new([Player(80), Enemy(enemyA, 40) with { Block = 8 }, Enemy(enemyB, 40)]);
        StepReader clear = new(RoundStep.EnemyBlockClear, enemyA, _ => [new ClearBlock(enemyA)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3)), clear]);

        ReceiptLine cleared = Assert.Single(receipt.Lines, l => l.Event == ReceiptEvent.BlockCleared);
        Assert.True(cleared.Certain);
    }

    [Theory]
    // The orb takes 3 or nothing, so a heal of 5 finds room for 4 or 1, then for 3 or none.
    [InlineData(39)]
    [InlineData(40)]
    public void AHealIsCertainHoweverMuchTheCapStops(int hp)
    {
        Ledger start = new([Player(80), Enemy(enemyA, hp), Enemy(enemyB, 40)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3), new Heal(enemyA, 5, REGEN))]);

        ReceiptLine heal = Assert.Single(receipt.Lines, l => l.Event == ReceiptEvent.Healed);
        Assert.Equal(5, heal.Amount);
        Assert.True(heal.Certain);
    }

    [Fact]
    public void ACertainHitStaysCertainWhenChanceDecidesWhetherBufferCancelsIt()
    {
        // The orb hits one enemy or the other, so the burn finds the Buffer or finds it spent.
        Ledger start = new([Player(80), Enemy(enemyA, 40, (FakeGame.BUFFER, 1)), Enemy(enemyB, 40)]);

        Receipt receipt = game.Receipt(enemyA, start, [Orbs(Lightning(3), Strike(enemyA, 4, BURN))], [spendBuffer]);

        Assert.True(Assert.Single(receipt.Lines, l => l.Source == BURN).Certain);
    }

    [Fact]
    public void ACertainHitStaysCertainWhenChancePutsAnotherBetweenTheTwo()
    {
        // Two burns in a row are one line, and an orb that lands between them makes them two.
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 40), Enemy(enemyC, 40)]);
        StepReader orbs = Orbs(Strike(enemyA, 4, BURN), Lightning(3), Strike(enemyA, 4, BURN));

        Assert.Equal(["Hit Burn 4 x2: -8 HP +0 block = 32/0"], Text(game.Receipt(enemyA, start, [orbs]).Lines));
        Assert.True(game.Receipt(enemyA, start, [orbs]).Lines[0].Certain);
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

    [Theory]
    // Three orbs each give 5 block one time in five, which is likelier than the 8 block of a fourth. The attack
    // costs nothing past either, or kills you past either.
    [InlineData(3)]
    [InlineData(90)]
    public void TheReceiptGivesTheBlockTheBarShows(int attack)
    {
        Ledger start = new([Player(80), Enemy(enemyA, 40)]);
        RandomChoice orb = new(
            _ => [new CreatureId(0), new CreatureId(1), new CreatureId(2), new CreatureId(3), new CreatureId(4)],
            way => [new GainBlock(you, way.Value < 3 ? 5 : 8, Source: way.Value < 3 ? $"Frost {way.Value}" : "Glass")]
        );
        IEffectReader[] readers = [Orbs(orb), Attack(enemyA, attack), Clear(you)];

        HpOutcome shown = Run(start, readers).For(you).Likeliest;
        Receipt receipt = game.Receipt(you, start, readers);

        Assert.Equal(5, shown.BlockArriving);
        Assert.Equal(5, receipt.Lines[0].BlockChange);
    }

    [Fact]
    public void NothingIsCertainOnceBranchesAreDropped()
    {
        Ledger start = new([Player(80), Enemy(enemyA, 40), Enemy(enemyB, 40), Enemy(enemyC, 40)]);
        IEffectReader[] readers = [Orbs(Lightning(1), Lightning(2), Lightning(4), Lightning(8)), Poison(enemyA, 5)];

        ForecastResult bar = new ForecastRunner(new DamageResolver(game), readers, [], 4).Run(start, Steps);
        Receipt receipt = game.Receipt(enemyA, start, readers, maxBranches: 4);

        // Poison acts in every way the forecast kept, which is all it can answer for.
        ReceiptLine poison = receipt.Lines[^1];
        Assert.Equal(POISON, poison.Source);
        Assert.Equal(bar.Outcomes.Sum(o => o.Probability), poison.Chance, 9);
        Assert.Equal((false, false, false), (poison.Certain, poison.HpCertain, poison.BlockCertain));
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
                    // A hit after the death finds the block that has cleared since.
                    block = hp == 0 ? line.BlockAfter : block + line.BlockChange;
                    hp += line.HpChange;
                    Assert.Equal((line.HpAfter, line.BlockAfter), (hp, block));
                    Assert.InRange(line.Chance, 0d, 1d + 1e-9);
                    AssertAddsUp(line, creature);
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

            List<(double Chance, IReadOnlyList<ReceiptLine> Lines)> ways = [];

            foreach (int[] script in picks.Scripts())
            {
                picks.Begin(script);
                IReadOnlyList<ReceiptLine> lines = One(creature, start, readers);
                if (picks.Chance > 0d)
                    ways.Add((picks.Chance, lines));
            }

            for (int i = 0; i < receipt.Lines.Count; i++)
            {
                ReceiptLine line = receipt.Lines[i];
                int needed = TimesOf(Name(line), receipt.Lines.Take(i + 1));
                Assert.Equal(ChanceOfAtLeast(needed, Name(line)), line.Chance, 9);
                (int hp, int block) = After(receipt.Lines, line.Moment);
                Assert.Equal(ways.All(w => After(w.Lines, line.Moment).Hp == hp), line.HpCertain);
                Assert.Equal(ways.All(w => After(w.Lines, line.Moment).Block == block), line.BlockCertain);
            }

            // Whatever another way has more of is listed, with the chance that there is more of it.
            Assert.Equal(
                ways
                    .SelectMany(w => w.Lines.Select(Name))
                    .Distinct()
                    .Select(n => (Name: n, Chance: ChanceOfAtLeast(TimesOf(n, receipt.Lines) + 1, n)))
                    .Where(n => n.Chance > 0d)
                    .Select(n => $"{n.Name} {n.Chance:0.######}")
                    .Order(),
                receipt.Possible.Select(l => $"{Name(l)} {l.Chance:0.######}").Order()
            );

            double ChanceOfAtLeast(int times, string name)
            {
                return ways.Where(w => TimesOf(name, w.Lines) >= times).Sum(w => w.Chance);
            }

            (int Hp, int Block) After(IReadOnlyList<ReceiptLine> lines, ReceiptMoment moment)
            {
                return lines.LastOrDefault(l => l.Moment <= moment) is
                    { } last
                    ? (last.HpAfter, last.BlockAfter)
                    : (receipt.Hp, receipt.Block);
            }
        }

        static int TimesOf(string name, IEnumerable<ReceiptLine> lines)
        {
            return lines.Where(l => Name(l) == name).Sum(l => l.Times);
        }

        // What a line costs depends on the lines before it, so that isn't part of its name.
        static string Name(ReceiptLine line)
        {
            return $"{line.Moment} {Text(line with { Times = 1 }).Split(": ")[0]}";
        }
    }

    private static IReadOnlyList<ReceiptLine> One(CreatureId creature, Ledger start, List<IEffectReader> readers)
    {
        ReceiptRecorder recorder = new([creature], game, game);
        ForecastRun run = new ForecastRunner(new DamageResolver(recorder), readers, []).Start(
            start,
            Steps,
            recorder: recorder
        );
        run.Advance(TimeSpan.MaxValue);
        return run.Result!.Receipts[creature].Lines;
    }

    private static IEnumerable<Ledger> Outcomes(Ledger start, List<IEffectReader> readers)
    {
        return new ForecastRunner(new DamageResolver(game), readers, [])
            .Run(start, Steps)
            .Outcomes.Select(o => o.Ledger);
    }

    private static void AssertAddsUp(ReceiptLine line, CreatureState creature)
    {
        if (line.Event != ReceiptEvent.Hit)
            return;

        int dealt = (line.Times * (line.Amount + line.Modifiers.Sum(m => m.Share)))
            + line.HpModifiers.Sum(m => m.Share);
        int cost = line.Overkill - line.HpChange - line.BlockChange;
        // The summon and its owner can each bear part of a hit on the other.
        bool shared = creature.Id == you || creature.OwnerId == you;
        // After a kill, a hit first takes the HP the creature would still have had.
        bool stood = line.HpAfter == 0 && line.HpChange == 0;
        Assert.InRange(cost, shared || stood ? 0 : dealt, dealt);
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
        string[] powers =
        [
            FakeGame.STRENGTH, FakeGame.WEAK, FakeGame.VULNERABLE, FakeGame.SHELL, FakeGame.INTANGIBLE,
            FakeGame.BUFFER,
        ];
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
        const DamageFlags hpLoss = DamageFlags.Unblockable | DamageFlags.Unpowered;
        return new StepReader(
            RoundStep.PlayerTurnStart,
            you,
            _ => [new Hit(new DamageRequest(you, amount, Flags: hpLoss, Source: POISON))]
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
        string added = string.Concat(line.Modifiers.Select(m => $" {m.Share:+0;-0;+0} {m.Source}"));
        string times = line.Times > 1 ? $" x{line.Times}" : "";
        return
            $"{line.Event} {line.Source ?? "-"}{dealer} {line.Amount}{added}{times}: {line.HpChange:+0;-0;+0} HP {line.BlockChange:+0;-0;+0} block = {line.HpAfter}/{line.BlockAfter}";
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

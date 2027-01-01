using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

using Shouldly;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Each effect's rule, with the expected numbers worked out by hand from the game's rules.
/// </summary>
public class TurnEffectsTests
{
    private const string PLATING = "Plating";
    private const string ASLEEP = "Asleep";
    private const string BEACON = "Beacon";
    private const string HIBERNATE = "Hibernate";
    private const string LOOP = "Loop";
    private const string FROST = "Frost";
    private const string GLASS = "Glass";
    private const string BURN = "Burn";
    private const string DOOM = "Doom";
    private const string SHADOWMELD = "Shadowmeld";
    private const string HIDDEN = "Hidden";
    private const string POWER = "Power";

    private static readonly CreatureId you = new(1);
    private static readonly CreatureId ally = new(2);
    private static readonly CreatureId pet = new(3);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);

    private static readonly IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> none
        = ImmutableDictionary<CreatureId, IReadOnlyList<string>>.Empty;

    private static readonly FakeTurnStages stages = new();
    private static readonly TurnEffects effects = new(stages);
    private static readonly PowerRules powers = new(effects);
    private static readonly OwnedRules owned = new(effects);

    [Fact]
    public void PlatingBlocksTheAttackAndArrivesAsBlockStillToCome()
    {
        // 4 Plating gives 4 block on top of 3, so a 10 attack costs 10 - 7 = 3.
        Ledger start = new([Player(you, 50, 3, (PLATING, 4)), Enemy(enemyA, 30)]);

        CreatureForecast yours = Run(start, [Plating(), Attack(enemyA, 10)]).For(you);

        Assert.Equal(47, yours.Likeliest.Hp);
        Assert.Equal(4, yours.Likeliest.BlockArriving);
    }

    [Fact]
    public void PlayerPlatingDropsAfterItBlocks()
    {
        Ledger end = End(new Ledger([Player(you, 50, 0, (PLATING, 4)), Enemy(enemyA, 30)]), [Plating()]);

        Assert.Equal(4, end[you].Block);
        Assert.Equal(3, end[you].PowerAmount(PLATING));
    }

    [Fact]
    public void EnemyPlatingDropsBeforeItBlocks()
    {
        // In a party of 3 an enemy's Plating drops by 3 as its turn starts, so 12 gives 9 block at its end.
        Ledger end = End(new Ledger([Player(you, 50), Enemy(enemyA, 30, (PLATING, 12))]), [Plating(3)]);

        Assert.Equal(9, end[enemyA].Block);
        Assert.Equal(9, end[enemyA].PowerAmount(PLATING));
    }

    [Fact]
    public void AsleepTakesPlatingAwayOnItsLastTurn()
    {
        TurnReader reader = new([PowerRules.Asleep(ASLEEP, PLATING), .. powers.Plating(PLATING, _ => 1)], [], none);

        Assert.Equal(0, End(Sleeper(1), [reader])[enemyA].Block);
        Assert.Equal(7, End(Sleeper(2), [reader])[enemyA].Block);

        static Ledger Sleeper(int turns)
        {
            return new Ledger([Player(you, 50), Enemy(enemyA, 30, (PLATING, 8), (ASLEEP, turns))]);
        }
    }

    [Fact]
    public void LosingHpWakesASleeperAndItsPlatingGoes()
    {
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30, (PLATING, 8), (ASLEEP, 3))]);

        Ledger end = End(start, [Plating(), Poison(enemyA, 6)], [new SleepReader(ASLEEP, PLATING, true)]);

        Assert.Equal(24, end[enemyA].Hp);
        Assert.Equal(0, end[enemyA].Block);
        Assert.Equal(0, end[enemyA].PowerAmount(ASLEEP));
    }

    [Theory]
    [InlineData(2, 8)]
    [InlineData(1, 0)]
    public void ASlumbererWakesOnceItsStacksRunOut(int slumber, int block)
    {
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30, (PLATING, 9), (ASLEEP, slumber))]);

        Ledger end = End(start, [Plating(), Poison(enemyA, 6)], [new SleepReader(ASLEEP, PLATING, false)]);

        Assert.Equal(block, end[enemyA].Block);
    }

    [Fact]
    public void RegenHealsUpToTheMaximumBeforeTheAttack()
    {
        // 5 Regen takes 48 of 50 to 50, and the 10 attack to 40. The net loss of 8 matches the bar.
        TurnReader regen = Reader(powers.Regen(POWER));
        Ledger start = new([Player(you, 48, 0, (POWER, 5)) with { MaxHp = 50 }, Enemy(enemyA, 30)]);

        ForecastResult result = Run(start, [regen, Attack(enemyA, 10)]);

        Assert.Equal(40, result.For(you).Likeliest.Hp);
        Assert.Equal(8, result.For(you).Likeliest.Loss);
        Assert.Equal(4, result.Outcomes.Single().Ledger[you].PowerAmount(POWER));
    }

    [Fact]
    public void HailstormHitsEveryEnemyOnlyWithEnoughFrost()
    {
        Ledger start = new([Player(you, 50, 0, (POWER, 6)), Enemy(enemyA, 30), Enemy(enemyB, 20)]);

        Ledger ready = End(start, [Reader(powers.Hailstorm(POWER, _ => true))]);
        Ledger notReady = End(start, [Reader(powers.Hailstorm(POWER, _ => false))]);

        Assert.Equal((24, 14), (ready[enemyA].Hp, ready[enemyB].Hp));
        Assert.Equal((30, 20), (notReady[enemyA].Hp, notReady[enemyB].Hp));
    }

    [Fact]
    public void BlockStopsConstrictButNotDemise()
    {
        // 5 Constrict against 3 block costs 2, and 5 Demise costs 5.
        Ledger start = new([Player(you, 50, 3, (POWER, 5)), Enemy(enemyA, 30)]);
        PowerEffect constrict = powers.HurtsAfterTurn(POWER, TurnPoint.AfterEnd);
        PowerEffect demise = powers.HurtsAfterTurn(
            POWER,
            TurnPoint.AfterEnd,
            DamageFlags.Unblockable | DamageFlags.Unpowered
        );

        Assert.Equal(48, End(start, [Reader(constrict)])[you].Hp);
        Assert.Equal(45, End(start, [Reader(demise)])[you].Hp);
    }

    [Fact]
    public void DisintegrationUsesUpBlockBeforeTheAttack()
    {
        // 6 Disintegration takes the 6 block, so all 10 of the attack lands.
        Ledger start = new([Player(you, 50, 6, (POWER, 6)), Enemy(enemyA, 30)]);
        PowerEffect disintegration = powers.HurtsAfterTurn(POWER, TurnPoint.AfterEndLate);

        Assert.Equal(40, Run(start, [Reader(disintegration), Attack(enemyA, 10)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void BlockNextTurnComesAfterBlockClears()
    {
        StepReader clear = new(RoundStep.PlayerBlockClear, you, _ => [new ClearBlock(you)]);
        Ledger start = new([Player(you, 50, 9, (POWER, 7)), Enemy(enemyA, 30)]);

        ForecastResult result = Run(start, [clear, Reader(powers.BlockNextTurn(POWER)), Attack(enemyA, 12)]);

        Assert.Equal(47, result.For(you).Likeliest.Hp);
        Assert.Equal(0, result.For(you).Likeliest.BlockArriving);
        Assert.Equal(7, result.Outcomes.Single().Ledger[you].Block);
        Assert.Equal(0, result.Outcomes.Single().Ledger[you].PowerAmount(POWER));
    }

    [Fact]
    public void ShadowmeldDoublesPlatingButNotNextTurnsBlock()
    {
        // One Shadowmeld doubles 4 Plating to 8, and is gone when the 5 block of next turn arrives: 8 + 5 = 13.
        TurnReader reader = new(
            [.. powers.Plating(PLATING, _ => 1), PowerRules.EndsWithTurn(SHADOWMELD), powers.BlockNextTurn(POWER)],
            [],
            none
        );
        Ledger start = new([Player(you, 50, 0, (PLATING, 4), (SHADOWMELD, 1), (POWER, 5)), Enemy(enemyA, 30)]);

        Assert.Equal(13, End(start, [reader])[you].Block);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 7)]
    public void ALentPowerGoesBackAsTheTurnEnds(bool adds, int left)
    {
        Ledger start = new([Player(you, 50, 0, (POWER, 2), (HIBERNATE, 5)), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Reader(PowerRules.LendsUntilTurnEnds(POWER, HIBERNATE, adds))]);

        Assert.Equal((0, left), (end[you].PowerAmount(POWER), end[you].PowerAmount(HIBERNATE)));
    }

    /// <summary>
    ///     The game goes through everything once as a side's turn ends, so what you take from your ally by
    ///     then still acts. As each player draws their hand it does so again, and the power is gone.
    /// </summary>
    [Theory]
    [InlineData(TurnPoint.AfterEnd, RoundStep.PlayerAfterTurnEnd, 47)]
    [InlineData(TurnPoint.SetUp, RoundStep.PlayerSetUp, 50)]
    [InlineData(TurnPoint.AfterEnd, RoundStep.PlayerTurnEnd, 50)]
    public void APowerRemovedAsTheTurnEndsStillActsOnce(TurnPoint point, RoundStep removed, int hp)
    {
        Ledger start = new([Player(you, 50), Player(ally, 50, 0, (POWER, 3)), Enemy(enemyA, 30)]);
        StepReader takes = new(removed, you, _ => [new ChangePower(ally, POWER, -3) { Removes = true }]);

        Ledger end = End(start, [takes, Reader(powers.HurtsAfterTurn(POWER, point))]);

        Assert.Equal(hp, end[ally].Hp);
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(0, 1)]
    public void ASummonGrowsOrComesBack(int hp, int grown)
    {
        Ledger start = new([Player(you, 50), Summon(hp), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Reader(owned.Summon(RoundStep.PlayerBlockCleared, you, pet, 1, POWER))]);

        Assert.Equal(grown, end[pet].Hp);
    }

    [Fact]
    public void CoolantGivesItsAmountForEachKindOfOrb()
    {
        Ledger start = new([Player(you, 50, 0, (POWER, 2)), Enemy(enemyA, 30)]);

        Assert.Equal(6, End(start, [Reader(powers.Coolant(POWER, _ => 3))])[you].Block);
    }

    [Fact]
    public void CrimsonMantleCostsHpThroughBlockAndThenGivesBlock()
    {
        Ledger end = End(
            new Ledger([Player(you, 50, 4, (POWER, 8)), Enemy(enemyA, 30)]),
            [Reader(powers.CrimsonMantle(POWER, _ => 1m))]
        );

        Assert.Equal((49, 12), (end[you].Hp, end[you].Block));
    }

    [Fact]
    public void InfernoHitsEveryEnemyEachTimeItsOwnerLosesHpInTheirOwnTurn()
    {
        // Burn costs 2 and Inferno's own cost is 1, so 6 Inferno hits twice. The enemy's attack sets nothing off.
        Ledger start = new([Player(you, 50, 0, (POWER, 6)), Enemy(enemyA, 30), Enemy(enemyB, 20)]);

        Ledger end = End(
            start,
            [Hand(0, Burn()), Attack(enemyA, 10), Reader(powers.Inferno(POWER, _ => 1m))],
            [new InfernoReader(POWER, effects)]
        );

        Assert.Equal((37, 18, 8), (end[you].Hp, end[enemyA].Hp, end[enemyB].Hp));
    }

    [Fact]
    public void APowerThatHitsNextTurnHitsAfterTheEnemiesActAndGoes()
    {
        Ledger start = new([Player(you, 50, 0, (POWER, 40)), Enemy(enemyA, 30)]);

        ForecastResult result = Run(start, [Reader(powers.HitsAllNextTurn(POWER)), Attack(enemyA, 10)]);

        Assert.Equal(40, result.For(you).Likeliest.Hp);
        Assert.True(result.For(enemyA).Death?.Certain);
        Assert.Equal(0, result.Outcomes.Single().Ledger[you].PowerAmount(POWER));
    }

    [Fact]
    public void OrichalcumLooksForBlockBeforePlating()
    {
        // With no block, Orichalcum's 6 and Plating's 4 both arrive. With 1 block, only the Plating does.
        TurnReader reader = new(powers.Plating(PLATING, _ => 1), owned.Orichalcum(you, 6m, POWER, "Ready"), none);

        Assert.Equal(10, End(WithBlock(0), [reader])[you].Block);
        Assert.Equal(5, End(WithBlock(1), [reader])[you].Block);

        static Ledger WithBlock(int block)
        {
            return new Ledger([Player(you, 50, block, (PLATING, 4)), Enemy(enemyA, 30)]);
        }
    }

    /// <summary>
    ///     Doom 10 leaves a player on 12 HP alone, and kills one that Constrict has taken to 9.
    /// </summary>
    [Theory]
    [InlineData(DOOM, POWER, 9)]
    [InlineData(POWER, DOOM, 0)]
    public void PowersActInTheOrderTheyWereGained(string first, string second, int hp)
    {
        TurnReader reader = new(
            [.. powers.Doom(DOOM, _ => []), powers.HurtsAfterTurn(POWER, TurnPoint.AfterEnd)],
            [],
            new Dictionary<CreatureId, IReadOnlyList<string>> { [you] = [first, second] }
        );
        Ledger start = new([Player(you, 12, 0, (DOOM, 10), (POWER, 3)), Enemy(enemyA, 30)]);

        Assert.Equal(hp, End(start, [reader])[you].Hp);
    }

    /// <summary>
    ///     A stack wears off on both sides as the enemies' turn ends. Hidden removes the enemy's power
    ///     then, or gives another stack, and yours skips the turn.
    /// </summary>
    [Theory]
    [InlineData(HIDDEN, POWER, true, 0)]
    [InlineData(POWER, HIDDEN, true, 0)]
    [InlineData(HIDDEN, POWER, false, 3)]
    [InlineData(POWER, HIDDEN, false, 3)]
    public void AStackWearsOffAsTheEnemiesTurnEnds(string first, string second, bool gave, int left)
    {
        TurnReader reader = new(
            [PowerRules.WearsOff(POWER, o => o.Id == you), PowerRules.Nemesis(HIDDEN, POWER, _ => gave)],
            [],
            new Dictionary<CreatureId, IReadOnlyList<string>> { [enemyA] = [first, second] }
        );
        Ledger start = new(
            [
                Player(you, 50, 0, (POWER, 3)), Player(ally, 50, 0, (POWER, 3)),
                Enemy(enemyA, 30).WithPowerDelta(POWER, 3).WithPowerDelta(HIDDEN, 1),
            ]
        );

        Ledger end = End(start, [reader]);

        Assert.Equal([3, 2, left], new[] { you, ally, enemyA }.Select(c => end[c].PowerAmount(POWER)));
    }

    /// <summary>
    ///     The ally's summon is doomed too, and falls with the first doomed player.
    /// </summary>
    [Fact]
    public void DoomTakesTheWholeSideAtOnceButNotForASummonAlone()
    {
        TurnReader reader = new(powers.Doom(DOOM, d => [new Heal(enemyA, d.Value)]), [], none);
        CreatureState summon = Summon(6).WithPowerDelta(DOOM, 9);
        CreatureState foe = Enemy(enemyA, 30) with { MaxHp = 50 };

        Ledger both = End(new Ledger([Player(you, 5, 0, (DOOM, 5)), summon, foe]), [reader]);
        Ledger alone = End(new Ledger([Player(you, 6, 0, (DOOM, 5)), summon, foe]), [reader]);

        Assert.Equal((0, 0, 34), (both[you].Hp, both[pet].Hp, both[enemyA].Hp));
        Assert.Equal((6, 6, 30), (alone[you].Hp, alone[pet].Hp, alone[enemyA].Hp));
    }

    [Fact]
    public void ARelicHitsEveryEnemyOrOneAtRandom()
    {
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30), Enemy(enemyB, 20)]);

        Ledger all = End(start, [Reader(owned.HitAll(RoundStep.PlayerTurnEnd, you, 20m, POWER))]);
        ForecastResult one = Run(start, [Reader(owned.HitRandom(RoundStep.PlayerTurnEnd, you, 20m, POWER))]);

        Assert.Equal((10, 0), (all[enemyA].Hp, all[enemyB].Hp));
        Assert.Equal(0.5, one.For(enemyB).ChanceOf(0), 9);
        Assert.Equal(0.5, one.For(enemyA).ChanceOf(10), 9);
    }

    [Fact]
    public void ARelicHitsAnEnemyOnceItStopsHiding()
    {
        // The enemy is hidden at the end of your turn and not at the start of your next: 30 - 4.
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30, (HIDDEN, 1))]);
        StepReader reveal = new(RoundStep.EnemyActions, enemyA, _ => [new ChangePower(enemyA, HIDDEN, -1)]);

        Ledger end = End(
            start,
            [
                Reader(owned.HitAll(RoundStep.PlayerTurnEnd, you, 7m, POWER)), reveal,
                Reader(owned.HitAll(RoundStep.PlayerSetUp, you, 4m, POWER)),
            ]
        );

        Assert.Equal(26, end[enemyA].Hp);
    }

    [Fact]
    public void AnEarlierPassOfAStepIsDoneFirst()
    {
        // The heal is lost at full HP, so it only counts once the relic after it has hurt you: 80 - 10 + 5.
        OwnedEffect heals = new(RoundStep.PlayerSetUp, you, _ => [new Heal(you, 5, POWER)]);
        OwnedEffect hurts = owned.HurtsAfterTurn(RoundStep.PlayerSetUp, you, null, 10m, POWER) with { Pass = -1 };
        Ledger start = new([Player(you, 80), Enemy(enemyA, 30)]);

        Assert.Equal(75, End(start, [new TurnReader([], [heals, hurts], none)])[you].Hp);
    }

    [Fact]
    public void ParryingShieldCountsTheBlockLeftAfterTheTurn()
    {
        // 7 block and 4 Plating make 11, which is at least the 10 it needs. Without the Plating it does nothing.
        TurnReader reader = new(powers.Plating(PLATING, _ => 1), [owned.ParryingShield(you, 10m, 6m, POWER)], none);
        Ledger plated = new([Player(you, 50, 7, (PLATING, 4)), Enemy(enemyA, 30)]);
        Ledger bare = new([Player(you, 50, 7), Enemy(enemyA, 30)]);

        Assert.Equal(24, End(plated, [reader])[enemyA].Hp);
        Assert.Equal(30, End(bare, [reader])[enemyA].Hp);
    }

    [Fact]
    public void AMagicBombGoesWithWhoeverPlantedIt()
    {
        TurnReader bomb = Reader(owned.HurtsAfterTurn(RoundStep.PlayerAfterTurnEnd, you, enemyA, 10m, POWER));
        Ledger start = new([Player(you, 50), Enemy(enemyA, 3), Enemy(enemyB, 20)]);
        StepReader killsPlanter = new(RoundStep.PlayerTurnEnd, you, _ => [new Kill(enemyA)]);

        Assert.Equal(40, End(start, [bomb])[you].Hp);
        Assert.Equal(50, End(start, [killsPlanter, bomb])[you].Hp);
    }

    [Fact]
    public void SandpitKillsItsTargetAndTheirSummonOnItsLastTurn()
    {
        Ledger start = new([Player(you, 50), Summon(6), Enemy(enemyA, 30)]);

        Ledger last = End(start, [Reader(owned.Sandpit(enemyA, 1, [you, pet], POWER))]);
        Ledger early = End(start, [Reader(owned.Sandpit(enemyA, 2, [you, pet], POWER))]);
        Ledger poisoned = End(start, [Poison(enemyA, 30), Reader(owned.Sandpit(enemyA, 1, [you, pet], POWER))]);

        Assert.Equal((0, 0), (last[you].Hp, last[pet].Hp));
        Assert.Equal((50, 6), (early[you].Hp, early[pet].Hp));
        Assert.Equal(50, poisoned[you].Hp);
    }

    [Fact]
    public void RampartGivesItsAlliesBlockAsThePlayersTurnStarts()
    {
        StepReader clear = new(RoundStep.EnemyBlockClear, enemyB, _ => [new ClearBlock(enemyB)]);
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30), Enemy(enemyB, 20)]);

        Assert.Equal(25, End(start, [clear, Reader(owned.Rampart(enemyA, 25m, [enemyB], POWER))])[enemyB].Block);
    }

    [Fact]
    public void FrostBlocksTheAttackOncePerOrbAndTrigger()
    {
        // Two Frost of 2 with 1 Focus give 3 each, and the first triggers twice: 9 block against 10.
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30)]);

        CreatureForecast yours = Run(start, [Orbs(Frost(3, 2), Frost(3)), Attack(enemyA, 10)]).For(you);

        Assert.Equal(49, yours.Likeliest.Hp);
        Assert.Equal(9, yours.Likeliest.BlockArriving);
    }

    [Fact]
    public void PlatingAndFrostFillTheShield()
    {
        // 5 block now, then 4 from Plating and 3 from Frost. Burn uses up 2, so a 24 attack gets 24 - 10 = 14 past it.
        Ledger start = new([Player(you, 50, 5, (PLATING, 4)), Enemy(enemyA, 30)]);

        CreatureForecast yours = Run(start, [Plating(), Orbs(Frost(3)), Hand(0, Burn()), Attack(enemyA, 24)]).For(you);

        yours.Likeliest.BlockArriving.ShouldBe(7);
        yours.Likeliest.Hp.ShouldBe(36);
    }

    [Fact]
    public void HibernateGivesFrostsBlockToEveryPlayer()
    {
        Ledger with = new([Player(you, 50, 0, (HIBERNATE, 1)), Player(ally, 60), Enemy(enemyA, 30)]);
        Ledger without = new([Player(you, 50), Player(ally, 60), Enemy(enemyA, 30)]);

        Ledger shared = End(with, [Orbs(Frost(2), Frost(2))]);
        Ledger alone = End(without, [Orbs(Frost(2), Frost(2))]);

        Assert.Equal((4, 4), (shared[you].Block, shared[ally].Block));
        Assert.Equal((4, 0), (alone[you].Block, alone[ally].Block));
    }

    [Fact]
    public void LightningSplitsItsOddsAndStopsWithTheFight()
    {
        // 3 Lightning kills one of two enemies on 3 HP. The second orb then has one target, so both always die, and
        // the Frost behind them gives nothing because the fight is over.
        Ledger start = new([Player(you, 50), Enemy(enemyA, 3), Enemy(enemyB, 3)]);

        ForecastResult one = Run(start, [Orbs(Bolt(3))]);
        Ledger both = End(start, [Orbs(Bolt(3), Bolt(3), Frost(2))]);

        Assert.Equal(0.5, one.For(enemyA).ChanceOf(0), 9);
        Assert.Equal((0, 0, 0), (both[enemyA].Hp, both[enemyB].Hp, both[you].Block));
    }

    [Fact]
    public void GlassWeakensWithEachTrigger()
    {
        // Glass deals 4, then 3 for its second trigger: 7 to each enemy.
        Orb glass = Glass(4, 2);
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30), Enemy(enemyB, 20)]);

        Ledger end = End(start, [Orbs(glass)]);

        Assert.Equal((23, 13), (end[enemyA].Hp, end[enemyB].Hp));
    }

    [Fact]
    public void DarkAndPlasmaChangeNothingThisRound()
    {
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30)]);

        Orb dark = new("Dark", OrbKind.HitWeakest, 6m, 6m, new FakeOrb());
        Orb plasma = new("Plasma", OrbKind.None, 1m, 0m, new FakeOrb());

        Ledger end = End(start, [Orbs(dark, plasma)]);

        Assert.Equal((50, 0, 30), (end[you].Hp, end[you].Block, end[enemyA].Hp));
    }

    [Fact]
    public void LoopTriggersTheFirstOrbAgainNextTurn()
    {
        // The Glass has triggered once, for 4. Two Loops then trigger it for 3 and 2: 9 in all. The Frost sits out.
        Orb glass = Glass(4);
        Ledger start = new([Player(you, 50, 0, (LOOP, 2)), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Orbs(glass, Frost(2))]);

        Assert.Equal((21, 2), (end[enemyA].Hp, end[you].Block));
    }

    [Fact]
    public void BurnHitsBlockAndRegretDoesNot()
    {
        // 3 block takes the first Burn of 2 and one of the second, which costs 1 HP. Regret then costs 3 for 3 cards.
        HandCard regret = new("Regret", 3m, DamageFlags.Unblockable | DamageFlags.Unpowered | DamageFlags.Move);
        Ledger start = new([Player(you, 50, 3), Enemy(enemyA, 30)]);

        ForecastResult result = Run(start, [Hand(0, Burn(), Burn(), regret), Attack(enemyA, 10)]);

        Assert.Equal(36, result.For(you).Likeliest.Hp);
        Assert.Equal(
            [new HpLoss(BURN, 1), new HpLoss("Regret", 3), new HpLoss(HpLoss.ATTACK, 10)],
            result.For(you).Likeliest.HpLosses
        );
    }

    [Fact]
    public void FrostBlocksBurnBecauseOrbsActFirst()
    {
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30)]);

        Assert.Equal(50, End(start, [Orbs(Frost(2)), Hand(0, Burn())])[you].Hp);
    }

    [Fact]
    public void BurnDoesNothingOnceTheOrbsWinTheFight()
    {
        Ledger start = new([Player(you, 1), Enemy(enemyA, 3)]);

        Assert.Equal(1, End(start, [Orbs(Bolt(3)), Hand(0, Burn())])[you].Hp);
    }

    [Fact]
    public void EachExhaustedCardSetsOffTheOwnersAnswers()
    {
        // Two Ethereal cards go first for 3 block each, then a Burn takes 2 of it and exhausts for 3 more: 7.
        Ledger start = new([Player(you, 50), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Hand(2, Burn() with { Exhausts = true })]);

        Assert.Equal((50, 7), (end[you].Hp, end[you].Block));
    }

    [Fact]
    public void BeaconOfHopeSharesHalfOfEachBlockGain()
    {
        // 5 Plating shares 2.5, which lands as 2. 1 Frost would share a half, which is too little to share.
        Ledger start = new([Player(you, 50, 0, (BEACON, 1), (PLATING, 5)), Player(ally, 60), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Plating(), Orbs(Frost(1))], [Beacon()]);

        Assert.Equal((6, 2), (end[you].Block, end[ally].Block));
    }

    [Fact]
    public void TwoBeaconsShareOnOnceEach()
    {
        // You gain 12 and share 6. Your ally's Beacon shares 3 of that back, and yours is still busy, so it stops.
        Ledger start = new(
            [Player(you, 50, 0, (BEACON, 1), (PLATING, 12)), Player(ally, 60, 0, (BEACON, 1)), Enemy(enemyA, 30)]
        );

        Ledger end = End(start, [Plating()], [Beacon()]);

        Assert.Equal((15, 6), (end[you].Block, end[ally].Block));
    }

    [Fact]
    public void BeaconOfHopeOnlySharesInItsOwnSidesTurn()
    {
        StepReader gain = new(RoundStep.EnemyActions, you, _ => [new GainBlock(you, 10)]);
        Ledger start = new([Player(you, 50, 0, (BEACON, 1)), Player(ally, 60), Enemy(enemyA, 30)]);

        Assert.Equal(0, End(start, [gain], [Beacon()])[ally].Block);
    }

    [Fact]
    public void JuggernautHitsForEveryBlockGain()
    {
        Ledger start = new([Player(you, 50, 0, (POWER, 5)), Enemy(enemyA, 30)]);

        Assert.Equal(20, End(start, [Orbs(Frost(2), Frost(2))], [new JuggernautReader(POWER, effects)])[enemyA].Hp);
    }

    [Fact]
    public void NecroMasteryHitsForTheHpTheSummonLoses()
    {
        // The summon takes 5 of the attack, and 2 Necro Mastery turns that into 10 through 4 block.
        Ledger start = new(
            [
                Player(you, 50, 0, (POWER, 2)), Summon(5).WithPowerDelta(FakeStages.GUARD, 1),
                Enemy(enemyA, 30) with { Block = 4 },
            ]
        );

        Ledger end = End(start, [Attack(enemyA, 8)], [new NecroMasteryReader(POWER, id => id == pet, effects)]);

        Assert.Equal((47, 0, 20), (end[you].Hp, end[pet].Hp, end[enemyA].Hp));
    }

    [Fact]
    public void ThornsAnswerEveryHitAndCanStopTheRest()
    {
        // 3 Thorns against 5 HP kill the attacker on its second hit, so the third never lands.
        Ledger start = new([Player(you, 50, 0, (POWER, 3)), Enemy(enemyA, 5), Enemy(enemyB, 20)]);

        Ledger end = End(start, [Attacks(4, 3)], [Retaliation(POWER, "", "")]);

        Assert.Equal((42, 0, 20), (end[you].Hp, end[enemyA].Hp, end[enemyB].Hp));
    }

    /// <summary>
    ///     Your ally gains 5 block when the attacker is hurt. Thorns hurts it before the attack goes on to
    ///     them, and Flame Barrier once it is over.
    /// </summary>
    [Theory]
    [InlineData(POWER, 45)]
    [InlineData(BURN, 40)]
    public void OnlyThornsAnswersAnAttackBeforeItReachesTheNextPlayer(string power, int hp)
    {
        Ledger start = new([Player(you, 50, 0, (power, 3)), Player(ally, 50), Enemy(enemyA, 30)]);
        StepReader attack = new(
            RoundStep.EnemyActions,
            enemyA,
            _ => [new Hit([.. new[] { you, ally }.Select(p => new DamageRequest(p, 10, enemyA, DamageFlags.Move))])]
        );
        LambdaReactor blocks = new((change, _) =>
            change is HpLost && change.Creature == enemyA ? [new GainBlock(ally, 5)] : []
        );

        ForecastResult result = Run(start, [attack], [Retaliation(POWER, BURN, HIDDEN), blocks]);

        Assert.Equal((hp, 27), (result.For(ally).Likeliest.Hp, result.For(enemyA).Likeliest.Hp));
    }

    [Fact]
    public void ThornsAnswerAHitThatKillsAndFlameBarrierDoesNot()
    {
        Ledger start = new([Player(you, 4, 0, (POWER, 3)), Enemy(enemyA, 30)]);

        Assert.Equal(27, End(start, [Attacks(4, 1)], [Retaliation(POWER, "", "")])[enemyA].Hp);
        Assert.Equal(30, End(start, [Attacks(4, 1)], [Retaliation("", POWER, "")])[enemyA].Hp);
    }

    [Fact]
    public void ThornsAnswerTheHitThatEndsTheFight()
    {
        Ledger start = new([Player(you, 50), Enemy(enemyA, 4, (POWER, 3))]);
        Hit blow = new(new DamageRequest(enemyA, 4, you, DamageFlags.Move, HpLoss.ATTACK));

        Ledger end = End(
            start,
            [new StepReader(RoundStep.PlayerTurnEnd, you, _ => [blow])],
            [Retaliation(POWER, "", "")]
        );

        Assert.Equal((47, 0), (end[you].Hp, end[enemyA].Hp));
    }

    [Fact]
    public void ReflectReturnsWhatWasBlocked()
    {
        // 6 block takes the first 4 and then 2 of the second, so 6 goes back and 2 HP is lost.
        Ledger start = new([Player(you, 50, 6, (POWER, 1)), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Attacks(4, 2)], [Retaliation("", "", POWER)]);

        Assert.Equal((48, 24), (end[you].Hp, end[enemyA].Hp));
    }

    [Fact]
    public void BurnIsNoAttackForThorns()
    {
        Ledger start = new([Player(you, 50, 0, (POWER, 3)), Enemy(enemyA, 30)]);

        Assert.Equal(48, End(start, [Hand(0, Burn())], [Retaliation(POWER, POWER, POWER)])[you].Hp);
    }

    [Fact]
    public void TheGambitKillsOnAnyHpLostToAnAttack()
    {
        Ledger bare = new([Player(you, 50, 3, (POWER, 1)), Enemy(enemyA, 30)]);
        Ledger covered = new([Player(you, 50, 4, (POWER, 1)), Enemy(enemyA, 30)]);

        Assert.Equal(0, End(bare, [Attacks(4, 1)], [new GambitReader(POWER)])[you].Hp);
        Assert.Equal(50, End(covered, [Attacks(4, 1)], [new GambitReader(POWER)])[you].Hp);
    }

    [Fact]
    public void ClayAnswersEachHitThatCostsHp()
    {
        // 3 block takes the first 3 of 4, then two hits land in full: three losses, 3 block kept for each.
        Ledger start = new([Player(you, 50, 3), Enemy(enemyA, 30)]);

        Ledger end = End(start, [Attacks(4, 3)], [new ClayReader(POWER, id => id == you ? 3 : 0)]);

        Assert.Equal((41, 9), (end[you].Hp, end[you].PowerAmount(POWER)));
    }

    [Fact]
    public void ClearingCanKeepSomeBlock()
    {
        StepReader clamp = new(RoundStep.PlayerBlockClear, you, _ => [new ClearBlock(you, 10)]);

        Assert.Equal(10, End(new Ledger([Player(you, 50, 14)]), [clamp])[you].Block);
        Assert.Equal(8, End(new Ledger([Player(you, 50, 8)]), [clamp])[you].Block);
    }

    private static Ledger End(
        Ledger start,
        IEnumerable<IEffectReader> readers,
        IEnumerable<IReactiveReader>? reactors = null
    )
    {
        return Run(start, readers, reactors).Outcomes.Single().Ledger;
    }

    private static CreatureState Player(
        CreatureId id,
        int hp,
        int block = 0,
        params (string Power, int Amount)[] amounts
    )
    {
        return amounts.Aggregate(
            new CreatureState(id, Side.Player, hp, 80, block),
            (state, power) => state.WithPowerDelta(power.Power, power.Amount)
        );
    }

    private static CreatureState Enemy(CreatureId id, int hp, params (string Power, int Amount)[] amounts)
    {
        return amounts.Aggregate(
            new CreatureState(id, Side.Enemy, hp, 80),
            (state, power) => state.WithPowerDelta(power.Power, power.Amount)
        );
    }

    private static CreatureState Summon(int hp)
    {
        return new CreatureState(pet, Side.Player, hp, hp, OwnerId: you);
    }

    private static TurnReader Plating(int enemyDrop = 1)
    {
        return new TurnReader(powers.Plating(PLATING, id => id == you ? 1 : enemyDrop), [], none);
    }

    private static TurnReader Reader(PowerEffect effect)
    {
        return new TurnReader([effect], [], none);
    }

    private static TurnReader Reader(OwnedEffect effect)
    {
        return new TurnReader([], [effect], none);
    }

    private static Orb Frost(int block, int triggers = 1)
    {
        return new Orb(FROST, OrbKind.Block, block, 5m, new FakeOrb(triggers));
    }

    private static Orb Bolt(int damage)
    {
        return new Orb(LIGHTNING, OrbKind.HitRandom, damage, 8m, new FakeOrb());
    }

    private static Orb Glass(int damage, int triggers = 1)
    {
        return new Orb(GLASS, OrbKind.HitAll, damage, 0m, new FakeOrb(triggers));
    }

    private static HeldOrbs Orbs(params Orb[] orbs)
    {
        OrbEffects rules = new(new FakeOrbStages(), effects, HIBERNATE);
        return new HeldOrbs(new OrbRow([.. orbs], 3), new OrbReader(rules, LOOP, _ => false, effects));
    }

    private static HandCard Burn()
    {
        return new HandCard(BURN, 2m, DamageFlags.Unpowered | DamageFlags.Move);
    }

    private static HandReader Hand(int exhausted, params HandCard[] cards)
    {
        Dictionary<CreatureId, Hand> hands = new() { [you] = new Hand(new Lazy<int>(exhausted), cards) };
        return new HandReader(hands, (owner, _) => [effects.Block(owner, 3m, POWER)], effects);
    }

    private static BeaconReader Beacon()
    {
        return new BeaconReader(BEACON, stages, effects);
    }

    private static RetaliationReader Retaliation(string thorns, string flameBarrier, string reflect)
    {
        return new RetaliationReader(thorns, flameBarrier, reflect, effects);
    }

    /// <summary>
    ///     An attack by the first enemy that the game counts as one, unlike a hit without the move flag.
    /// </summary>
    private static StepReader Attacks(int damage, int hits)
    {
        Deferred hit = new(ledger => ledger[enemyA].IsAlive
            ? [new Hit(new DamageRequest(you, damage, enemyA, DamageFlags.Move, HpLoss.ATTACK))]
            : []
        );
        return new StepReader(RoundStep.EnemyActions, enemyA, _ => Enumerable.Repeat(hit, hits));
    }

    /// <summary>
    ///     Gives you a row of orbs before anything happens, and any other player an empty one.
    /// </summary>
    private sealed class HeldOrbs(OrbRow row, OrbReader reader) : IEffectReader
    {
        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            return step != RoundStep.CardPlay ? reader.Read(step, actor, ledger) :
                ledger[actor].Side == Side.Player ? [new ChangeOrbs(actor, actor == you ? row : new OrbRow([], 0))] :
                [];
        }
    }

    /// <summary>
    ///     Shadowmeld doubles block for each of its stacks, nothing can hit a creature that is hidden, and
    ///     the fight continues while an enemy lives.
    /// </summary>
    private sealed class FakeTurnStages : ITurnStages
    {
        public decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger)
        {
            return amount * (decimal)Math.Pow(2d, ledger[target].PowerAmount(SHADOWMELD));
        }

        public bool CanBeHit(CreatureId target, Ledger ledger)
        {
            return ledger[target].PowerAmount(HIDDEN) == 0;
        }

        public bool FightContinues(Ledger ledger)
        {
            return ledger.Alive(Side.Enemy).Any();
        }
    }
}

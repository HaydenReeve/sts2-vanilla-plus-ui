using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class CardReaderTests
{
    private const string CARD = "Card";
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);

    [Fact]
    public void BlockFromACardStopsPartOfTheAttack()
    {
        // 80 - 9 = 71 without the card, and 9 - 5 = 4 gets through with it.
        Ledger start = Fight(80, 50);

        Assert.Equal(71, Play(start, null).For(you).Likeliest.Hp);
        Assert.Equal(76, Play(start, [new CardBlock(you, 5)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void FrailCutsTheBlockACardGives()
    {
        // 5 x 0.75 = 3.75, cut to 3, so 6 of the 9 get through.
        Ledger start = Fight(80, 50, yours: (CardRules.FRAIL, 1));

        Assert.Equal(74, Play(start, [new CardBlock(you, 5)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void ACardThatAppliesFrailCutsTheBlockItGivesNext()
    {
        CardStep[] steps = [new CardPower(you, CardRules.FRAIL, 1), new CardBlock(you, 5)];

        Assert.Equal(74, Play(Fight(80, 50), steps).For(you).Likeliest.Hp);
    }

    [Fact]
    public void EachHitGoesThroughBlockInTurn()
    {
        // 4 block takes the first 5 down to 1, and the other two land whole.
        Ledger start = Fight(80, 50, 4);

        Assert.Equal(39, Play(start, [new CardDamage(enemyA, 5, 3)]).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void StrengthFromACardRaisesTheHitsAfterIt()
    {
        // The first hit is 6, and the second is 6 + 2.
        CardStep[] steps =
        [
            new CardDamage(enemyA, 6), new CardPower(you, CardRules.STRENGTH, 2), new CardDamage(enemyA, 6),
        ];

        Assert.Equal(36, Play(Fight(80, 50), steps).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void LosingStrengthLowersTheEnemysAttack()
    {
        Assert.Equal(77, Play(Fight(80, 50), [new CardPower(enemyA, CardRules.STRENGTH, -6)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void VulnerableFromACardRaisesTheHitsAfterIt()
    {
        // The first hit is 8, and the second is 8 x 1.5 = 12.
        CardStep[] steps =
        [
            new CardDamage(enemyA, 8), new CardPower(enemyA, CardRules.VULNERABLE, 2), new CardDamage(enemyA, 8),
        ];

        Assert.Equal(30, Play(Fight(80, 50), steps).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void WeakFromACardLowersTheAttackAndThenLosesAStack()
    {
        // 9 x 0.75 = 6.75, cut to 6.
        List<Ledger> ends = [];
        ForecastResult result = Play(Fight(80, 50), [new CardPower(enemyA, FakeStages.WEAK, 2)], ends);

        Assert.Equal(74, result.For(you).Likeliest.Hp);
        Assert.Equal(1, Assert.Single(ends)[enemyA].PowerAmount(FakeStages.WEAK));
    }

    [Fact]
    public void PoisonFromACardTicksAndThenLosesAStack()
    {
        List<Ledger> ends = [];
        ForecastResult result = Play(Fight(80, 50), [new CardPower(enemyA, FakeRound.POISON, 5)], ends);

        Assert.Equal(45, result.For(enemyA).Likeliest.Hp);
        Assert.Equal(4, Assert.Single(ends)[enemyA].PowerAmount(FakeRound.POISON));
    }

    [Fact]
    public void AnEnemyTheCardKillsDoesNotAttack()
    {
        // The other enemy still attacks for 9.
        Ledger start = Fight(80, 6, other: 50);

        ForecastResult result = Play(start, [new CardDamage(enemyA, 6)]);

        Assert.True(result.For(enemyA).Death?.Certain);
        Assert.Equal(71, result.For(you).Likeliest.Hp);
    }

    [Fact]
    public void KillingTheLastEnemyEndsTheRound()
    {
        // Your own Poison would tick at the start of your next turn, which never comes.
        Ledger start = Fight(80, 6, yours: (FakeRound.POISON, 5));

        Assert.Equal(80, Play(start, [new CardDamage(enemyA, 6)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void ADeadTargetGainsNoPower()
    {
        Ledger start = Fight(80, 6, other: 50);
        List<Ledger> ends = [];

        Play(start, [new CardDamage(enemyA, 6), new CardPower(enemyA, FakeStages.WEAK, 2)], ends);

        Assert.Equal(0, Assert.Single(ends)[enemyA].PowerAmount(FakeStages.WEAK));
    }

    [Fact]
    public void AnAttackOnEveryEnemyHitsEachOne()
    {
        Ledger start = Fight(80, 50, other: 30);

        ForecastResult result = Play(start, [new CardDamage(CardTarget.EveryEnemy, 4, 2)]);

        Assert.Equal(42, result.For(enemyA).Likeliest.Hp);
        Assert.Equal(22, result.For(enemyB).Likeliest.Hp);
    }

    [Fact]
    public void ARandomAttackSplitsItsOdds()
    {
        // Two hits of 3 leave each enemy whole, hit once, or hit twice at 1, 2, and 1 in 4.
        Ledger start = Fight(80, 50, other: 50);

        CreatureForecast forecast = Play(start, [new CardDamage(CardTarget.RandomEnemy, 3, 2)]).For(enemyA);

        Assert.Equal(0.25, forecast.ChanceOf(50), 6);
        Assert.Equal(0.5, forecast.ChanceOf(47), 6);
        Assert.Equal(0.25, forecast.ChanceOf(44), 6);
    }

    [Fact]
    public void ACardThatKillsItsOwnerStopsThere()
    {
        CardStep[] steps =
        [
            new CardDamage(you, 3, 1, DamageFlags.Unblockable | DamageFlags.Unpowered), new CardDamage(enemyA, 6),
        ];

        ForecastResult result = Play(Fight(3, 50), steps);

        Assert.True(result.For(you).Death?.Certain);
        Assert.Equal(50, result.For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void MaxHpFromACardRaisesTheHpWithIt()
    {
        // 70 + 5 = 75, and the attack takes 9.
        Assert.Equal(66, Play(Fight(70, 50), [new CardMaxHp(you, 5)]).For(you).Likeliest.Hp);
    }

    [Fact]
    public void AHitFromAnotherDealerUsesThatDealersPowers()
    {
        // Your 3 Strength doesn't add to the 6 that the other creature deals.
        Ledger start = Fight(80, 50, other: 30, yours: (CardRules.STRENGTH, 3));

        Assert.Equal(44, Play(start, [new CardDamage(enemyA, 6) { Dealer = enemyB }]).For(enemyA).Likeliest.Hp);
    }

    [Fact]
    public void OnlyWhatTheCardItselfDoesCountsAsFromTheCard()
    {
        // Accuracy adds its 4 to the card's own hit of 6, and not to one from something that answers the card.
        Ledger start = Fight(80, 50, yours: (CardRules.ACCURACY, 4));
        CardDamage hit = new(enemyA, 6);

        Assert.Equal(40, Play(start, [hit]).For(enemyA).Likeliest.Hp);
        Assert.Equal(44, Play(start, [hit with { FromCard = false }]).For(enemyA).Likeliest.Hp);
    }

    /// <summary>
    ///     Your 3 Strength doesn't add to the 2 that a rule deals, and the 9 of the attack come after it.
    /// </summary>
    [Fact]
    public void AHitThatNobodyDealsBelongsToWhatCausesIt()
    {
        Ledger start = Fight(80, 50, yours: (CardRules.STRENGTH, 3));
        CardDamage hit = new(you, 2) { FromCard = false, Source = "Rule" };

        Play(start, [hit])
            .For(you)
            .Likeliest.HpLosses.ShouldBe([new HpLoss("Rule", 2), new HpLoss(HpLoss.ATTACK, 9)], true);
    }

    [Fact]
    public void ACardThatCannotBeReadGivesNoForecast()
    {
        ForecastRun run = Start(Fight(80, 50), new CardPlay(CARD, you, null), []);
        run.Advance(TimeSpan.MaxValue);

        Assert.Equal(CARD, run.NotPreviewed);
        Assert.Equal(Refusal.Unreadable, run.Refused);
        Assert.Null(run.Result);
    }

    /// <summary>
    ///     A fight against one enemy, or two when <paramref name="other"/> gives the second one's HP.
    /// </summary>
    private static Ledger Fight(
        int you,
        int enemy,
        int enemyBlock = 0,
        int? other = null,
        (string Power, int Amount)? yours = null
    )
    {
        List<CreatureState> creatures =
        [
            new(CardReaderTests.you, Side.Player, you, 80), new(enemyA, Side.Enemy, enemy, 50, enemyBlock),
        ];
        if (yours is
            { } power)
            creatures[0] = creatures[0].WithPowerDelta(power.Power, power.Amount);

        if (other is
            { } hp)
            creatures.Add(new CreatureState(enemyB, Side.Enemy, hp, 50));

        return new Ledger(creatures);
    }

    /// <summary>
    ///     Forecasts a round in which every enemy attacks for 9, after a card with
    ///     <paramref name="steps"/> aimed at the first one, or after no card. <paramref name="ends"/>
    ///     collects each way the round ends.
    /// </summary>
    private static ForecastResult Play(Ledger start, IReadOnlyList<CardStep>? steps, List<Ledger>? ends = null)
    {
        ForecastRun run = Start(start, new CardPlay(CARD, you, steps ?? []), ends ?? []);
        run.Advance(TimeSpan.MaxValue);
        return run.Result!;
    }

    private static ForecastRun Start(Ledger start, CardPlay play, List<Ledger> ends)
    {
        List<IEffectReader> readers =
        [
            new CardReader(play, new CardRules(), l => l.Alive(Side.Enemy).Any()), new CardRules(),
        ];
        readers.AddRange(start.Alive(Side.Enemy).Select(e => FakeRound.Attack(e.Id, 9)));
        readers.Add(
            new StepReader(
                FakeRound.Steps[^1],
                you,
                ledger =>
                {
                    ends.Add(ledger);
                    return [];
                }
            )
        );
        return new ForecastRunner(new DamageResolver(new CardRules()), readers, []).Start(start, FakeRound.Steps);
    }

    /// <summary>
    ///     The game's rules for the powers the tests give: Strength adds its amount to damage, Accuracy
    ///     adds its amount to a card's own hits, Vulnerable adds half, Weak and Frail take off a quarter,
    ///     Poison ticks at the start of its owner's turn, and the last three lose a stack after the
    ///     enemies' turn.
    /// </summary>
    private sealed class CardRules : IDamageStages, ICardStages, IEffectReader
    {
        public const string ACCURACY = "Accuracy";
        public const string STRENGTH = "Strength";
        public const string VULNERABLE = "Vulnerable";
        public const string FRAIL = "Frail";

        public int ModifyBlock(CreatureId target, decimal amount, DamageFlags flags, Ledger ledger)
        {
            return (int)(ledger[target].PowerAmount(FRAIL) > 0 ? amount * 0.75m : amount);
        }

        public IReadOnlyList<ForecastEffect> ModifyPower(ChangePower change, bool fromCard, Ledger ledger)
        {
            return [change];
        }

        public decimal ModifyDamage(DamageRequest request, Ledger ledger)
        {
            if (request.Flags.HasFlag(DamageFlags.Unpowered)
                || request.Dealer is not
                    { } dealer)
                return request.Amount;

            decimal amount = request.Amount + ledger[dealer].PowerAmount(STRENGTH);
            if (request.Flags.HasFlag(DamageFlags.Card))
                amount += ledger[dealer].PowerAmount(ACCURACY);

            if (ledger[request.Target].PowerAmount(VULNERABLE) > 0)
                amount *= 1.5m;

            if (ledger[dealer].PowerAmount(FakeStages.WEAK) > 0)
                amount *= 0.75m;

            return Math.Max(0m, Math.Floor(amount));
        }

        public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
        {
            return null;
        }

        public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
        {
            return request.Target;
        }

        public decimal ModifyHpLost(
            DamageRequest request,
            CreatureId receiver,
            decimal amount,
            HpLossPhase phase,
            Ledger ledger,
            out IReadOnlyList<PowerRef> modifiers
        )
        {
            modifiers = [];
            return amount;
        }

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            CreatureState creature = ledger[actor];
            RoundStep turnStart = creature.Side == Side.Enemy ? RoundStep.EnemyTurnStart : RoundStep.PlayerTurnStart;
            int poison = creature.PowerAmount(FakeRound.POISON);

            if (step == turnStart && poison > 0)
            {
                yield return new Hit(
                    new DamageRequest(actor, poison, Flags: DamageFlags.Unblockable | DamageFlags.Unpowered)
                );
                yield return new ChangePower(actor, FakeRound.POISON, -1);
            }

            if (step != RoundStep.EnemyAfterTurnEnd)
                yield break;

            foreach (string power in new[] { FakeStages.WEAK, VULNERABLE, FRAIL })
            {
                if (creature.PowerAmount(power) > 0)
                    yield return new ChangePower(actor, power, -1);
            }
        }
    }
}

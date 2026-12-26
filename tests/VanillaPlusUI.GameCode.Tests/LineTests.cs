using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     The line beside a health bar: which terms it has, that they add up, and where each part goes.
/// </summary>
public class LineTests
{
    private const string PLATING = "POWER.PLATING_POWER";
    private const string POISON = "POWER.POISON_POWER";
    private const string STRENGTH = "POWER.STRENGTH_POWER";
    private const string VULNERABLE = "POWER.VULNERABLE_POWER";
    private const string WEAK = "POWER.WEAK_POWER";
    private const string DEFEND = "CARD.DEFEND_IRONCLAD";
    private const string BURN = "CARD.BURN";

    /// <summary>
    ///     80 HP and 14 block, 4 Plating, an attack of 8x2 on a Vulnerable player, and 3 Poison.
    /// </summary>
    private static readonly ReceiptLine[] mixed =
    [
        Gain(PLATING, 4), Hit(HpLoss.ATTACK, 8, 18, 6, 2, new Modifier(VULNERABLE, 4)), Cleared(0),
        Hit(POISON, 3, 0, 3),
    ];

    /// <summary>
    ///     A round with block, an attack, a modifier, and Poison has a term for each, and they give the
    ///     loss.
    /// </summary>
    [Fact]
    public void EveryCauseIsATermAndTheyAddUp()
    {
        Assert.Equal("14 +4 Plating -16 ATTACK -8 Vulnerable -3 Poison = -9", Text(14, mixed));
    }

    /// <summary>
    ///     A hovered card's block joins the block that the creature has, and has no term.
    /// </summary>
    [Fact]
    public void TheBlockOfAHoveredCardIsInTheShield()
    {
        ReceiptLine[] lines =
        [
            Gain(DEFEND, 5), Gain(PLATING, 4), Hit(HpLoss.ATTACK, 8, 23, 1, 2, new Modifier(VULNERABLE, 4)),
            Cleared(0), Hit(POISON, 3, 0, 3),
        ];

        Assert.Equal("19 +4 Plating -16 ATTACK -8 Vulnerable -3 Poison = -4", Text(14, lines, DEFEND));
    }

    /// <summary>
    ///     Poison goes past block, so an attack that block stops says nothing about the loss.
    /// </summary>
    [Fact]
    public void AnAttackThatBlockStopsHasNoTermAndNeitherHasTheBlock()
    {
        // The shield says 30, and it isn't part of the sum: Poison goes past any block.
        ReceiptLine[] lines = [Gain(PLATING, 4), Hit(HpLoss.ATTACK, 12, 24, 0, 2), Cleared(10), Hit(POISON, 3, 0, 3)];

        Assert.Equal("(30) -3 Poison = -3", Text(30, lines));
    }

    /// <summary>
    ///     A hit that costs only block still made a later one cost HP.
    /// </summary>
    [Fact]
    public void AStoppedHitThatUsedUpTheBlockIsATerm()
    {
        // Burn costs no HP itself, but without it the block would have held 2 more of the attack.
        ReceiptLine[] lines = [Hit(BURN, 2, 2, 0), Hit(HpLoss.ATTACK, 20, 12, 8), Cleared(0)];

        Assert.Equal("14 -20 ATTACK -2 Burn = -8", Text(14, lines));
    }

    /// <summary>
    ///     Weak has a term of its own, and the enemy's Strength is part of its attack.
    /// </summary>
    [Fact]
    public void OnlyDebuffsStandApartFromTheirAttack()
    {
        ReceiptLine[] lines = [Hit(HpLoss.ATTACK, 12, 5, 7, 1, new Modifier(STRENGTH, 4), new Modifier(WEAK, -4))];

        Assert.Equal("5 -16 ATTACK +4 Weak = -7", Text(5, lines));
    }

    /// <summary>
    ///     An attack that may not land stays apart from the one that is sure to.
    /// </summary>
    [Fact]
    public void AnAttackInDoubtIsATermOfItsOwn()
    {
        ReceiptLine[] lines =
        [
            Hit(HpLoss.ATTACK, 11, 0, 11), Hit(HpLoss.ATTACK, 16, 0, 9) with { Overkill = 7, Chance = 0.64 },
        ];

        Assert.Equal("(0) -11 ATTACK -16? ATTACK = -27", Text(0, lines));
    }

    /// <summary>
    ///     A loss that the parts of a hit can't explain is shown whole.
    /// </summary>
    [Fact]
    public void WhatPiecesDoNotAddUpToIsShownAsWhatItCost()
    {
        // Something took half of the hit after block, so the damage and its modifier say too much.
        ReceiptLine[] lines = [Hit(HpLoss.ATTACK, 16, 5, 10, 1, new Modifier(VULNERABLE, 8))];

        Assert.Equal("5 -15 ATTACK = -10", Text(5, lines));
    }

    /// <summary>HP regained is a term above zero.</summary>
    [Fact]
    public void HealingIsATerm()
    {
        ReceiptLine[] lines =
        [
            new(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.Healed, "POWER.REGEN_POWER", 4) { HpChange = 4 },
            Hit(HpLoss.ATTACK, 10, 0, 10),
        ];

        Assert.Equal("(0) -10 ATTACK +4 Regen = -6", Text(0, lines));
    }

    /// <summary>
    ///     Two lines with the same terms are equal, so nothing is drawn again.
    /// </summary>
    [Fact]
    public void ALineThatSaysTheSameIsTheSame()
    {
        LineText first = Line(-9);

        Assert.Equal(first, Line(-9));
        Assert.Equal(first.GetHashCode(), Line(-9).GetHashCode());
        Assert.NotEqual(first, Line(-8));

        static LineText Line(int poison)
        {
            return new LineText(
                [(new Term(POISON, poison), Change.None)],
                9,
                Change.None,
                false,
                new HeartState(1f, 0.9f, 0.9f, 0.1f)
            );
        }
    }

    /// <summary>
    ///     A heart with no sum before it starts close to the bar, and past the shield when there is one.
    /// </summary>
    [Theory]
    [InlineData(false, 13f)]
    [InlineData(true, 44f)]
    public void AHeartWithNoEqualsSignTakesItsPlace(bool hasShield, float slot)
    {
        LineLayout line = LineLayout.Of([], new ResultWidth(38f, 10f, false), hasShield, 1000f, LineSize.Beside);

        line.Slot.ShouldBe(slot);
        line.Number.ShouldBe(slot + ((line.SlotWidth - 38f) / 2f), 0.001f);
    }

    /// <summary>
    ///     With room beside the bar, the terms, the equals sign, and the heart share a row.
    /// </summary>
    [Fact]
    public void ALineWithRoomIsOneRow()
    {
        LineLayout line = LineLayout.Of(
            [new TermWidth(34f, 20f, 0f), new TermWidth(36f, 30f, 0f)],
            new ResultWidth(26f, 0f),
            true,
            1000f,
            LineSize.Beside
        );

        // A number tucks under its icon's lower right corner, and a wide one starts further left.
        Assert.Equal([new TermPlace(38f, 58f, 79f), new TermPlace(86f, 101.12f, 132.12f)], line.Terms, Close);
        Assert.Equal((0f, 139.12f, 156.12f), (line.TermsUp, line.EqualsSign, line.Slot));
        Assert.Equal(line.Slot + ((line.SlotWidth - 26f) / 2f), line.Number, 3);
        Assert.Equal((46.8f, 38f), (MathF.Round(line.SlotWidth, 1), line.SlotHeight));
    }

    /// <summary>
    ///     Too little room sends the terms above, and the result takes their place.
    /// </summary>
    [Fact]
    public void ALineWithNoRoomPutsItsTermsAbove()
    {
        TermWidth[] terms = [new(34f, 20f, 0f), new(36f, 30f, 0f)];
        ResultWidth result = new(26f, 0f);
        float whole = LineLayout.Of(terms, result, false, 1000f, LineSize.Beside).Slot + ((38f * 85f) / 69f);

        Assert.Equal(0f, LineLayout.Of(terms, result, false, whole + 0.01f, LineSize.Beside).TermsUp);
        LineLayout above = LineLayout.Of(terms, result, false, whole - 0.01f, LineSize.Beside);

        Assert.Equal((42f, 0f, 7f, 24f), (above.TermsUp, above.ResultUp, above.EqualsSign, above.Slot));
        Assert.Equal(7f, above.Terms[0].Icon);
    }

    /// <summary>
    ///     The next bar is closer than the heart is wide, as when four enemies stand together.
    /// </summary>
    [Fact]
    public void ALineBesideACloseNeighbourGoesAboveAndEndsBeforeIt()
    {
        TermWidth[] terms = [new(34f, 20f, 0f)];
        LineLayout line = LineLayout.Of(terms, new ResultWidth(26f, 0f), false, 20f, LineSize.Beside);

        Assert.Equal((56f, 56f), (line.TermsUp, line.ResultUp));
        Assert.Equal(20f, line.Slot + line.SlotWidth, 3);
        Assert.Equal(line.TermsEnd, line.Terms[0].Number + 20f, 3);
        Assert.InRange(line.EqualsSign, line.TermsEnd, line.Slot);
    }

    /// <summary>
    ///     The heart grows until a number of three digits fits in it.
    /// </summary>
    [Fact]
    public void ALossOfThreeDigitsWidensTheHeart()
    {
        LineLayout line = LineLayout.Of([], new ResultWidth(60f, 0f), false, 1000f, LineSize.Beside);

        Assert.True(line.SlotHeight > 38f);
        Assert.Equal(60f - 0.76f, line.SlotWidth, 2);
    }

    /// <summary>
    ///     Makes rounds at random out of what can hurt a creature, block for it, or change a hit, and adds
    ///     up the worst way each can go for everyone in it.
    /// </summary>
    [GameFact]
    public void TheLineOfEveryRoundIsATrueSum()
    {
        Type[] powers =
        [
            typeof(PlatingPower), typeof(PoisonPower), typeof(VulnerablePower), typeof(WeakPower),
            typeof(BufferPower), typeof(RegenPower), typeof(ConstrictPower), typeof(DoomPower), typeof(ThornsPower),
            typeof(IntangiblePower),
        ];
        int count = 0;

        for (int seed = 0; seed < 300; seed++)
        {
            Random random = new(seed);
            using Fight fight = new(2, random.Next(1, 15), random.Next(1, 3));

            foreach (Creature creature in (Creature[])[fight.You, .. fight.Others, .. fight.Enemies])
            {
                Fight.SetHp(creature, random.Next(1, 40), 80);
                creature.GainBlockInternal(random.Next(0, 2) * random.Next(1, 20));
                foreach (Type power in powers.Where(_ => random.Next(0, 4) == 0))
                    fight.Give(creature, power, random.Next(1, 9));
            }

            if (random.Next(0, 2) == 0)
                fight.Add(PileType.Hand, typeof(Burn));
            if (random.Next(0, 2) == 0)
                fight.AddOrb(typeof(LightningOrb), 3);

            ForecastResult result = fight.Forecast()!;

            foreach (Creature creature in (Creature[])[fight.You, .. fight.Others, .. fight.Enemies])
            {
                Receipt worst = result.Receipts[CreatureMap.IdOf(creature)];
                Sum sum = Sum.Of(worst, null, PowerKeys.Of<PoisonPower>(), Art.StandsApart);
                int terms = sum.Terms.Sum(t => t.Amount);

                Assert.True(
                    terms == -sum.Loss || terms + sum.Block == -sum.Loss,
                    $"{seed}: {string.Join("; ", worst.Lines.Select(RealRound.Text))} gave {sum}"
                );
                CreatureForecast forecast = result.For(CreatureMap.IdOf(creature));
                Assert.Equal(forecast.Outcomes.Max(o => o.Loss) > 0, sum.Loss > 0);

                if (TipText.Of(forecast, worst, creature.CurrentHp, null)?.Moments is [.., { } last])
                {
                    Assert.Equal(forecast.WorstHp, last.Hp);
                    Assert.Equal(sum.Loss, (creature.CurrentHp - last.Hp) + last.Missing);
                }

                count += sum.Loss > 0 ? 1 : 0;
            }
        }

        Assert.InRange(count, 500, int.MaxValue);
    }

    private static bool Close(TermPlace first, TermPlace second)
    {
        return MathF.Abs(first.Icon - second.Icon) < 0.01f
            && MathF.Abs(first.Number - second.Number) < 0.01f
            && MathF.Abs(first.Mark - second.Mark) < 0.01f;
    }

    /// <summary>
    ///     Writes the sum of <paramref name="lines"/> after checking that it is true. The block is in
    ///     brackets when it isn't part of it.
    /// </summary>
    private static string Text(int block, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        Sum sum = Sum.Of(new Receipt(80, block, lines), card, POISON, s => s is VULNERABLE or WEAK);
        int terms = sum.Terms.Sum(t => t.Amount);
        bool blockCounts = sum.Block + terms == -sum.Loss && sum.Block > 0;
        Assert.True(blockCounts || terms == -sum.Loss, $"{sum.Block} and {terms} don't make {-sum.Loss}");
        return string.Join(
            " ",
            [
                blockCounts ? $"{sum.Block}" : $"({sum.Block})",
                .. sum.Terms.Select(t => $"{t.Amount:+0;-0}{(t.InDoubt ? "?" : "")} {Name(t.Source!)}"),
                $"= -{sum.Loss}",
            ]
        );
    }

    private static string Name(string source)
    {
        string name = source.Split('.')[^1].Split('_')[0];
        return source == HpLoss.ATTACK ? source : $"{name[0]}{name[1..].ToLowerInvariant()}";
    }

    private static ReceiptLine Gain(string source, int block)
    {
        return new ReceiptLine(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.BlockGained, source, block)
        {
            BlockChange = block,
        };
    }

    private static ReceiptLine Cleared(int block)
    {
        return new ReceiptLine(ReceiptMoment.PlayerTurnStart, ReceiptEvent.BlockCleared, null, 0)
        {
            BlockChange = -block,
        };
    }

    /// <summary>
    ///     A hit of <paramref name="amount"/> before its modifiers, <paramref name="times"/> over, that
    ///     cost <paramref name="block"/> and <paramref name="hp"/> in all.
    /// </summary>
    private static ReceiptLine Hit(
        string source,
        int amount,
        int block,
        int hp,
        int times = 1,
        params Modifier[] modifiers
    )
    {
        return new ReceiptLine(ReceiptMoment.EnemyActions, ReceiptEvent.Hit, source, amount)
        {
            BlockChange = -block, HpChange = -hp, Times = times, Modifiers = modifiers,
        };
    }
}

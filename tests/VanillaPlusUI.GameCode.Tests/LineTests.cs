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
    private const string THORNS = "POWER.THORNS_POWER";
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

    /// <summary>
    ///     When block stops every hit, the line ends in the block left after the last one. Block that
    ///     comes later doesn't count, and a hovered card's is in the shield already.
    /// </summary>
    [Fact]
    public void ARoundThatBlockStopsEndsInTheBlockLeft()
    {
        ReceiptLine burn = Hit(BURN, 2, 6, 0, 3);
        ReceiptLine attack = Hit(HpLoss.ATTACK, 8, 12, 0, 1, new Modifier(VULNERABLE, 4));

        Blocked(8, [burn, Cleared(2)]).ShouldBe("8 -6 Burn = 2");
        Blocked(8, [Gain(PLATING, 4), burn]).ShouldBe("8 +4 Plating -6 Burn = 6");
        Blocked(8, [burn, Gain(PLATING, 4), Cleared(6)]).ShouldBe("8 -6 Burn = 2");
        Blocked(8, [Gain(DEFEND, 5), burn, Gain(PLATING, 5), attack], DEFEND)
            .ShouldBe("13 +5 Plating -8 ATTACK -4 Vulnerable -6 Burn = 0");
        Blocked(8, [burn with { Chance = 0.5 }]).ShouldBe("8 -6? Burn = 2");
        // The card hits first, and its own block comes after what hits you back.
        Blocked(5, [Hit(THORNS, 2, 2, 0), Gain(DEFEND, 8)], DEFEND).ShouldBe("13 -2 Thorns = 11");
    }

    /// <summary>
    ///     A hit that a summon or Buffer takes the rest of got past the block. The line has no
    ///     block left to end in, and neither has one that no hit meets.
    /// </summary>
    [Fact]
    public void ARoundWithNoBlockedHitOrOneThatGetsPastHasNoBlockLeft()
    {
        Blocked(8, []).ShouldBeNull();
        Blocked(8, [Gain(PLATING, 4), Cleared(12)]).ShouldBeNull();
        Blocked(8, [Hit(BURN, 2, 2, 0), Hit(HpLoss.ATTACK, 14, 6, 0)]).ShouldBeNull();
        Blocked(8, [Hit(BURN, 2, 2, 0), Hit(POISON, 3, 0, 3), Healed(4)]).ShouldBeNull();
        Blocked(8, [Hit(BURN, 2, 2, 0), Healed(4)]).ShouldBe("8 -2 Burn = 6");
    }

    /// <summary>
    ///     Defend gives 5 block, and the attack for 8 is the same with and without it. Before it, 5 block
    ///     stop a part of the attack and a summon takes the rest, or 8 block stop it all and Beckon
    ///     costs HP. The causes don't change in either, and what you are left with gets better.
    /// </summary>
    [Fact]
    public void ACardThatOnlyHelpsChangesNoCause()
    {
        Sum behindYou = Of(5, [Hit(HpLoss.ATTACK, 8, 5, 0)]);
        Sum defended = Of(5, [Gain(DEFEND, 5), Hit(HpLoss.ATTACK, 8, 8, 0)], DEFEND);
        Sum beckoned = Of(8, [Hit(HpLoss.ATTACK, 8, 8, 0), Hit(BURN, 6, 0, 6)]);
        Sum without = Of(8, [Hit(HpLoss.ATTACK, 8, 8, 0)]);

        defended.GainOver(behindYou, defended.Terms.Single()).ShouldBe(0);
        defended.GainOver(behindYou).ShouldBe(2);
        without.GainOver(beckoned, without.Terms.Single()).ShouldBe(0);
        without.GainOver(beckoned).ShouldBe(6);
    }

    /// <summary>
    ///     Two lines that end in the heart are compared by HP, whatever the block. Two that end in the
    ///     shield are compared by block, even when the HP differs.
    /// </summary>
    [Fact]
    public void TheHpACardGivesComesBeforeTheBlockItLeaves()
    {
        Sum lost = Of(8, [Healed(8), Hit(HpLoss.ATTACK, 20, 8, 12)]);
        Sum gained = Of(8, [Healed(8), Hit(HpLoss.ATTACK, 13, 8, 5)]);
        Sum more = Of(0, [Healed(8), Hit(HpLoss.ATTACK, 1, 0, 1)]);
        Sum untouched = Of(8, [Healed(3)]);

        gained.GainOver(lost).ShouldBe(7);
        more.GainOver(gained).ShouldBe(4);
        gained.GainOver(more).ShouldBe(-4);
        gained.GainOver(untouched).ShouldBe(0);

        Sum blocked = Of(8, [Hit(BURN, 2, 2, 0)]);
        blocked.GainOver(Of(8, [Hit(BURN, 2, 4, 0, 2)])).ShouldBe(2);
        Of(8, [Healed(3), Hit(BURN, 2, 2, 0)]).GainOver(blocked).ShouldBe(0);
    }

    /// <summary>
    ///     A cause that the line has both times is compared as the line shows it, so a card that gives
    ///     Buffer makes the attacks better. One attack that is sure and one in doubt are the same cause.
    /// </summary>
    [Fact]
    public void ACardThatChangesACauseSaysHowMuch()
    {
        Sum attacked = Of(0, [Hit(HpLoss.ATTACK, 10, 0, 20, 2)]);
        Sum buffered = Of(0, [Hit(HpLoss.ATTACK, 10, 0, 10, 2)]);
        Sum vulnerable = Of(30, [Hit(HpLoss.ATTACK, 10, 30, 0, 2, new Modifier(VULNERABLE, 5))]);
        ReceiptLine[] two = [Hit(HpLoss.ATTACK, 11, 0, 11), Hit(HpLoss.ATTACK, 16, 0, 16) with { Chance = 0.5 }];

        buffered.GainOver(attacked, buffered.Terms.Single()).ShouldBe(10);
        vulnerable.Terms.Select(t => vulnerable.GainOver(Sum.Nothing, t)).ShouldBe([-20, -10]);
        Sum inDoubt = Of(0, two);
        inDoubt.Terms.Select(t => inDoubt.GainOver(inDoubt, t)).ShouldBe([0, 0]);
    }

    /// <summary>
    ///     In the game's own round, 8 block and 2 from Frost stop a Burn for 2 and an attack for 5, with
    ///     or without a summon behind the block. What the summon takes is on its own line alone.
    /// </summary>
    [GameFact]
    public void TheBlockLeftIsWhatTheGameLeaves()
    {
        using Fight fight = new(1, 5);
        fight.You.GainBlockInternal(8);
        fight.AddOrb(typeof(FrostOrb), 3).Add(PileType.Hand, typeof(Burn));
        Left().ShouldBe((8, 3, 3));

        fight.SummonOsty(7);
        Left().ShouldBe((8, 3, 3));

        fight.Attack(fight.Enemies[0], 12, 1);
        Left().ShouldBeNull();
        return;

        (int Block, int Terms, int? Left)? Left()
        {
            Receipt worst = fight.Forecast()!.Receipts[CreatureMap.IdOf(fight.You)];
            Sum sum = Sum.Of(worst, null, POISON, Art.StandsApart, true);
            return sum.EndsInBlock ? (sum.Block, sum.Terms.Count, sum.Left) : null;
        }
    }

    /// <summary>HP regained is a term above zero.</summary>
    [Fact]
    public void HealingIsATerm()
    {
        ReceiptLine[] lines = [Healed(4), Hit(HpLoss.ATTACK, 10, 0, 10)];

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
    ///     A line ends in the heart or in the shield, and never in both. The shield wins when block stops
    ///     every hit, and the heart has any other change in HP.
    /// </summary>
    [Theory]
    [InlineData(36, 0, 4, 11, false)]
    [InlineData(36, 0, 0, 11, false)]
    [InlineData(47, 8, 4, null, true)]
    [InlineData(47, 2, 4, null, true)]
    [InlineData(47, 4, 4, null, false)]
    public void ALineEndsInTheHeartOrTheShield(int blocked, int lost, int healed, int? blockLeft, bool hasHeart)
    {
        Sum sum = Of(47, [Hit(HpLoss.ATTACK, blocked + lost, blocked, lost), Healed(healed)]);

        LineText line = new([], sum.Loss, Change.None, false, default(HeartState))
        {
            BlockLeft = sum.EndsInBlock ? sum.Left : null,
        };

        (line.BlockLeft, line.HasHeart).ShouldBe((blockLeft, hasHeart));
        line.HasResult.ShouldBe(hasHeart || blockLeft is not null);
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
    ///     The shield is as tall as the heart and narrower. This makes the line end sooner.
    /// </summary>
    [Fact]
    public void AShieldTakesItsOwnWidth()
    {
        LineLayout line = LineLayout.Of([], new ResultWidth(26f, 10f, true, 0.9f), true, 1000f, LineSize.Beside);

        line.SlotHeight.ShouldBe(38f);
        line.SlotWidth.ShouldBe(34.2f, 0.001f);
        line.Number.ShouldBe(line.Slot + 4.1f, 0.001f);
        line.Mark.ShouldBe(line.Slot + 35.2f, 0.001f);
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
        int blocked = 0;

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
                Assert.Equal(Math.Sign(forecast.Outcomes.Max(o => o.Loss)), Math.Sign(sum.Loss));

                if (TipText.Of(forecast, worst, creature.CurrentHp, null)?.Moments is [.., { } last])
                {
                    Assert.Equal(forecast.WorstHp, last.Hp);
                    Assert.Equal(sum.Loss, (creature.CurrentHp - last.Hp) + last.Missing);
                }

                count += sum.Loss > 0 ? 1 : 0;
                Sum stopped = Sum.Of(worst, null, PowerKeys.Of<PoisonPower>(), Art.StandsApart, true);
                if (!stopped.EndsInBlock)
                    continue;

                stopped.Left.ShouldBe(stopped.Block + stopped.Terms.Sum(t => t.Amount));
                stopped.Left!.Value.ShouldBeInRange(0, worst.Lines.Max(l => l.BlockAfter));
                blocked++;
            }
        }

        Assert.InRange(count, 500, int.MaxValue);
        blocked.ShouldBeGreaterThan(20);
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
        return $"{(blockCounts ? $"{sum.Block}" : $"({sum.Block})")} {Terms(sum)} = -{sum.Loss}";
    }

    /// <summary>
    ///     Writes the sum of <paramref name="lines"/> when block stops every hit.
    /// </summary>
    private static string? Blocked(int block, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        Sum sum = Of(block, lines, card);
        return sum.EndsInBlock ? $"{sum.Block} {Terms(sum)} = {sum.Left}" : null;
    }

    /// <summary>
    ///     Adds up <paramref name="lines"/> as the display does for a player, after it fills in the block
    ///     after each of them.
    /// </summary>
    private static Sum Of(int block, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        int left = block;
        List<ReceiptLine> run = lines.Select(l => l with { BlockAfter = left += l.BlockChange }).ToList();
        return Sum.Of(new Receipt(80, block, run), card, POISON, s => s is VULNERABLE or WEAK, true);
    }

    private static string Terms(Sum sum)
    {
        return string.Join(" ", sum.Terms.Select(t => $"{t.Amount:+0;-0}{(t.InDoubt ? "?" : "")} {Name(t.Source!)}"));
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

    private static ReceiptLine Healed(int hp)
    {
        return new ReceiptLine(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.Healed, "POWER.REGEN_POWER", hp)
        {
            HpChange = hp,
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

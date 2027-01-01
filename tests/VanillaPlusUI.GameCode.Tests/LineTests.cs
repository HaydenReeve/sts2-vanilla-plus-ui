using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     The line beside a health bar: how it says that a round ends, and where each part goes.
/// </summary>
public class LineTests
{
    private const string PLATING = "POWER.PLATING_POWER";
    private const string POISON = "POWER.POISON_POWER";
    private const string DEFEND = "CARD.DEFEND_IRONCLAD";
    private const string BURN = "CARD.BURN";

    /// <summary>
    ///     14 block and 4 Plating leave 6 of an attack for 24. Then the block clears, and Poison costs 3
    ///     HP. A hovered card's block is in the shield already.
    /// </summary>
    [Fact]
    public void ALossCountsEveryCause()
    {
        ReceiptLine[] lines = [Gain(PLATING, 4), Hit(HpLoss.ATTACK, 12, 18, 6, 2), Cleared(0), Hit(POISON, 3, 0, 3)];

        EndOf(14, lines).ShouldBe(new RoundEnd(14, 9, 3, 0, false));
        EndOf(14, [Gain(DEFEND, 5), .. lines], DEFEND).Block.ShouldBe(19);
    }

    /// <summary>
    ///     The block left is what the next turn clears: after every hit, and with block that comes later.
    ///     Poison goes past it, and so does an attack that a summon takes. Another mod's effect can take
    ///     block before the hits come. An enemy's block clears before its own turn, so it has none to tell.
    /// </summary>
    [Fact]
    public void TheBlockLeftIsWhatTheNextTurnClears()
    {
        ReceiptLine burn = Hit(BURN, 2, 6, 0, 3);

        Left(8, []).ShouldBe(8);
        Left(8, [burn, Cleared(2)]).ShouldBe(2);
        Left(8, [burn, Gain(PLATING, 4), Cleared(6)]).ShouldBe(6);
        Left(8, [burn, Hit(POISON, 3, 0, 3), Cleared(2)]).ShouldBe(2);
        Left(8, [burn, Hit(HpLoss.ATTACK, 14, 2, 0)]).ShouldBe(0);
        ReceiptLine taken = Cleared(5) with { Moment = ReceiptMoment.EnemyTurnStart };
        Left(20, [taken, Hit(HpLoss.ATTACK, 10, 10, 0)]).ShouldBe(5);
        RoundEnd.Of(new Receipt(80, 8, [burn]), null, POISON, false).BlockLeft.ShouldBeNull();

        int? Left(int block, ReceiptLine[] lines)
        {
            return EndOf(block, lines).BlockLeft;
        }
    }

    /// <summary>
    ///     A hit that may not land puts the block left in doubt. On an enemy, whose line says nothing of
    ///     block, it only counts when it costs HP.
    /// </summary>
    [Fact]
    public void WhatMayNotHappenPutsTheEndInDoubt()
    {
        ReceiptLine stopped = Hit(HpLoss.ATTACK, 6, 6, 0) with { Chance = 0.5 };

        EndOf(8, [stopped]).InDoubt.ShouldBeTrue();
        EndOf(8, [stopped with { Chance = 1d }]).InDoubt.ShouldBeFalse();
        RoundEnd.Of(new Receipt(80, 8, [stopped]), null, POISON, false).InDoubt.ShouldBeFalse();
        RoundEnd.Of(new Receipt(80, 8, [stopped with { HpChange = -1 }]), null, POISON, false).InDoubt.ShouldBeTrue();
    }

    /// <summary>
    ///     In the game's own round, 8 block and 2 from Frost stop a Burn for 2 and an attack for 5.
    ///     Nothing else has to happen for a player to have a line.
    /// </summary>
    [GameFact]
    public void APlayerSeesTheBlockLeftEveryRound()
    {
        using Fight fight = new(1, 5, 2);
        fight.You.GainBlockInternal(8);
        fight.AddOrb(typeof(FrostOrb), 3).Add(PileType.Hand, typeof(Burn));
        Creature friend = fight.Others.Single();
        friend.GainBlockInternal(9);

        ForecastResult round = fight.Forecast()!;

        Said(fight.You, round).ShouldBe((0, 3));
        Said(friend, round).ShouldBe((0, 4));
        fight.Attack(fight.Enemies[0], 0, 1);
        Said(friend, fight.Forecast()!).ShouldBe((0, 9));
        GainTests.LineOf(fight.Enemies[0], round).ShouldBeNull();
    }

    /// <summary>
    ///     Beckon costs 6 HP past any block. When some block is left, the line has both. After an attack
    ///     that uses it all up, or a death, the line has the loss alone. An attack that block stops in full
    ///     is a cause only when the line has the block left.
    /// </summary>
    [GameTheory]
    [InlineData(20, 10, 3, 6, "ATTACK -7, CARD.BECKON -6")]
    [InlineData(20, 7, null, 6, "CARD.BECKON -6")]
    [InlineData(20, 5, null, 8, "ATTACK -7, CARD.BECKON -6")]
    [InlineData(2, 10, null, 6, "CARD.BECKON -6")]
    public void ALossHasTheBlockThatIsLeft(int hp, int block, int? left, int loss, string causes)
    {
        using Fight fight = new(1, 7);
        Fight.SetHp(fight.You, hp, 80);
        fight.You.GainBlockInternal(block);
        fight.Add(PileType.Hand, typeof(Beckon));

        LineText line = GainTests.LineOf(fight.You, fight.Forecast()!)!;

        (line.Loss, line.BlockLeft, line.Heart.Dies).ShouldBe((loss, left, hp == 2));
        string.Join(", ", line.Terms.Select(t => $"{t.Term.Source} {t.Term.Amount}")).ShouldBe(causes);
    }

    /// <summary>
    ///     Osty has a line only in a round that does something to it.
    /// </summary>
    [GameFact]
    public void APetHasALineWhenSomethingHappensToIt()
    {
        using Fight fight = new(1, 4);
        fight.SummonOsty(9);
        Creature osty = fight.Me.Osty!;

        Said(osty, fight.Forecast()!).ShouldBe((4, null));
        fight.You.GainBlockInternal(4);
        GainTests.LineOf(osty, fight.Forecast()!).ShouldBeNull();
    }

    /// <summary>
    ///     5 block and a hit for 10 leave you with nothing. A Defend stops it all, so 0 block left is
    ///     better than before. With more block to begin with, the card changes only what is left.
    /// </summary>
    [GameFact]
    public void AHoveredCardColoursWhatItChanges()
    {
        using Fight fight = new();
        fight.You.GainBlockInternal(5);
        CardModel defend = fight.Add(PileType.Hand, typeof(DefendIronclad));

        Hovered().ShouldBe((0, 0, Change.Better));
        fight.You.GainBlockInternal(5);
        Hovered().ShouldBe((0, 5, Change.Better));
        fight.Add(PileType.Hand, typeof(Beckon));
        LineText line = GainTests.LineOf(fight.You, fight.Preview(defend).Result!, fight.Forecast(), defend)!;
        (line.HpChange, line.BlockChange).ShouldBe((Change.None, Change.Better));
        return;

        (int, int?, Change) Hovered()
        {
            LineText text = GainTests.LineOf(fight.You, fight.Preview(defend).Result!, fight.Forecast(), defend)!;
            return (text.Loss, text.BlockLeft, text.BlockChange);
        }
    }

    /// <summary>
    ///     Plating gives block in a round without an attack, and Poison costs an enemy HP.
    /// </summary>
    [GameFact]
    public void TheLineListsTheCausesOfAQuietRoundAndOfAnEnemy()
    {
        using Fight fight = new(1, 0);
        fight.You.GainBlockInternal(5);
        fight.Give<PlatingPower>(fight.You, 3).Give<PoisonPower>(fight.Enemies[0], 6);

        ForecastResult round = fight.Forecast()!;

        Causes(GainTests.LineOf(fight.You, round)!).ShouldBe([(PLATING, 3, Change.None, false)]);
        GainTests.LineOf(fight.You, round)!.Said.ShouldBe([fight.You.GetPower<PlatingPower>()!]);
        Said(fight.You, round).ShouldBe((0, 8));
        Causes(GainTests.LineOf(fight.Enemies[0], round)!).ShouldBe([(POISON, -6, Change.None, false)]);
    }

    /// <summary>
    ///     A Strike that kills the only attacker leaves its attack on the line. It fades, and has
    ///     no colour. A Strike that doesn't kill is a cause on the enemy's line, and good for you.
    /// </summary>
    [GameFact]
    public void AnAttackThatACardStopsStaysOnTheLine()
    {
        using Fight fight = new(1, 7);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 20, 20);
        CardModel strike = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        ForecastResult before = fight.Forecast()!;

        Causes(GainTests.LineOf(fight.You, fight.Preview(strike, enemy).Result!, before, strike)!)
            .ShouldBe([(HpLoss.ATTACK, -7, Change.None, false)]);
        Causes(GainTests.LineOf(enemy, fight.Preview(strike, enemy).Result!, before, strike)!)
            .ShouldBe([(strike.Id.ToString(), -6, Change.Better, false)]);

        Fight.SetHp(enemy, 6, 20);
        before = fight.Forecast()!;
        LineText spared = GainTests.LineOf(fight.You, fight.Preview(strike, enemy).Result!, before, strike)!;
        Causes(spared).ShouldBe([(HpLoss.ATTACK, -7, Change.None, true)]);
        (spared.Loss, spared.BlockLeft).ShouldBe((0, 0));
    }

    /// <summary>
    ///     Two lines with the same causes are equal, so nothing is drawn again.
    /// </summary>
    [Fact]
    public void ALineThatSaysTheSameIsTheSame()
    {
        LineText first = Line(-9);

        first.ShouldBe(Line(-9));
        first.GetHashCode().ShouldBe(Line(-9).GetHashCode());
        first.ShouldNotBe(Line(-8));
        first.ShouldNotBe(Line(-9) with { HpChange = Change.Better });
        first.ShouldNotBe(Line(-9) with { Totals = [(new Term(POISON, -9), Change.Better)] });

        static LineText Line(int poison)
        {
            return new LineText([(new Term(POISON, poison), Change.None)], 9, null, false, default(HeartState));
        }
    }

    /// <summary>
    ///     With nothing before it, the equals sign starts past the shield when there is one.
    /// </summary>
    [Theory]
    [InlineData(false, 7f)]
    [InlineData(true, 38f)]
    public void TheIconStandsAfterTheEqualsSign(bool pastShield, float start)
    {
        LineLayout loss = Set([], 30f, null, 10f, pastShield, 200f, 1000f, LineSize.Beside);
        LineLayout blocked = Set([], null, 14f, 0f, pastShield, 200f, 1000f, LineSize.Beside);

        (loss.EqualsSign, loss.Under).ShouldBe((new Vector2(start, 0f), 0f));
        Near(loss.Heart, new Rect2(start + 17f, -19f, 46.81f, 38f));
        loss.Mark.ShouldBe(start + 17f + 46.81f + 1f, 0.01f);
        Near(loss.Area, new Rect2(start, -19f, (loss.Mark + 10f) - start, 38f));
        loss.Shield.HasArea().ShouldBeFalse();
        Near(blocked.Shield, new Rect2(start + 17f, -20.5f, 39.82f, 42f));
        blocked.Heart.HasArea().ShouldBeFalse();
    }

    /// <summary>
    ///     The change and the heart stand centred together, with 7 pixels between them. The heart is in
    ///     the middle when there is no change.
    /// </summary>
    [Fact]
    public void TheMarkAboveEndTurnIsCentred()
    {
        (float change, Rect2 heart, float mark) = EndTurnMark.Arrange(33f, 24f);

        change.ShouldBe(-43.4f, 0.01f);
        Near(heart, new Rect2(-3.4f, -19f, 46.81f, 38f));
        mark.ShouldBe(44.4f, 0.01f);
        EndTurnMark.Arrange(0f, 12f).Heart.GetCenter().X.ShouldBe(0f, 0.01f);
    }

    /// <summary>
    ///     On the narrowest screen, 4:3, the exhaust pile starts 76 pixels right of the middle. A question
    ///     mark is 12 wide.
    /// </summary>
    [Fact]
    public void TheMarkAboveEndTurnEndsBeforeTheExhaustPile()
    {
        (EndTurnMark.Arrange(52f, 42f).Mark + 12f).ShouldBeLessThan(76f);
    }

    /// <summary>
    ///     A creature that has both gets a smaller heart on the shield's upper left corner.
    /// </summary>
    [Fact]
    public void TheHeartIsOnTheCornerOfTheShield()
    {
        LineLayout line = Set([], 24f, 14f, 0f, true, 200f, 1000f, LineSize.Beside);

        Near(line.Heart, new Rect2(55f, -30f, 39.42f, 32f));
        Near(line.Shield, new Rect2(85.75f, -22.5f, 43.61f, 46f));
        Near(line.Area, new Rect2(38f, -30f, line.Mark - 38f, 53.5f));
    }

    /// <summary>
    ///     A cause's number ends past the corner of its icon, as on a power. A long one starts no
    ///     further left than its icon stays clear, and the co-op list is smaller. The line reaches down to
    ///     the numbers of its causes.
    /// </summary>
    [Fact]
    public void ACausesNumberIsInTheCornerOfItsIcon()
    {
        LineLayout.NumberFrom(36f, 20f, 1f).ShouldBe(22f, 0.01f);
        LineLayout.NumberFrom(36f, 50f, 1f).ShouldBe(15.12f, 0.01f);
        LineLayout.NumberFrom(26f, 18f, 0.72f).ShouldBe(12.32f, 0.01f);
        Set([72f], 26f, null, 0f, false, 200f, 1000f, LineSize.Beside).Area.End.Y.ShouldBe(25f, 0.01f);
    }

    /// <summary>
    ///     Beside the bar, three causes end at 318, and their total at 144. With less room than that, the
    ///     total goes under the bar, from its left end. The place depends on nothing else.
    /// </summary>
    [Fact]
    public void TotalsStandInForCausesWithoutRoom()
    {
        LineLayout causes = Crowded(319f);
        LineLayout beside = Crowded(317f);
        LineLayout under = Crowded(143f);

        (causes.HasTotals, causes.Terms.Count, causes.Under).ShouldBe((false, 3, 0f));
        (beside.HasTotals, beside.Terms.Single(), beside.Under).ShouldBe((true, new Vector2(7f, 0f), 0f));
        (under.HasTotals, under.Terms.Single(), under.Under).ShouldBe((true, new Vector2(-176f, 28f), 53f));
        (under.EqualsSign, under.Heart.GetCenter().Y).ShouldBe((new Vector2(-104f, 28f), 28f));
        Near(under.Area, new Rect2(-176f, 9f, under.Mark + 176f, 44f));

        static LineLayout Crowded(float room)
        {
            return LineLayout.Of([74f, 74f, 74f], [64f], 26f, null, 0f, false, 180f, room, LineSize.Beside);
        }
    }

    /// <summary>
    ///     A line that would pass the next bar, even from its own bar's left end, goes on in a new row.
    ///     Its result stays in one piece.
    /// </summary>
    [Fact]
    public void ALongLineUnderABarTakesMoreRows()
    {
        LineLayout three = Set([69f, 69f, 69f], 26f, null, 0f, false, 180f, 8f, LineSize.Beside);
        LineLayout two = Set([69f, 69f], 26f, null, 0f, false, 180f, 8f, LineSize.Beside);

        three.Terms.ShouldBe([new Vector2(-176f, 28f), new Vector2(-99f, 28f), new Vector2(-176f, 72f)]);
        (three.EqualsSign, three.Under).ShouldBe((new Vector2(-99f, 72f), 97f));
        (two.EqualsSign, two.Under).ShouldBe((new Vector2(-176f, 72f), 97f));
        (three.Area.Position, three.Area.End.Y, two.Area.End.Y).ShouldBe((new Vector2(-176f, 10f), 97f, 91f));
    }

    /// <summary>
    ///     A heart on the corner of a shield stays as far below the bar as a heart alone, and clear of the
    ///     numbers in the row above it. So does one that a range of HP makes larger, and it ends before
    ///     the divider. In the co-op list, everything is smaller.
    /// </summary>
    [Fact]
    public void AHeartOnAShieldUnderABarClearsTheBar()
    {
        LineLayout both = Set([69f], 24f, 14f, 0f, true, 180f, 20f, LineSize.Beside);
        LineLayout wide = Set([69f], 69f, null, 0f, false, 180f, 20f, LineSize.Beside);
        LineLayout listed = Set([50f], 20f, null, 0f, false, 130f, 0f, LineSize.Listed);
        LineLayout rows = Set([69f, 69f], 24f, 14f, 0f, true, 180f, 8f, LineSize.Beside);

        (both.Heart.Position.Y, both.Under).ShouldBe((9f, 64f));
        (rows.Terms[1].Y, rows.Heart.Position.Y).ShouldBe((39f, 64f));
        wide.Heart.Position.Y.ShouldBe(9f, 0.01f);
        wide.Heart.End.Y.ShouldBeLessThan(wide.Under + 4.5f);
        listed.EqualsSign.Y.ShouldBe(0.72f * 28f, 0.01f);
        listed.EqualsSign.X.ShouldBe((4f - 130f) + 50f + (0.72f * 8f), 0.01f);
    }

    /// <summary>
    ///     Plating is the only block, so it keeps its icon. A Burn and the attacks of two enemies come to
    ///     one total, and a Strike that kills one enemy makes that better. When the other enemy hits
    ///     for 0, the Burn is left alone. It is as it was before the card, and the attack stays, dimmed.
    /// </summary>
    [GameFact]
    public void ACardColoursTheTotalThatItChanges()
    {
        Hovered(7, -16)
            .ShouldBe([(PLATING, 3, Change.None, false), (null, -9, Change.Better, false)]);
        Hovered(0, -9)
            .ShouldBe(
                [
                    (PLATING, 3, Change.None, false), (BURN, -2, Change.None, false),
                    (HpLoss.ATTACK, -7, Change.None, true),
                ]
            );

        static IEnumerable<(string?, int, Change, bool)> Hovered(int other, int damage)
        {
            using Fight fight = new(2, 7);
            Creature target = fight.Enemies[1];
            Fight.SetHp(target, 6, 20);
            fight.Attack(fight.Enemies[0], other, 1).Give<PlatingPower>(fight.You, 3).Add(PileType.Hand, typeof(Burn));
            CardModel strike = fight.Add(PileType.Hand, typeof(StrikeIronclad));
            ForecastResult before = fight.Forecast()!;

            Totals(GainTests.LineOf(fight.You, before)!)
                .ShouldBe([(PLATING, 3, Change.None, false), (null, damage, Change.None, false)]);
            return Totals(GainTests.LineOf(fight.You, fight.Preview(strike, target).Result!, before, strike)!).ToList();
        }

        static IEnumerable<(string?, int, Change, bool)> Totals(LineText line)
        {
            return line.Totals.Select(t => (t.Term.Source, t.Term.Amount, t.Change, t.Term.Stopped));
        }
    }

    /// <summary>
    ///     The result keeps its full size, so the heart and the shield grow until a number of three digits
    ///     fits. The number stays as clear of the equals sign as the icon does, and a little more.
    /// </summary>
    [Fact]
    public void ANumberOfThreeDigitsWidensItsIcon()
    {
        LineLayout loss = Set([], 60f, null, 0f, false, 200f, 1000f, LineSize.Beside);
        LineLayout gain = Set([], 48f, 43f, 0f, false, 200f, 1000f, LineSize.Beside);

        loss.Heart.Size.Y.ShouldBeGreaterThan(38f);
        loss.Heart.Size.X.ShouldBe(60f - 0.76f, 0.01f);
        (loss.Heart.GetCenter().X - 30f - loss.EqualsSign.X).ShouldBe(21f, 0.01f);
        (gain.Shield.Position.X - gain.Heart.Position.X).ShouldBe(0.78f * gain.Heart.Size.X, 0.01f);
        gain.Shield.Size.Y.ShouldBe(50f, 0.01f);
    }

    /// <summary>
    ///     Makes rounds at random out of what can hurt a creature, heal it, or block for it, and compares
    ///     the end of the worst way each can go with the forecast, the causes on the line, and the
    ///     tooltip, which names every cause.
    /// </summary>
    [GameFact]
    public void EveryLineIsTrueAndTheTooltipExplainsIt()
    {
        int losses = 0;
        int both = 0;

        for (int seed = 0; seed < 300; seed++)
        {
            Random random = new(seed);
            using Fight fight = new(2, random.Next(1, 15), random.Next(1, 3));
            Fill(fight, random);
            ForecastResult result = fight.Forecast()!;

            foreach (Creature creature in (Creature[])[fight.You, .. fight.Others, .. fight.Enemies])
            {
                Receipt worst = result.Receipts[CreatureMap.IdOf(creature)];
                RoundEnd end = RoundEnd.Of(worst, null, PowerKeys.Of<PoisonPower>(), creature.IsPlayer);
                CreatureForecast forecast = result.For(CreatureMap.IdOf(creature));
                Math.Sign(end.Loss).ShouldBe(Math.Sign(forecast.Outcomes.Max(o => o.Loss)));
                AddsUp(worst, end, true).ShouldBeTrue($"{seed}: {end}");
                AddsUp(worst, end, false).ShouldBeTrue($"{seed}: {end}");
                TheTooltipExplains(worst, forecast, end.Loss, creature.CurrentHp);
                losses += end.Loss > 0 ? 1 : 0;
                both += end.Loss > 0 && end.BlockLeft > 0 ? 1 : 0;
            }
        }

        losses.ShouldBeGreaterThan(500);
        both.ShouldBeGreaterThan(5);
    }

    /// <summary>
    ///     Gives every creature in <paramref name="fight"/> powers, block, and HP at random, and you cards
    ///     and orbs that do something as your turn ends.
    /// </summary>
    private static void Fill(Fight fight, Random random)
    {
        Type[] powers =
        [
            typeof(PlatingPower), typeof(PoisonPower), typeof(VulnerablePower), typeof(WeakPower),
            typeof(BufferPower), typeof(RegenPower), typeof(ConstrictPower), typeof(DoomPower), typeof(ThornsPower),
            typeof(IntangiblePower),
        ];

        foreach (Creature creature in (Creature[])[fight.You, .. fight.Others, .. fight.Enemies])
        {
            Fight.SetHp(creature, random.Next(1, 40), 80);
            creature.GainBlockInternal(random.Next(0, 2) * random.Next(1, 20));
            foreach (Type power in powers.Where(_ => random.Next(0, 4) == 0))
                fight.Give(creature, power, random.Next(1, 9));
        }

        if (random.Next(0, 2) == 0)
            fight.Add(PileType.Hand, typeof(Burn));
        if (random.Next(0, 4) == 0)
            fight.Add(PileType.Hand, typeof(Beckon));
        if (random.Next(0, 2) == 0)
            fight.AddOrb(typeof(LightningOrb), 3);
    }

    /// <summary>
    ///     Checks that the tooltip names every cause in <paramref name="worst"/>, and ends at what
    ///     <paramref name="loss"/> leaves of <paramref name="hp"/>.
    /// </summary>
    private static void TheTooltipExplains(Receipt worst, CreatureForecast forecast, int loss, int hp)
    {
        IReadOnlyList<TipMoment> moments = TipText.Of(forecast, worst, hp, null)?.Moments ?? [];

        if (moments is [.., { } last])
        {
            last.Hp.ShouldBe(forecast.WorstHp);
            ((hp - last.Hp) + last.Missing).ShouldBe(loss);
        }

        List<string?> told = moments
            .SelectMany(m => m.Effects.SelectMany(e => e))
            .Select(p => p.Cause?.Source)
            .ToList();
        worst
            .Lines.Where(l => l.Event != ReceiptEvent.BlockCleared)
            .SelectMany(l => l.Modifiers.Select(m => m.Source).Prepend(l.Source))
            .Except(told)
            .ShouldBeEmpty();
    }

    /// <summary>
    ///     Whether the block on the shield and the causes give what the line ends in. A line without the
    ///     block left gives the HP lost, with the block when that is used up.
    /// </summary>
    private static bool AddsUp(Receipt worst, RoundEnd end, bool endsInBlock)
    {
        endsInBlock &= end.BlockLeft is not null;
        IReadOnlyList<Term> terms = Sum.Of(worst, null, endsInBlock, Art.StandsApart).Terms;
        int causes = terms.Sum(t => t.Amount);
        IReadOnlyList<Term> totals = Sum.TotalsOf(terms);
        totals.Sum(t => t.Amount).ShouldBe(causes);
        totals.Count.ShouldBeLessThanOrEqualTo(3);
        return endsInBlock
            ? end.Block + causes == end.BlockLeft - end.Loss
            : causes == -end.Loss || end.Block + causes == -end.Loss;
    }

    private static (int Loss, int? BlockLeft)? Said(Creature creature, ForecastResult round)
    {
        return GainTests.LineOf(creature, round) is
            { } line
            ? (line.Loss, line.BlockLeft)
            : null;
    }

    private static IEnumerable<(string?, int, Change, bool)> Causes(LineText line)
    {
        return line.Terms.Select(t => (t.Term.Source, t.Term.Amount, t.Change, t.Term.Stopped));
    }

    /// <summary>
    ///     Sets out a line whose totals are as wide as its causes, which are <paramref name="terms"/>
    ///     wide.
    /// </summary>
    private static LineLayout Set(
        IReadOnlyList<float> terms,
        float? hp,
        float? block,
        float mark,
        bool pastShield,
        float bar,
        float room,
        LineSize size
    )
    {
        return LineLayout.Of(terms, terms, hp, block, mark, pastShield, bar, room, size);
    }

    private static void Near(Rect2 actual, Rect2 expected)
    {
        actual.Position.DistanceTo(expected.Position).ShouldBeLessThan(0.02f, $"{actual}");
        actual.Size.DistanceTo(expected.Size).ShouldBeLessThan(0.02f, $"{actual}");
    }

    /// <summary>
    ///     Adds up <paramref name="lines"/> as the display does for a player, after it fills in the block
    ///     after each of them.
    /// </summary>
    internal static RoundEnd EndOf(int block, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        int left = block;
        List<ReceiptLine> run = lines.Select(l => l with { BlockAfter = left += l.BlockChange }).ToList();
        return RoundEnd.Of(new Receipt(80, block, run), card, POISON, true);
    }

    internal static ReceiptLine Gain(string source, int block)
    {
        return new ReceiptLine(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.BlockGained, source, block)
        {
            BlockChange = block,
        };
    }

    internal static ReceiptLine Cleared(int block)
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
    internal static ReceiptLine Hit(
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

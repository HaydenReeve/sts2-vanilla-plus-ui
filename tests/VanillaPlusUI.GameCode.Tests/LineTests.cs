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
using MegaCrit.Sts2.Core.Models.Relics;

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
    ///     HP.
    /// </summary>
    [Fact]
    public void ALossCountsEveryCause()
    {
        ReceiptLine[] lines = [Gain(PLATING, 4), Hit(HpLoss.ATTACK, 12, 18, 6, 2), Cleared(0), Hit(POISON, 3, 0, 3)];

        EndOf(14, lines)
            .ShouldBe(
                new RoundEnd(14, 9, 3, 0, false) { Sum = new Sum(default, default, new SumTerm(4, 0), new SumTerm(-27, 0)) }
            );
        // A hovered card's block is in the shield already.
        EndOf(14, [Gain(DEFEND, 5), .. lines], DEFEND).Block.ShouldBe(19);
    }

    /// <summary>
    ///     The block left is what the next turn clears: after every hit, and with block that comes later.
    /// </summary>
    [Fact]
    public void TheBlockLeftIsWhatTheNextTurnClears()
    {
        ReceiptLine burn = Hit(BURN, 2, 6, 0, 3);

        Left(8, []).ShouldBe(8);
        Left(8, [burn, Cleared(2)]).ShouldBe(2);
        Left(8, [burn, Gain(PLATING, 4), Cleared(6)]).ShouldBe(6);
        // Poison and an attack that a summon takes both go past the block.
        Left(8, [burn, Hit(POISON, 3, 0, 3), Cleared(2)]).ShouldBe(2);
        Left(8, [burn, Hit(HpLoss.ATTACK, 14, 2, 0)]).ShouldBe(0);
        // Another mod's effect can take block before the hits come.
        ReceiptLine taken = Cleared(5) with { Moment = ReceiptMoment.EnemyTurnStart };
        Left(20, [taken, Hit(HpLoss.ATTACK, 10, 10, 0)]).ShouldBe(5);
        // An enemy's block clears before its own turn.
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
    ///     that uses it all up, or a death, the line has the loss alone.
    /// </summary>
    [GameTheory]
    [InlineData(20, 10, 3, 6)]
    [InlineData(20, 5, null, 8)]
    [InlineData(2, 10, null, 6)]
    public void ALossHasTheBlockThatIsLeft(int hp, int block, int? left, int loss)
    {
        using Fight fight = new(1, 7);
        Fight.SetHp(fight.You, hp, 80);
        fight.You.GainBlockInternal(block);
        fight.Add(PileType.Hand, typeof(Beckon));

        LineText line = GainTests.LineOf(fight.You, fight.Forecast()!)!;

        (line.Loss, line.BlockLeft, line.Heart.Dies).ShouldBe((loss, left, hp == 2));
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
    ///     Cloak Clasp gives 1 block for each of 7 cards, two Infections take 3 each, and an enemy attacks
    ///     for 12. A card that you play takes one of the 7 away, and the breakdown says the same.
    /// </summary>
    [GameFact]
    public void TheLineCountsTheCardsInYourHand()
    {
        using Fight fight = new(1, 12);
        fight.GiveRelic(typeof(CloakClasp));
        CardModel defend = fight.Add(PileType.Hand, typeof(DefendIronclad));
        foreach (Type card in (Type[])[typeof(Infection), typeof(Infection), .. Enumerable.Repeat(typeof(Dazed), 4)])
            fight.Add(PileType.Hand, card);

        ForecastResult round = fight.Forecast()!;
        LineText line = GainTests.LineOf(fight.You, round)!;
        LineText played = GainTests.LineOf(fight.You, fight.Preview(defend).Result!, round, defend)!;
        TipText tip = TipText.Of(
            round.For(CreatureMap.IdOf(fight.You)),
            round.Receipts[CreatureMap.IdOf(fight.You)],
            fight.You.CurrentHp,
            null
        )!;

        (line.Sum, line.Loss).ShouldBe((new Sum(new SumTerm(7, 7), default, default, new SumTerm(-18, 0)), 11));
        (played.Sum.FromHand, played.SumBefore).ShouldBe((new SumTerm(6, 6), line.Sum));
        TipPart clasp = tip.Moments[0].Effects[0][0];
        (clasp.Figure, clasp.Cards).ShouldBe(("+1", 7));
    }

    /// <summary>
    ///     One number with no block before it says the same as the heart, so the line leaves it out. After
    ///     a death that leaves block, the sum with that block wouldn't add up to the loss.
    /// </summary>
    [GameTheory]
    [InlineData(40, 0, false, 0)]
    [InlineData(40, 5, false, -7)]
    [InlineData(40, 9, true, -13)]
    [InlineData(2, 9, true, 0)]
    public void TheSumIsThereWhenItSaysMoreThanTheHeart(int hp, int block, bool hasBeckon, int damage)
    {
        using Fight fight = new(1, 7);
        Fight.SetHp(fight.You, hp, 80);
        fight.You.GainBlockInternal(block);
        if (hasBeckon)
            fight.Add(PileType.Hand, typeof(Beckon));

        GainTests.LineOf(fight.You, fight.Forecast()!)!.Sum.Damage.Amount.ShouldBe(damage);
    }

    /// <summary>
    ///     An equals sign and then one icon, past the shield when there is one.
    /// </summary>
    [Theory]
    [InlineData(false, 7f)]
    [InlineData(true, 38f)]
    public void TheIconStandsAfterTheEqualsSign(bool pastShield, float start)
    {
        LineLayout loss = LineLayout.Of(0f, 30f, false, 10f, pastShield, 1000f, LineSize.Beside);
        LineLayout blocked = LineLayout.Of(0f, null, true, 0f, pastShield, 1000f, LineSize.Beside);

        (loss.EqualsSign, loss.Up).ShouldBe((start, 0f));
        Near(loss.Heart, new Rect2(start + 17f, -19f, 46.81f, 38f));
        loss.Mark.ShouldBe(start + 17f + 46.81f + 1f, 0.01f);
        Near(loss.Area, new Rect2(0f, -19f, loss.Mark + 10f, 38f));
        loss.Shield.HasArea().ShouldBeFalse();
        Near(blocked.Shield, new Rect2(start + 17f, -20.5f, 39.82f, 42f));
        blocked.Heart.HasArea().ShouldBeFalse();
        LineLayout.Of(60f, 30f, false, 10f, pastShield, 1000f, LineSize.Beside).EqualsSign.ShouldBe(start + 60f);
    }

    /// <summary>
    ///     A creature that has both gets a smaller heart on the shield's upper left corner.
    /// </summary>
    [Fact]
    public void TheHeartIsOnTheCornerOfTheShield()
    {
        LineLayout line = LineLayout.Of(0f, 24f, true, 0f, true, 1000f, LineSize.Beside);

        Near(line.Heart, new Rect2(55f, -27.5f, 35.72f, 29f));
        Near(line.Shield, new Rect2(77.15f, -22.5f, 43.61f, 46f));
        Near(line.Area, new Rect2(0f, -27.5f, line.Mark, 51f));
    }

    /// <summary>
    ///     The next bar is closer than the line is long, as when four enemies stand together. Above, even
    ///     the shield under a heart ends over the HP number, whose outline reaches 31.3 up.
    /// </summary>
    [Fact]
    public void ALineBesideACloseNeighbourGoesAboveAndEndsBeforeIt()
    {
        LineLayout line = LineLayout.Of(0f, 26f, false, 10f, false, 20f, LineSize.Beside);

        (line.Up, line.Heart.GetCenter().Y).ShouldBe((56f, -56f));
        line.Area.End.X.ShouldBe(20f, 0.01f);
        (line.Heart.Position.X - line.EqualsSign).ShouldBe(17f, 0.01f);
        line.Area.Position.X.ShouldBe(line.EqualsSign, 0.01f);
        LineLayout.Of(0f, 26f, false, 10f, false, 82f, LineSize.Beside).Up.ShouldBe(0f);
        LineLayout.Of(0f, 26f, true, 0f, false, 20f, LineSize.Beside).Shield.End.Y.ShouldBeLessThan(-31.3f);
    }

    /// <summary>
    ///     The heart grows until a number of three digits fits in it, and takes the shield along.
    /// </summary>
    [Fact]
    public void AChangeOfThreeDigitsWidensTheHeart()
    {
        LineLayout loss = LineLayout.Of(0f, 60f, false, 0f, false, 1000f, LineSize.Beside);
        LineLayout gain = LineLayout.Of(0f, 48f, true, 0f, false, 1000f, LineSize.Beside);

        loss.Heart.Size.Y.ShouldBeGreaterThan(38f);
        loss.Heart.Size.X.ShouldBe(60f - 0.76f, 0.01f);
        (gain.Shield.Position.X - gain.Heart.Position.X).ShouldBe(0.62f * gain.Heart.Size.X, 0.01f);
        gain.Shield.Size.Y.ShouldBe(46f);
    }

    /// <summary>
    ///     Makes rounds at random out of what can hurt a creature, heal it, or block for it, and compares
    ///     the end of the worst way each can go with the forecast and the tooltip. The line adds its
    ///     causes up, so the tooltip has to name each of them.
    /// </summary>
    [GameFact]
    public void EveryLineIsTrueAndTheTooltipExplainsIt()
    {
        Type[] powers =
        [
            typeof(PlatingPower), typeof(PoisonPower), typeof(VulnerablePower), typeof(WeakPower),
            typeof(BufferPower), typeof(RegenPower), typeof(ConstrictPower), typeof(DoomPower), typeof(ThornsPower),
            typeof(IntangiblePower),
        ];
        int losses = 0;
        int both = 0;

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
            if (random.Next(0, 4) == 0)
                fight.Add(PileType.Hand, typeof(Beckon));
            if (random.Next(0, 2) == 0)
                fight.AddOrb(typeof(LightningOrb), 3);
            if (seed % 2 == 0)
                fight.GiveRelic(typeof(CloakClasp)).Add(PileType.Hand, typeof(Regret));

            ForecastResult result = fight.Forecast()!;

            foreach (Creature creature in (Creature[])[fight.You, .. fight.Others, .. fight.Enemies])
            {
                Receipt worst = result.Receipts[CreatureMap.IdOf(creature)];
                RoundEnd end = RoundEnd.Of(worst, null, PowerKeys.Of<PoisonPower>(), creature.IsPlayer);
                CreatureForecast forecast = result.For(CreatureMap.IdOf(creature));
                Math.Sign(end.Loss).ShouldBe(Math.Sign(forecast.Outcomes.Max(o => o.Loss)));

                if (creature.IsPlayer)
                {
                    Sum sum = end.Sum;
                    (end.Block + sum.FromHand.Amount + sum.ToHand.Amount + sum.Gain.Amount + sum.Damage.Amount)
                        .ShouldBe(end.BlockLeft!.Value - end.Loss);
                }

                TipText? tip = TipText.Of(forecast, worst, creature.CurrentHp, null);

                if (tip?.Moments is [.., { } last])
                {
                    last.Hp.ShouldBe(forecast.WorstHp);
                    ((creature.CurrentHp - last.Hp) + last.Missing).ShouldBe(end.Loss);
                }

                IReadOnlyList<TipMoment> moments = tip?.Moments ?? [];
                List<string?> told = moments
                    .SelectMany(m => m.Effects.SelectMany(e => e))
                    .Select(p => p.Cause?.Source)
                    .ToList();

                foreach (ReceiptLine line in worst.Lines.Where(l => l.Event != ReceiptEvent.BlockCleared))
                {
                    told.ShouldContain(line.Source);
                    foreach (Modifier modifier in line.Modifiers)
                        told.ShouldContain(modifier.Source);
                }

                losses += end.Loss > 0 ? 1 : 0;
                both += end.Loss > 0 && end.BlockLeft > 0 ? 1 : 0;
            }
        }

        losses.ShouldBeGreaterThan(500);
        both.ShouldBeGreaterThan(5);
    }

    private static (int Loss, int? BlockLeft)? Said(Creature creature, ForecastResult round)
    {
        return GainTests.LineOf(creature, round) is
            { } line
            ? (line.Loss, line.BlockLeft)
            : null;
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
    private static RoundEnd EndOf(int block, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        int left = block;
        List<ReceiptLine> run = lines.Select(l => l with { BlockAfter = left += l.BlockChange }).ToList();
        return RoundEnd.Of(new Receipt(80, block, run), card, POISON, true);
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
    ///     A hit of <paramref name="amount"/>, <paramref name="times"/> over, that cost
    ///     <paramref name="block"/> and <paramref name="hp"/> in all.
    /// </summary>
    private static ReceiptLine Hit(string source, int amount, int block, int hp, int times = 1)
    {
        return new ReceiptLine(ReceiptMoment.EnemyActions, ReceiptEvent.Hit, source, amount)
        {
            BlockChange = -block, HpChange = -hp, Times = times,
        };
    }
}

using System;
using System.Linq;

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
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds and cards that change a row of orbs, and compares each with the forecast.
/// </summary>
public class OrbTests
{
    private static readonly Type[] kinds =
    [
        typeof(LightningOrb), typeof(FrostOrb), typeof(DarkOrb), typeof(PlasmaOrb), typeof(GlassOrb),
    ];

    /// <summary>
    ///     Every kind of orb at the front of the row, against one enemy, and against three.
    /// </summary>
    public static TheoryData<Type, int> Fronts
    {
        get
        {
            TheoryData<Type, int> fronts = [];

            foreach (Type front in kinds)
            {
                fronts.Add(front, 1);
                fronts.Add(front, 3);
            }

            return fronts;
        }
    }

    /// <summary>
    ///     Spinner channels Glass as your next turn starts, and a full row evokes its first orb to make
    ///     room for each.
    /// </summary>
    [GameTheory]
    [MemberData(nameof(Fronts))]
    public void SpinnerEvokesTheFirstOrbOfAFullRow(Type front, int enemies)
    {
        foreach (int spinner in new[] { 1, 2 })
        {
            using Fight fight = Row(enemies, 3, front, typeof(FrostOrb), typeof(LightningOrb));
            fight.Give<SpinnerPower>(fight.You, spinner);

            fight.AssertRight();

            Held(fight)
                .ShouldBe(
                    spinner == 1
                        ? [typeof(FrostOrb), typeof(LightningOrb), typeof(GlassOrb)]
                        : [typeof(LightningOrb), typeof(GlassOrb), typeof(GlassOrb)]
                );
        }
    }

    /// <summary>
    ///     A second Spinner has no slot left for its Glass.
    /// </summary>
    [GameTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void SpinnerFillsAnEmptySlotFirst(int spinner)
    {
        using Fight fight = Row(2, 3, typeof(FrostOrb), typeof(LightningOrb));
        fight.Give<SpinnerPower>(fight.You, spinner);

        fight.AssertRight();

        fight.You.Block.ShouldBe(spinner == 1 ? 0 : 5);
    }

    /// <summary>
    ///     Focus raises what an evoke does, and can take it down to nothing. Glass and Dark have their own
    ///     sums.
    /// </summary>
    [GameTheory]
    [MemberData(nameof(Fronts))]
    public void FocusChangesWhatSpinnerEvokes(Type front, int enemies)
    {
        foreach (int focus in new[] { 3, -3, -10 })
        {
            using Fight fight = Row(enemies, 1, front);
            fight.Give<FocusPower>(fight.You, focus).Give<SpinnerPower>(fight.You, 1);

            fight.AssertRight();
        }
    }

    /// <summary>
    ///     Loop triggers the orb that is first once Spinner has channelled, which is its Glass in an empty
    ///     row or in one with only one slot.
    /// </summary>
    [GameTheory]
    [InlineData(3)]
    [InlineData(1, typeof(FrostOrb))]
    [InlineData(2, typeof(LightningOrb), typeof(FrostOrb))]
    [InlineData(2, typeof(FrostOrb), typeof(DarkOrb))]
    public void LoopTriggersTheOrbThatSpinnerLeavesFirst(int slots, params Type[] orbs)
    {
        using Fight fight = Row(2, slots, orbs);
        fight.Give<LoopPower>(fight.You, 2).Give<SpinnerPower>(fight.You, 1);

        fight.AssertRight();
    }

    /// <summary>
    ///     Dark has grown twice by the time Spinner evokes it, at the end of the turn and for Gold-Plated
    ///     Cables, and hits the enemy with the least HP.
    /// </summary>
    [GameFact]
    public void DarkGrowsBeforeItIsEvoked()
    {
        using Fight fight = Row(3, 1, typeof(DarkOrb));
        Fight.SetHp(fight.Enemies[1], 30, 40);
        fight.GiveRelic(typeof(GoldPlatedCables)).Give<SpinnerPower>(fight.You, 1);

        fight.AssertRight();

        fight.Enemies[1].CurrentHp.ShouldBe(12);
    }

    /// <summary>
    ///     The first enemy dies to the evoke, and only then is the fight or the target of the next one
    ///     decided.
    /// </summary>
    [GameTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AnEvokeCanKill(int enemies)
    {
        using Fight fight = Row(enemies, 2, typeof(LightningOrb), typeof(LightningOrb));
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 7, 40);

        fight.Give<SpinnerPower>(fight.You, 2);

        fight.AssertRight();
    }

    /// <summary>
    ///     Lightning Rod channels Lightning, Consuming Shadow evokes the last orb as your turn ends, and
    ///     Hailstorm and Coolant look at the orbs that are there then.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(LightningRodPower))]
    [InlineData(typeof(ConsumingShadowPower))]
    [InlineData(typeof(LightningRodPower), typeof(SpinnerPower))]
    [InlineData(typeof(SpinnerPower), typeof(LightningRodPower))]
    [InlineData(typeof(ConsumingShadowPower), typeof(SpinnerPower))]
    [InlineData(typeof(SpinnerPower), typeof(CoolantPower))]
    [InlineData(typeof(ConsumingShadowPower), typeof(CoolantPower))]
    [InlineData(typeof(ConsumingShadowPower), typeof(HailstormPower))]
    [InlineData(typeof(SpinnerPower), typeof(GenesisPower), typeof(BlackHolePower))]
    public void PowersThatChangeTheRowAreFollowed(params Type[] powers)
    {
        foreach (Type first in kinds)
        {
            using Fight fight = Row(2, 3, first, typeof(DarkOrb), typeof(FrostOrb));
            foreach (Type power in powers)
                fight.Give(fight.You, power, 2);

            fight.AssertRight();
        }
    }

    /// <summary>
    ///     Thunder hits whom an evoked Lightning hit. Metronome hits every enemy for the seventh orb.
    /// </summary>
    [GameTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void WhatAnswersAnOrbIsFollowed(int enemies)
    {
        using Fight fight = new(enemies);
        fight.GiveRelic(typeof(Metronome)).Give<ThunderPower>(fight.You, 6);
        for (int i = 0; i < 5; i++)
            fight.AddOrb(typeof(LightningOrb), 5);

        fight.Give<SpinnerPower>(fight.You, 2);
        fight.AddOrb(typeof(FrostOrb), 6);

        fight.AssertRight();
    }

    /// <summary>
    ///     Emotion Chip triggers every orb as your next turn starts, if anything hurt you in the turn
    ///     before it, which can be over by the time of the forecast. A pair of attacks for 10 meets
    ///     <paramref name="block"/> and the 3 that Frost gives first.
    /// </summary>
    [GameTheory]
    [InlineData(0, false, 3)]
    [InlineData(16, false, 3)]
    [InlineData(17, false, 0)]
    [InlineData(17, true, 3)]
    public void EmotionChipTriggersTheOrbsOnceYouAreHurt(int block, bool isHurtBefore, int nextBlock)
    {
        using Fight fight = Row(2, 3, typeof(FrostOrb), typeof(DarkOrb));
        fight.GiveRelic(typeof(EmotionChip)).Give<FocusPower>(fight.You, 1);
        fight.You.GainBlockInternal(block);
        if (isHurtBefore)
            fight.PlayNow(fight.Add(PileType.Hand, typeof(Bloodletting)), null);

        fight.AssertRight();

        fight.You.Block.ShouldBe(nextBlock);
    }

    /// <summary>
    ///     Hibernate shares the block of an evoked Frost too.
    /// </summary>
    [GameFact]
    public void HibernateSharesTheBlockOfAnEvoke()
    {
        using Fight fight = new(2, 10, 2);
        fight.AddOrb(typeof(FrostOrb), 1).Give<HibernatePower>(fight.You, 1).Give<SpinnerPower>(fight.You, 1);

        fight.AssertRight();

        fight.Others.Single().Block.ShouldBe(5);
    }

    /// <summary>
    ///     A card that changes the orbs has a preview, with an empty slot and with a full row, whichever
    ///     orb comes first.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Zap))]
    [InlineData(typeof(Coolheaded))]
    [InlineData(typeof(Tempest))]
    [InlineData(typeof(Dualcast))]
    [InlineData(typeof(BulkUp))]
    [InlineData(typeof(LightningRod))]
    [InlineData(typeof(Spinner))]
    [InlineData(typeof(Rainbow))]
    [InlineData(typeof(ShadowShield))]
    [InlineData(typeof(IceLance))]
    public void ACardThatChangesTheRowHasAPreview(Type card)
    {
        foreach (int slots in new[] { 4, 3 })
        {
            foreach (Type front in kinds)
            {
                using Fight fight = Row(2, slots, front, typeof(LightningOrb), typeof(FrostOrb));
                Play(fight, card);
            }
        }
    }

    /// <summary>
    ///     The upgraded Spinner channels its first Glass at once.
    /// </summary>
    [GameTheory]
    [InlineData(3)]
    [InlineData(4)]
    public void AnUpgradedSpinnerChannelsAtOnce(int slots)
    {
        using Fight fight = Row(2, slots, typeof(LightningOrb), typeof(DarkOrb), typeof(FrostOrb));
        CardModel card = fight.Add(PileType.Hand, typeof(Spinner));
        card.UpgradeInternal();
        card.FinalizeUpgradeInternal();

        AssertRight(fight.TryPlay(card));
    }

    /// <summary>
    ///     What answers an orb answers one that a card channels or evokes, and so does what is given by
    ///     the same card.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Zap))]
    [InlineData(typeof(Tempest))]
    [InlineData(typeof(Dualcast))]
    public void WhatAnswersAnOrbAnswersACardToo(Type card)
    {
        using Fight fight = new(2);
        fight.GiveRelic(typeof(Metronome)).GiveRelic(typeof(GoldPlatedCables));
        for (int i = 0; i < 6; i++)
            fight.AddOrb(i == 4 ? typeof(FrostOrb) : typeof(LightningOrb), 3);

        fight.Give<ThunderPower>(fight.You, 3).Give<JuggernautPower>(fight.You, 2).Give<SpinnerPower>(fight.You, 1);
        fight.Me.PlayerCombatState!.LoseEnergy(8);

        Play(fight, card);
    }

    /// <summary>
    ///     A card puts the first orb in an empty row, where Gold-Plated Cables and Loop find it.
    /// </summary>
    [GameFact]
    public void ACardFillsAnEmptyRow()
    {
        using Fight fight = Row(2, 3);
        fight.GiveRelic(typeof(GoldPlatedCables)).Give<LoopPower>(fight.You, 1);

        Play(fight, typeof(Glasswork));
    }

    /// <summary>
    ///     Zap leaves the third orb second in the row, and Tempest leaves it first, where Gold-Plated
    ///     Cables trigger it again. The player looks at one card after the other, and nothing changes in
    ///     between.
    /// </summary>
    [GameFact]
    public void TwoCardsThatLeaveRowsAlikeEachHaveTheirOwnPreview()
    {
        using Fight fight = Row(1, 3, typeof(LightningOrb), typeof(LightningOrb), typeof(LightningOrb));
        fight.GiveRelic(typeof(GoldPlatedCables)).Me.PlayerCombatState!.LoseEnergy(8);
        fight.Me.PlayerCombatState.GainEnergy(2);
        CardModel zap = fight.Add(PileType.Hand, typeof(Zap));
        CardModel tempest = fight.Add(PileType.Hand, typeof(Tempest));
        CreatureId enemy = CreatureMap.IdOf(fight.Enemies.Single());
        HpOutcome alone = fight.Preview(tempest).Result!.For(enemy).Likeliest;

        fight.Preview(zap);

        ForecastRun? next = null;
        KnownAnswers
            .TryWith(() => next = ForecastService.Start(fight.Me.RunState, zap.CombatState!, tempest, null, []))
            .ShouldBeTrue();
        next!.Advance(TimeSpan.MaxValue);
        next.Result!.For(enemy).Likeliest.ShouldBe(alone);
    }

    private static Fight Row(int enemies, int slots, params Type[] orbs)
    {
        Fight fight = new(enemies);
        fight.Me.PlayerCombatState!.OrbQueue.AddCapacity(slots);
        foreach (Type orb in orbs)
            fight.AddOrb(orb, slots);

        return fight;
    }

    private static Type[] Held(Fight fight)
    {
        return fight.Me.PlayerCombatState!.OrbQueue.Orbs.Select(o => o.GetType()).ToArray();
    }

    private static void Play(Fight fight, Type card)
    {
        AssertRight(fight.TryPlay(fight.Add(PileType.Hand, card)));
    }

    private static void AssertRight(Comparison? comparison)
    {
        comparison.ShouldNotBeNull();
        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBeEmpty();
    }
}

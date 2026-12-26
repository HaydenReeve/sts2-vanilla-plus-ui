using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn with every power, relic, orb, and card in the game held in turn. The forecast
///     either says it leaves the effect out, or it is right.
/// </summary>
public class EffectTests
{
    private readonly ITestOutputHelper output;

    /// <summary>
    ///     The powers the game never gives to a player.
    /// </summary>
    internal static IReadOnlyList<Type> ForEnemies =>
    [
        typeof(FlankingPower), typeof(KnockdownPower), typeof(NemesisPower), typeof(SlowPower),
        typeof(CrabRagePower), typeof(BattlewornDummyTimeLimitPower),
    ];

    /// <summary>
    ///     The powers the game never gives to an enemy.
    /// </summary>
    internal static IReadOnlyList<Type> ForPlayers =>
    [
        typeof(DemonFormPower), typeof(EnvenomPower), typeof(PrepTimePower), typeof(RollingBoulderPower),
        typeof(TheBombPower), typeof(InfernoPower), typeof(NeurosurgePower), typeof(NoxiousFumesPower),
        typeof(RupturePower), typeof(MagicBombPower), typeof(InsatiableDominionPower), typeof(WraithFormPower),
    ];

    public EffectTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameFact]
    public void EveryPowerOnYou()
    {
        Check(280, Models.All<PowerModel>().Except(ForEnemies), (fight, power) => fight.Give(fight.You, power, 3));
    }

    [GameFact]
    public void EveryPowerOnAnEnemy()
    {
        Check(
            268,
            Models.All<PowerModel>().Except(ForPlayers),
            (fight, power) => fight.Give(fight.Enemies[0], power, 3)
        );
    }

    [GameFact]
    public void EveryRelic()
    {
        Check(310, Models.All<RelicModel>(), (fight, relic) => fight.GiveRelic(relic));
    }

    /// <summary>
    ///     The game keeps a melted relic in the list and never asks it for anything.
    /// </summary>
    [GameFact]
    public void EveryMeltedRelic()
    {
        Check(
            314,
            Models.All<RelicModel>(),
            (fight, relic) =>
            {
                fight.GiveRelic(relic);
                fight.Me.Relics[^1].IsWax = true;
                fight.Me.MeltRelicInternal(fight.Me.Relics[^1]);
            }
        );
    }

    [GameFact]
    public void EveryRelicWithADoomedEnemy()
    {
        Check(
            310,
            Models.All<RelicModel>(),
            (fight, relic) =>
            {
                fight.GiveRelic(relic);
                fight.Give(fight.Enemies[0], typeof(DoomPower), 99);
            }
        );
    }

    [GameFact]
    public void EveryOrb()
    {
        Check(7, Models.All<OrbModel>(), (fight, orb) => fight.AddOrb(orb, 1));
    }

    [GameFact]
    public void EveryOrbWhileFocusIsLost()
    {
        Check(
            7,
            Models.All<OrbModel>(),
            (fight, orb) =>
            {
                fight.AddOrb(orb, 1);
                fight.Give(fight.You, typeof(LoopPower), 1);
                fight.Give(fight.You, typeof(HyperbeamFocusDownPower), 3);
            }
        );
    }

    [GameTheory]
    [InlineData("Hand")]
    [InlineData("Draw")]
    [InlineData("Discard")]
    [InlineData("Exhaust")]
    public void EveryCardInAPile(string pile)
    {
        Check(714, Models.All<CardModel>(), (fight, card) => fight.Add(Enum.Parse<PileType>(pile), card));
    }

    /// <summary>
    ///     Spinner channels Glass as your next turn starts. That only matters when a full queue evokes an
    ///     orb to make room, or when Loop finds nothing else to trigger.
    /// </summary>
    [GameTheory]
    [InlineData(3, 1, 1, 0, false)]
    [InlineData(3, 1, 2, 1, false)]
    [InlineData(3, 0, 1, 0, false)]
    [InlineData(3, 0, 1, 1, true)]
    [InlineData(1, 1, 1, 0, true)]
    [InlineData(3, 2, 2, 0, true)]
    public void SpinnerIsMarkedOnlyWhenItMatters(int slots, int orbs, int spinner, int loop, bool isMarked)
    {
        using Fight fight = new();
        fight.Me.PlayerCombatState!.OrbQueue.AddCapacity(slots);
        for (int i = 0; i < orbs; i++)
            fight.AddOrb(typeof(LightningOrb), slots);

        fight.Give<SpinnerPower>(fight.You, spinner).Give<LoopPower>(fight.You, loop);

        Comparison comparison = fight.Play();

        Assert.Empty(comparison.Differences);
        Assert.Equal(isMarked ? ["POWER.SPINNER_POWER"] : [], comparison.Unread);
    }

    /// <summary>
    ///     Black Hole hits every enemy each time you gain stars, which Lunar Pastry gives before the
    ///     enemies act, and Genesis as your next turn starts.
    /// </summary>
    [GameTheory]
    [InlineData(true, false, 70, 36)]
    [InlineData(false, true, 60, 36)]
    [InlineData(true, true, 70, 32)]
    public void BlackHoleHitsForStarsAtTheTurnsEnds(bool pastry, bool genesis, int hp, int enemyHp)
    {
        using Fight fight = new(2);
        Fight.SetHp(fight.Enemies[0], 4, 40);
        fight.Give<BlackHolePower>(fight.You, 4);
        if (pastry)
            fight.GiveRelic(typeof(LunarPastry));

        if (genesis)
            fight.Give<GenesisPower>(fight.You, 2);

        fight.AssertRight(hp);
        Assert.Equal(enemyHp, fight.Enemies[^1].CurrentHp);
    }

    /// <summary>
    ///     Inferno hits the enemy for each Burn. The Burns that are left still hurt you once it is dead.
    /// </summary>
    [GameTheory]
    [InlineData(1, 72)]
    [InlineData(3, 72)]
    [InlineData(40, 62)]
    public void BurnsGoOnHurtingYouAfterTheLastEnemyDies(int enemyHp, int hp)
    {
        using Fight fight = new();
        Fight.SetHp(fight.Enemies[0], enemyHp, 40);
        fight.Give<InfernoPower>(fight.You, 1);
        for (int i = 0; i < 4; i++)
            fight.Add(PileType.Hand, typeof(Burn));

        fight.AssertRight(hp);
    }

    /// <summary>
    ///     Coolant counts the kinds of orb you have, with the Glass that Spinner has just channelled.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(LightningOrb), 6)]
    [InlineData(typeof(GlassOrb), 3)]
    public void CoolantCountsTheGlassFromSpinner(Type orb, int block)
    {
        using Fight fight = new();
        fight.AddOrb(orb, 3).Give<SpinnerPower>(fight.You, 1).Give<CoolantPower>(fight.You, 3);

        fight.AssertRight();
        Assert.Equal(block, fight.You.Block);
    }

    /// <summary>
    ///     An illusion that was dead comes back in the enemies' turn, in time for what your next turn
    ///     starts with.
    /// </summary>
    [GameFact]
    public void AnIllusionThatComesBackCanBeHit()
    {
        using Fight fight = new(typeof(TheObscuraNormal));
        fight.EndTurn();
        Creature illusion = fight.Enemies.First(e => e.HasPower<IllusionPower>());
        CreatureCmd.Kill(illusion).Wait();
        fight.Give<GodByrdPower>(fight.You, 3);

        fight.AssertRight();
        Assert.Equal(illusion.MaxHp - 3, illusion.CurrentHp);
    }

    /// <summary>
    ///     Centennial Puzzle draws cards when you are first hurt, which Corrosive Wave answers with
    ///     poison. Speedster answers only cards you draw in your own turn, apart from your next hand.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatAnswersADrawIsMarkedWhenSomethingDraws(bool puzzle)
    {
        using Fight fight = new();
        fight.Give<CorrosiveWavePower>(fight.You, 3).Give<SpeedsterPower>(fight.You, 2);
        if (puzzle)
            fight.GiveRelic(typeof(CentennialPuzzle));

        Assert.Equal(puzzle ? ["POWER.CORROSIVE_WAVE_POWER", "POWER.SPEEDSTER_POWER"] : [], fight.Play().Unread);
    }

    /// <summary>
    ///     Tyranny has you exhaust a card as your next turn starts, and Bombardment then plays itself.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void BombardmentIsMarkedWhenYouMayExhaustItFirst(bool tyranny)
    {
        using Fight fight = new();
        fight.Add(PileType.Draw, typeof(Bombardment));
        if (tyranny)
            fight.Give<TyrannyPower>(fight.You, 1);

        Assert.Equal(tyranny ? ["CARD.BOMBARDMENT"] : [], fight.Play().Unread);
    }

    /// <summary>
    ///     Cacophony hits a random enemy at every 33rd card that any player draws, and each player's next
    ///     hand holds five.
    /// </summary>
    [GameTheory]
    [InlineData(6, 1, false)]
    [InlineData(5, 1, true)]
    [InlineData(21, 4, false)]
    [InlineData(20, 4, true)]
    public void CacophonyIsMarkedOnlyWhenTheNextHandsSetItOff(int cards, int players, bool isMarked)
    {
        using Fight fight = new(2, playerCount: players);
        Deal(fight, 10);
        Count(fight, cards);

        ForecastResult result = fight.Forecast()!;

        foreach (Creature enemy in fight.Enemies)
        {
            result
                .For(CreatureMap.IdOf(enemy))
                .NotPreviewed.ShouldBe(isMarked ? ["POWER.CACOPHONY_POWER"] : []);
        }
    }

    /// <summary>
    ///     Twenty cards come with the next hands of four players. The first three add to them, and the
    ///     fourth only does so on the first turn. Nobody can say whether the next two draw.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(MachineLearningPower), 22, true)]
    [InlineData(typeof(MachineLearningPower), 23, false)]
    [InlineData(typeof(DrawCardsNextTurnPower), 22, true)]
    [InlineData(typeof(DrawCardsNextTurnPower), 23, false)]
    [InlineData(typeof(SneckoEye), 22, true)]
    [InlineData(typeof(SneckoEye), 23, false)]
    [InlineData(typeof(RingOfTheSnake), 21, false)]
    [InlineData(typeof(CentennialPuzzle), 25, true)]
    [InlineData(typeof(CentennialPuzzle), 26, false)]
    [InlineData(typeof(Pocketwatch), 25, true)]
    [InlineData(typeof(Pocketwatch), 26, false)]
    public void CacophonyCountsWhatATeammateDraws(Type held, int cards, bool isMarked)
    {
        using Fight fight = new(playerCount: 4);
        Deal(fight, 10);
        Count(fight, cards);
        Creature other = fight.Others.First();
        if (held.IsAssignableTo(typeof(RelicModel)))
            fight.GiveRelic(held, other);
        else
            fight.Give(other, held, 2);

        fight
            .Forecast()!
            .For(CreatureMap.IdOf(fight.Enemies[0]))
            .NotPreviewed.Contains("POWER.CACOPHONY_POWER")
            .ShouldBe(isMarked);
    }

    /// <summary>
    ///     A player with three cards in all can't draw five.
    /// </summary>
    [GameTheory]
    [InlineData(4, false)]
    [InlineData(3, true)]
    public void CacophonyCountsNoMoreCardsThanAPlayerHas(int cards, bool isMarked)
    {
        using Fight fight = new();
        Deal(fight, 3);
        Count(fight, cards);

        Assert.Equal(isMarked ? ["POWER.CACOPHONY_POWER"] : [], fight.Play().Unread);
    }

    /// <summary>
    ///     A card that draws has no forecast, by itself or through Game Piece, and one that has you draw
    ///     more next turn counts.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(PommelStrike), 33, true, false)]
    [InlineData(typeof(Inflame), 33, true, false)]
    [InlineData(typeof(Predator), 25, false, true)]
    [InlineData(typeof(StrikeIronclad), 25, false, false)]
    public void CacophonyCountsWhatAPlayedCardDraws(Type type, int cards, bool isRefused, bool isMarked)
    {
        using Fight fight = new(playerCount: 4);
        Deal(fight, 10);
        Count(fight, cards);
        fight.GiveRelic(typeof(GamePiece));
        CardModel card = fight.Add(PileType.Hand, type);

        Comparison round = fight.Play(card, fight.TargetFor(card));

        (round.Refused is not null).ShouldBe(isRefused);
        round.Unread.Contains("POWER.CACOPHONY_POWER").ShouldBe(isMarked);
    }

    private static void Deal(Fight fight, int cards)
    {
        foreach (Creature player in fight.Others.Prepend(fight.You))
        {
            for (int i = 0; i < cards; i++)
                fight.Add(PileType.Draw, typeof(DefendIronclad), player);
        }
    }

    private static void Count(Fight fight, int cards)
    {
        fight.Give<CacophonyPower>(fight.You, 6);
        fight.You.GetPower<CacophonyPower>()!.DynamicVars.Cards.BaseValue = cards;
    }

    /// <summary>
    ///     Two of these change only what their card costs, and the third plays it on the first turn alone.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Slither))]
    [InlineData(typeof(SlumberingEssence))]
    [InlineData(typeof(Imbued))]
    public void AnEnchantmentWithNothingToDoInTheRoundLeavesNoMark(Type enchantment)
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(DefendIronclad));
        CardCmd.Enchant(ModelDb.GetById<EnchantmentModel>(ModelDb.GetId(enchantment)).ToMutable(), card, 1);

        fight.AssertRight();
    }

    /// <summary>
    ///     Each attack that costs you HP takes 2 off your maximum too.
    /// </summary>
    [GameTheory]
    [InlineData(80, 66)]
    [InlineData(60, 46)]
    public void PaperCutsTakeMaximumHp(int hp, int left)
    {
        using Fight fight = new(2, 7);
        Fight.SetHp(fight.You, hp, 80);
        fight.Give<PaperCutsPower>(fight.Enemies[0], 2).Give<PaperCutsPower>(fight.Enemies[1], 2);

        fight.AssertRight(left);
        Assert.Equal(76, fight.You.MaxHp);
    }

    /// <summary>
    ///     Thorns kills the enemy as its attack lands, and it still takes the maximum HP.
    /// </summary>
    [GameFact]
    public void PaperCutsOutlastTheirOwner()
    {
        using Fight fight = new(2, 7);
        Fight.SetHp(fight.Enemies[0], 1, 40);
        fight.Give<PaperCutsPower>(fight.Enemies[0], 2).Give<ThornsPower>(fight.You, 3);

        Comparison comparison = fight.Play();

        Assert.Empty(comparison.Differences);
        Assert.Equal(78, fight.You.MaxHp);
    }

    /// <summary>
    ///     An enemy that runs away drops your arrow, and Twine gives you block for it before the other
    ///     enemy attacks.
    /// </summary>
    [GameFact]
    public void AnArrowComesBackFromAnEnemyThatEscapes()
    {
        using Fight fight = new(2, 10, 1, typeof(Fool));
        fight.GiveRelic(typeof(Twine)).PlayNow(fight.Add(PileType.Hand, typeof(FoolishShot)), fight.Enemies[0]);
        Creature thief = fight.Enemies[0];
        thief.Monster!.SetMoveImmediate(
            new MoveState("ESCAPE", _ => CreatureCmd.Escape(thief), new EscapeIntent())
            {
                FollowUpStateId = thief.Monster.NextMove.Id,
            }
        );
        int before = fight.You.CurrentHp;

        fight.AssertRight(before - 6);
    }

    /// <summary>
    ///     A known gap. A training dummy whose time is up drops your arrow, and the forecast misses the
    ///     block that Twine gives for it. The fight is over by then.
    /// </summary>
    [GameFact]
    public void AnArrowInADummyThatRunsOutOfTimeIsNotForecast()
    {
        using Fight fight = new(1, 0, 1, typeof(Fool));
        fight.GiveRelic(typeof(Twine)).PlayNow(fight.Add(PileType.Hand, typeof(FoolishShot)), fight.Enemies[0]);
        fight.Give<BattlewornDummyTimeLimitPower>(fight.Enemies[0], 1);

        Assert.NotEmpty(fight.Play().Differences);
        Assert.Equal(4, fight.You.Block);
        Assert.True(fight.IsOver);
    }

    /// <summary>
    ///     Poison kills an enemy with your arrow in it, and Twine gives you block for the arrow before the
    ///     other enemy attacks.
    /// </summary>
    [GameTheory]
    [InlineData(false, 70)]
    [InlineData(true, 74)]
    public void AnArrowComesBackFromADeadEnemy(bool twine, int hp)
    {
        using Fight fight = new(2, 10, 1, typeof(Fool));
        fight.PlayNow(fight.Add(PileType.Hand, typeof(FoolishShot)), fight.Enemies[0]);
        Assert.True(fight.Enemies[0].HasPower<ImpaledPower>());
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give<PoisonPower>(fight.Enemies[0], 5);
        if (twine)
            fight.GiveRelic(typeof(Twine));

        fight.AssertRight(hp);
    }

    private void Check(int minimum, IEnumerable<Type> held, Action<Fight, Type> give)
    {
        Sweep.Check(
            output,
            minimum,
            held,
            type =>
            {
                using Fight fight = new(2, 6);
                fight.Add(PileType.Hand, typeof(StrikeIronclad));
                for (int i = 0; i < 10; i++)
                    fight.Add(PileType.Draw, typeof(DefendIronclad));

                give(fight, type);
                return fight.Play();
            }
        );
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     The Block that the tooltip says would save a player, in fights with the game's own code.
/// </summary>
public class BlockToLiveTests
{
    /// <summary>
    ///     Each is a hit of 21 on 9 HP and 2 block, with something that changes what Block is worth.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(PlatingPower), 4, 7)]
    [InlineData(typeof(DemisePower), 5, 16)]
    [InlineData(typeof(DoomPower), 6, 11)]
    [InlineData(typeof(FrailPower), 2, 11)]
    public void APowerThatChangesTheRoundChangesTheBlockItTakes(Type power, int amount, int block)
    {
        using Fight fight = Dying(9, 2, 21);
        fight.Give(fight.You, power, amount);

        Needed(fight).ShouldBe(block);
    }

    [GameTheory]
    [InlineData(typeof(Orichalcum), 0, 13)]
    [InlineData(typeof(Orichalcum), 2, 11)]
    [InlineData(typeof(TungstenRod), 2, 10)]
    public void ARelicThatChangesTheRoundChangesTheBlockItTakes(Type relic, int block, int needed)
    {
        using Fight fight = Dying(9, block, 21).GiveRelic(relic);

        Needed(fight).ShouldBe(needed);
    }

    /// <summary>
    ///     The Rod takes 1 from each hit that gets through, and nothing from a hit that is blocked. So 4
    ///     missing HP take 6 Block.
    /// </summary>
    [GameFact]
    public void EveryHitCounts()
    {
        using Fight fight = Dying(8, 0, 5);
        fight.GiveRelic(typeof(TungstenRod)).Attack(fight.Enemies[0], 5, 3);

        Needed(fight).ShouldBe(6);
    }

    /// <summary>
    ///     Doom kills whoever has as much HP as Doom, and Block gives none.
    /// </summary>
    [GameFact]
    public void WhatNoBlockStopsHasNoNumber()
    {
        using Fight fight = Dying(9, 2, 21);
        fight.Give<DoomPower>(fight.You, 9);

        Needed(fight).ShouldBeNull();
    }

    /// <summary>
    ///     Any hit that gets through The Gambit kills, so the Block that saves you leaves all your HP.
    /// </summary>
    [GameFact]
    public void TheHpIsWhatTheBlockLeaves()
    {
        using Fight fight = Dying(80, 2, 21);
        fight.Give<TheGambitPower>(fight.You, 1);

        Found(fight)[CreatureMap.IdOf(fight.You)].ShouldBe((19, 80));
    }

    /// <summary>
    ///     A Lightning orb kills one enemy or the other, and the Block has to cover the worse of the two.
    /// </summary>
    [GameFact]
    public void ARoundLeftToChanceCountsTheWorstWayItCanGo()
    {
        using Fight fight = Dying(9, 0, 12, 2);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 3, 40);

        fight.Attack(fight.Enemies[0], 30, 1).AddOrb(typeof(LightningOrb), 1);

        Needed(fight).ShouldBe(22);
    }

    [GameFact]
    public void AFriendWhoDiesHasANumberToo()
    {
        using Fight fight = new(1, 21, 2);
        Creature friend = fight.Others.Single();
        Fight.SetHp(friend, 9, 80);
        friend.GainBlockInternal(7);

        IReadOnlyDictionary<CreatureId, (int Block, int Hp)> found = Found(fight);

        found.ShouldHaveSingleItem();
        found[CreatureMap.IdOf(friend)].ShouldBe((6, 1));
    }

    [GameFact]
    public void WhoeverLivesHasNoNumber()
    {
        using Fight fight = Dying(20, 2, 21);

        Found(fight).ShouldBeEmpty();
    }

    /// <summary>
    ///     Defend leaves 6 Block to find, and without it there are 11.
    /// </summary>
    [GameFact]
    public void AHoveredCardCountsForItsOwnRound()
    {
        using Fight fight = Dying(9, 2, 21);
        CardModel defend = fight.Add(PileType.Hand, typeof(DefendIronclad));
        ForecastFeed.Preview(defend, null);

        Needed(fight).ShouldBe(6);
        ForecastFeed.EndPreview();
        FeedTests.Finish();
        Shown(fight).ShouldBe(11);

        ForecastFeed.Preview(defend, null);
        FeedTests.Finish();
        Shown(fight).ShouldBe(6);
    }

    /// <summary>
    ///     The line is there before the search has begun, and a change drops the number with the forecast
    ///     that it belongs to.
    /// </summary>
    [GameFact]
    public void NothingWaitsForTheNumber()
    {
        using Fight fight = Dying(9, 2, 21);
        ForecastFeed.EndPreview();
        ForecastFeed.Restart();
        ForecastDisplay.Show(null);

        FeedTests.Finish(() => AccessTools.Field(typeof(ForecastDisplay), "shown").GetValue(null) is not null);
        Shown(fight).ShouldBeNull();
        FeedTests.IsListening().ShouldBeTrue();

        fight.You.GainBlockInternal(3);
        Needed(fight).ShouldBe(8);
        Fight.SetHp(fight.You, 80, 80);
        Needed(fight).ShouldBeNull();
    }

    /// <summary>
    ///     Makes rounds at random that can kill a player, and then gives each player the Block that the
    ///     search found. That much leaves the HP that it said, and one less is a death.
    /// </summary>
    [GameFact]
    public void ThatMuchBlockSavesAndOneLessDoesNot()
    {
        int saved = 0;
        int lost = 0;

        for (int seed = 0; seed < 150; seed++)
        {
            using Fight fight = RandomFight(new Random(seed));
            IReadOnlyDictionary<CreatureId, (int Block, int Hp)> found = Found(fight);

            foreach (Creature player in (Creature[])[fight.You, .. fight.Others])
            {
                if (found.TryGetValue(CreatureMap.IdOf(player), out (int Block, int Hp) least))
                {
                    WorstWith(fight, player, 0).ShouldBe(0, $"seed {seed}");
                    WorstWith(fight, player, least.Block - 1).ShouldBe(0, $"seed {seed}");
                    WorstWith(fight, player, least.Block).ShouldBe(least.Hp, $"seed {seed}");
                    saved++;
                }
                else if (WorstWith(fight, player, 0) == 0)
                {
                    WorstWith(fight, player, 500).ShouldBe(0, $"seed {seed}");
                    lost++;
                }
            }
        }

        saved.ShouldBeGreaterThan(60);
        lost.ShouldBeGreaterThan(0);
    }

    private static Fight RandomFight(Random random)
    {
        Type[] powers =
        [
            typeof(PlatingPower), typeof(VulnerablePower), typeof(BufferPower), typeof(RegenPower),
            typeof(ConstrictPower), typeof(DoomPower), typeof(ThornsPower), typeof(IntangiblePower),
        ];
        Type[] relics = [typeof(TungstenRod), typeof(Orichalcum), typeof(BeatingRemnant)];
        Fight fight = new(2, random.Next(1, 30), random.Next(1, 3));

        foreach (Creature player in (Creature[])[fight.You, .. fight.Others])
        {
            Fight.SetHp(player, random.Next(1, 30), 80);
            player.GainBlockInternal(random.Next(0, 2) * random.Next(1, 20));
            foreach (Type power in powers.Where(_ => random.Next(0, 5) == 0))
                fight.Give(player, power, random.Next(1, 9));
        }

        if (random.Next(0, 2) == 0)
            fight.GiveRelic(relics[random.Next(relics.Length)]);
        if (random.Next(0, 2) == 0)
            fight.Add(PileType.Hand, typeof(Burn));
        if (random.Next(0, 3) == 0)
            fight.AddOrb(typeof(LightningOrb), 3);

        return fight;
    }

    /// <summary>
    ///     Returns the least HP that <paramref name="player"/> can end on with <paramref name="more"/>
    ///     Block.
    /// </summary>
    private static int WorstWith(Fight fight, Creature player, int more)
    {
        player.GainBlockInternal(more);
        int worst = fight.Forecast()!.For(CreatureMap.IdOf(player)).WorstHp;
        player.LoseBlockInternal(more);
        return worst;
    }

    private static Fight Dying(int hp, int block, int damage, int enemies = 1)
    {
        Fight fight = new(enemies, damage);
        Fight.SetHp(fight.You, hp, 80);
        fight.You.GainBlockInternal(block);
        return fight;
    }

    /// <summary>
    ///     Returns how much more Block you need, after every frame that it takes to find out.
    /// </summary>
    private static int? Needed(Fight fight)
    {
        Found(fight);
        return Shown(fight);
    }

    private static int? Shown(Fight fight)
    {
        return Shown().TryGetValue(CreatureMap.IdOf(fight.You), out (int Block, int Hp) least) ? least.Block : null;
    }

    private static IReadOnlyDictionary<CreatureId, (int Block, int Hp)> Found(Fight fight)
    {
        if (ForecastFeed.Previewed?.CombatState != fight.You.CombatState)
            ForecastFeed.EndPreview();

        ForecastFeed.Restart();
        FeedTests.Finish();
        return Shown();
    }

    private static IReadOnlyDictionary<CreatureId, (int Block, int Hp)> Shown()
    {
        return (IReadOnlyDictionary<CreatureId, (int Block, int Hp)>)AccessTools
            .Field(typeof(ForecastDisplay), "blockToLive")
            .GetValue(null)!;
    }
}

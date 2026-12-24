using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays a card in fights made at random, where cards, powers, relics, and orbs meet that no other
///     test puts together. The number of a fight decides everything in it, so a failure comes back.
/// </summary>
public class RandomTests
{
    private static readonly Type[] characters =
    [
        typeof(Ironclad), typeof(Silent), typeof(Defect), typeof(Regent), typeof(Necrobinder), typeof(Fool),
    ];

    /// <summary>
    ///     What no fight can compare: Chosen Cheese acts once the fight is won, and nothing in the game
    ///     gives Leadership, which fails when it is asked.
    /// </summary>
    private static readonly Type[] leftOut = [typeof(ChosenCheese), typeof(LeadershipPower)];

    private readonly ITestOutputHelper output;

    public RandomTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameTheory]
    [InlineData(0, 340)]
    [InlineData(1000, 350)]
    [InlineData(2000, 355)]
    [InlineData(3000, 355)]
    public void ACardInARandomFight(int first, int minimum)
    {
        Sweep.Check(output, minimum, Enumerable.Range(first, 1000), seed => Play(seed, false));
    }

    /// <summary>
    ///     The same against the game's own encounters, up to three turns in, and sometimes with a second
    ///     player.
    /// </summary>
    [GameTheory]
    [InlineData(0, 290)]
    [InlineData(1000, 305)]
    [InlineData(2000, 293)]
    [InlineData(3000, 270)]
    public void ACardInARandomEncounter(int first, int minimum)
    {
        Sweep.Check(output, minimum, Enumerable.Range(first, 1000), seed => Play(seed, true));
    }

    /// <summary>
    ///     The same with a second player, who may be close to death and has relics, powers, and potions
    ///     too. In half of the fights nobody plays a card, because most of those have no preview.
    /// </summary>
    [GameTheory]
    [InlineData(0, 480)]
    [InlineData(1000, 470)]
    [InlineData(2000, 495)]
    [InlineData(3000, 510)]
    public void TwoPlayersInARandomEncounter(int first, int minimum)
    {
        Sweep.Check(output, minimum, Enumerable.Range(first, 1000), seed => Play(seed, true, true));
    }

    internal static Comparison? Play(int seed, bool isEncounter, bool isCoop = false)
    {
        Random random = new(seed);
        Type character = Pick(characters);
        using Fight fight = isEncounter
            ? new Fight(Pick(EncounterTests.Encounters), isCoop ? 2 : random.Next(1, 3), character)
            : new Fight(random.Next(1, 4), random.Next(3, 20), 1, character);
        List<string> story = [character.Name];

        if (isEncounter)
        {
            story.AddRange(fight.Enemies.Select(e => e.Monster!.GetType().Name));
            story.Add($"{1 + fight.Others.Count()} players");
        }

        for (int i = isEncounter ? random.Next(0, 4) : 0; i > 0; i--)
        {
            Fight.SetHp(fight.You, 80, 80);
            fight.EndTurn();
            story.Add("a turn");
            if (fight.IsOver || fight.You.IsDead)
                return null;
        }

        Fight.SetHp(fight.You, random.Next(10, 81), 80);
        fight.You.GainBlockInternal(random.Next(0, 2) * random.Next(1, 12));

        foreach (Creature enemy in fight.Enemies)
        {
            Fight.SetHp(enemy, random.Next(4, 60), isEncounter ? Math.Max(60, enemy.MaxHp) : 60);
            enemy.GainBlockInternal(random.Next(0, 2) * random.Next(1, 12));
        }

        fight.Me.PlayerCombatState!.GainStars(random.Next(0, 6));
        for (int i = random.Next(0, 3); i > 0; i--)
            fight.GiveRelic(Held(Models.All<RelicModel>()));

        for (int i = random.Next(0, 3); i > 0; i--)
            fight.Give(fight.You, Held(Models.All<PowerModel>().Except(EffectTests.ForEnemies)), random.Next(1, 5));

        // A dummy leaves when its time is up, whatever would hold the fight open for another monster.
        if (random.Next(0, 2) == 0 && !fight.Enemies[0].HasPower<BattlewornDummyTimeLimitPower>())
        {
            fight.Give(
                fight.Enemies[0],
                Held(Models.All<PowerModel>().Except(EffectTests.ForPlayers)),
                random.Next(1, 5)
            );
        }

        if (isCoop
            && fight.Others.Single() is
            {
                IsAlive: true,
            } other)
        {
            story.Add("the other has");
            Fight.SetHp(other, random.Next(1, 81), 80);
            other.GainBlockInternal(random.Next(0, 2) * random.Next(1, 12));
            for (int i = random.Next(0, 3); i > 0; i--)
                fight.GiveRelic(Held(Models.All<RelicModel>()), other);

            for (int i = random.Next(0, 3); i > 0; i--)
                fight.Give(other, Held(Models.All<PowerModel>().Except(EffectTests.ForEnemies)), random.Next(1, 5));

            if (random.Next(0, 3) == 0)
                fight.GivePotion(Held([typeof(FairyInABottle)]), Pick([fight.You, other]));
        }

        IReadOnlyList<CardModel> pool = fight
            .Me.Character.CardPool.AllCards.OrderBy(c => c.Id.ToString(), StringComparer.Ordinal)
            .ToList();

        foreach (PileType pile in new[] { PileType.Hand, PileType.Draw, PileType.Discard })
        {
            for (int i = random.Next(0, 6); i > 0; i--)
                Deal(pile);
        }

        for (int i = random.Next(0, 4); i > 0; i--)
        {
            CardModel before = Deal(PileType.Hand);
            if (fight.IsOver)
                return null;

            if (before.CanPlayTargeting(fight.TargetFor(before)))
                fight.PlayNow(before, fight.TargetFor(before));
        }

        CardModel card = Deal(PileType.Hand);
        if (fight.IsOver || fight.Enemies.Count == 0)
            return null;

        Comparison? comparison = isCoop && random.Next(0, 2) == 0 ? fight.Play() : fight.TryPlay(card);
        return comparison is null
            ? null
            : comparison with
            {
                Differences = comparison.Differences.Select(d => $"{string.Join(", ", story)}: {d}").ToList(),
            };

        T Pick<T>(IEnumerable<T> from)
        {
            List<T> all = from.ToList();
            return all[random.Next(all.Count)];
        }

        Type Held(IEnumerable<Type> from)
        {
            Type model = Pick(from.Except(leftOut));
            story.Add(model.Name);
            return model;
        }

        CardModel Deal(PileType pile)
        {
            CardModel dealt = fight.Add(pile, Pick(pool).GetType());

            if (dealt.IsUpgradable && random.Next(0, 3) == 0)
            {
                dealt.UpgradeInternal();
                dealt.FinalizeUpgradeInternal();
            }

            story.Add($"{dealt.GetType().Name}{(dealt.IsUpgraded ? "+" : "")} in {pile}");
            return dealt;
        }
    }
}

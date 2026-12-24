using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Monsters.Mocks;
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
    ///     What the forecast doesn't know: Lizard Tail brings you back, Adaptable brings an enemy back,
    ///     Nemesis gives one Intangible as its turn ends, and the dummy's time limit ends the fight.
    ///     Chosen Cheese acts once the fight is won, and nothing in the game gives Leadership, which fails
    ///     when it is asked. An enemy with Plating gains block again when you take an extra turn in the
    ///     first round.
    /// </summary>
    private static readonly Type[] leftOut =
    [
        typeof(LizardTail), typeof(AdaptablePower), typeof(NemesisPower), typeof(BattlewornDummyTimeLimitPower),
        typeof(ChosenCheese), typeof(LeadershipPower), typeof(ExtraTurnPower),
    ];

    private readonly ITestOutputHelper output;

    public RandomTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameTheory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(3000)]
    public void ACardInARandomFight(int first)
    {
        Sweep.Check(output, Enumerable.Range(first, 1000), Play);
    }

    internal static Comparison? Play(int seed)
    {
        Random random = new(seed);
        Type character = Pick(characters);
        using Fight fight = new(random.Next(1, 4), random.Next(3, 20), 1, character);
        List<string> story = [character.Name];

        Fight.SetHp(fight.You, random.Next(10, 81), 80);
        fight.You.GainBlockInternal(random.Next(0, 2) * random.Next(1, 12));

        foreach (Creature enemy in fight.Enemies)
        {
            Fight.SetHp(enemy, random.Next(4, 60), 60);
            enemy.GainBlockInternal(random.Next(0, 2) * random.Next(1, 12));
        }

        fight.Me.PlayerCombatState!.GainStars(random.Next(0, 6));
        for (int i = random.Next(0, 3); i > 0; i--)
            fight.GiveRelic(Held(Models.All<RelicModel>()));

        for (int i = random.Next(0, 3); i > 0; i--)
            fight.Give(fight.You, Held(Models.All<PowerModel>().Except(EffectTests.ForEnemies)), random.Next(1, 5));

        if (random.Next(0, 2) == 0)
        {
            fight.Give(
                fight.Enemies[0],
                Held(Models.All<PowerModel>().Except(EffectTests.ForPlayers)),
                random.Next(1, 5)
            );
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
        // An enemy that joined may gain block, and its intent doesn't say how much.
        if (fight.IsOver || fight.Enemies.Count == 0 || fight.Enemies.Any(e => e.Monster is not MockAttackMonster))
            return null;

        Comparison? comparison = fight.TryPlay(card);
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

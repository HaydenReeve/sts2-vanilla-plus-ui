using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays a card that reaches an enemy picked at random, or that a power answers once it is done.
/// </summary>
public class RandomEnemyTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } = [typeof(OnePickTwice), typeof(TwoPicks)];

    /// <summary>
    ///     Serpent Form hits a random enemy after each card, and never the one that the card has killed.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DefendIronclad), 1, 50)]
    [InlineData(typeof(DefendIronclad), 3, 50)]
    [InlineData(typeof(StrikeIronclad), 3, 50)]
    [InlineData(typeof(StrikeIronclad), 3, 6)]
    [InlineData(typeof(Thunderclap), 2, 4)]
    public void SerpentFormHitsARandomEnemy(Type card, int enemies, int hp)
    {
        using Fight fight = Start(enemies);
        Fight.SetHp(fight.Enemies[0], hp, 50);
        fight.Give<SerpentFormPower>(fight.You, 4);

        AssertRight(fight, card);
    }

    /// <summary>
    ///     These write down how many stacks there are before each card, and answer it with as many.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(AfterimagePower), typeof(DefendIronclad))]
    [InlineData(typeof(AfterimagePower), typeof(StrikeIronclad))]
    [InlineData(typeof(GravityPower), typeof(StrikeIronclad))]
    [InlineData(typeof(MonologuePower), typeof(StrikeIronclad))]
    [InlineData(typeof(StormPower), typeof(Inflame))]
    [InlineData(typeof(SubroutinePower), typeof(Inflame))]
    public void APowerAnswersWithTheStacksItHadBefore(Type power, Type card)
    {
        using Fight fight = Start(2);
        fight.Give(fight.You, power, 3);

        AssertRight(fight, card);
    }

    /// <summary>
    ///     The same, for a power that an enemy has from you. It may die from it, or from the card.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StranglePower), 50)]
    [InlineData(typeof(StranglePower), 8)]
    [InlineData(typeof(StranglePower), 6)]
    [InlineData(typeof(OblivionPower), 50)]
    public void APowerOnAnEnemyAnswersYourCard(Type power, int hp)
    {
        using Fight fight = Start(2);
        Fight.SetHp(fight.Enemies[0], hp, 50);
        fight.Give(fight.Enemies[0], power, 3);

        AssertRight(fight, typeof(StrikeIronclad));
    }

    /// <summary>
    ///     Kusarigama hits a random enemy after every third attack.
    /// </summary>
    [GameFact]
    public void KusarigamaHitsARandomEnemy()
    {
        using Fight fight = Start(2);
        fight.GiveRelic(typeof(Kusarigama));
        for (int i = 0; i < 2; i++)
            fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        fight.Me.PlayerCombatState!.Energy = 3;
        AssertRight(fight, typeof(StrikeIronclad));

        fight.Enemies.Sum(e => 50 - e.CurrentHp).ShouldBe((3 * 6) + 6);
    }

    /// <summary>
    ///     Bouncing Flask picks an enemy for each of its doses. The made-up cards use one pick twice, and
    ///     hit two picks once both are made.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(BouncingFlask), false)]
    [InlineData(typeof(OnePickTwice), true)]
    [InlineData(typeof(TwoPicks), true)]
    public void OnlyTheNextStepReachesAPick(Type card, bool isRefused)
    {
        using Fight fight = Start(2);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, card))!;

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    private static Fight Start(int enemies)
    {
        Fight fight = new(enemies);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 50, 50);

        return fight;
    }

    /// <summary>
    ///     Plays <paramref name="card"/> and the rest of the round, and fails unless the forecast was
    ///     whole and right.
    /// </summary>
    private static void AssertRight(Fight fight, Type card)
    {
        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, card))!;
        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBeEmpty();
    }

    private sealed class OnePickTwice() : CardModel(1, CardType.Skill, CardRarity.Common, TargetType.Self)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Creature? enemy = Owner.RunState.Rng.CombatTargets.NextItem(CombatState!.HittableEnemies);
            await CreatureCmd.Damage(choiceContext, enemy!, 3m, ValueProp.Unpowered, Owner.Creature);
            await PowerCmd.Apply<VulnerablePower>(choiceContext, enemy!, 1m, Owner.Creature, this);
        }
    }

    private sealed class TwoPicks() : CardModel(1, CardType.Skill, CardRarity.Common, TargetType.Self)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Creature? first = Owner.RunState.Rng.CombatTargets.NextItem(CombatState!.HittableEnemies);
            Creature? second = Owner.RunState.Rng.CombatTargets.NextItem(CombatState!.HittableEnemies);
            await CreatureCmd.Damage(choiceContext, first!, 3m, ValueProp.Unpowered, Owner.Creature);
            await CreatureCmd.Damage(choiceContext, second!, 4m, ValueProp.Unpowered, Owner.Creature);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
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
///     Plays a card while something answers the end of its attack.
/// </summary>
public class AttackAnswerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
        [typeof(GuardPower), typeof(HitThenSlam), typeof(TwoAttacks), typeof(HitOverBlock)];

    /// <summary>
    ///     Vigor adds 4 to each hit of one attack, and the attack uses it up.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), 6 + 4, 0)]
    [InlineData(typeof(TwinStrike), 2 * (5 + 4), 0)]
    [InlineData(typeof(Bash), 8 + 4, 0)]
    [InlineData(typeof(Thunderclap), 4 + 4, 0)]
    [InlineData(typeof(DefendIronclad), 0, 4)]
    public void AnAttackUsesUpVigor(Type card, int damage, int left)
    {
        using Fight fight = Start();
        fight.Give<VigorPower>(fight.You, 4);

        AssertRight(fight, card);

        fight.Enemies[0].CurrentHp.ShouldBe(200 - damage);
        fight.You.GetPowerAmount<VigorPower>().ShouldBe(left);
    }

    /// <summary>
    ///     Gigantification triples one attack for each of its stacks.
    /// </summary>
    [GameFact]
    public void AnAttackUsesUpOneStack()
    {
        using Fight fight = Start();
        fight.Give<GigantificationPower>(fight.You, 2);

        AssertRight(fight, typeof(StrikeIronclad));

        fight.Enemies[0].CurrentHp.ShouldBe(200 - 18);
        fight.You.GetPowerAmount<GigantificationPower>().ShouldBe(1);
    }

    /// <summary>
    ///     Bone Flute gives you block for an attack of Osty, and none for your own.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Unleash))]
    [InlineData(typeof(StrikeIronclad))]
    public void OnlyAnAttackOfOstyGivesBlock(Type card)
    {
        using Fight fight = Start();
        fight.SummonOsty(10).GiveRelic(typeof(BoneFlute));

        AssertRight(fight, card);
    }

    /// <summary>
    ///     Centennial Puzzle draws three cards the first time you are hurt, which a card that only hits
    ///     enemies never does.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad))]
    [InlineData(typeof(Thunderclap))]
    [InlineData(typeof(SwordBoomerang))]
    public void WhatAnswersAHitOnYouLeavesACardThatHitsEnemies(Type card)
    {
        using Fight fight = Start();
        fight.GiveRelic(typeof(CentennialPuzzle));

        AssertRight(fight, card);
    }

    /// <summary>
    ///     The block comes between the two hits of one card, and its second hit counts it. Another card
    ///     makes two attacks, and the third reads the block before it attacks.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(HitThenSlam), true)]
    [InlineData(typeof(TwoAttacks), true)]
    [InlineData(typeof(HitOverBlock), false)]
    public void ACardThatGoesByTheAnswerIsRefused(Type card, bool isRefused)
    {
        using Fight fight = Start();
        fight.Give<GuardPower>(fight.You, 3);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, card))!;

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    private static Fight Start()
    {
        Fight fight = new(2);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 200, 200);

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

    /// <summary>
    ///     Gives its owner block after each of their attacks.
    /// </summary>
    private sealed class GuardPower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterAttack(PlayerChoiceContext choiceContext, AttackCommand command)
        {
            if (command.Attacker == Owner)
                await CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }

    private sealed class HitThenSlam() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await DamageCmd.Attack(4m).FromCard(this, cardPlay).Targeting(cardPlay.Target!).Execute(choiceContext);
            await CreatureCmd.Damage(
                choiceContext,
                cardPlay.Target!,
                Owner.Creature.Block,
                ValueProp.Unpowered,
                this,
                cardPlay
            );
        }
    }

    private sealed class TwoAttacks() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await DamageCmd.Attack(4m).FromCard(this, cardPlay).Targeting(cardPlay.Target!).Execute(choiceContext);
            await DamageCmd.Attack(3m).FromCard(this, cardPlay).Targeting(cardPlay.Target!).Execute(choiceContext);
        }
    }

    private sealed class HitOverBlock() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await DamageCmd
                .Attack(4m + Owner.Creature.Block)
                .FromCard(this, cardPlay)
                .Targeting(cardPlay.Target!)
                .Execute(choiceContext);
            await PowerCmd.Apply<VulnerablePower>(choiceContext, cardPlay.Target!, 1m, Owner.Creature, this);
        }
    }
}

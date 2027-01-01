using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds with another mod's powers that do something when a creature is hit, when one dies,
///     or as they go.
/// </summary>
public class ModdedAnswerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(CounterPower), typeof(LashPower), typeof(AvengePower), typeof(OmenPower), typeof(BoomPower),
        typeof(VendettaPower), typeof(FusePower), typeof(BequestPower), typeof(LateBequestPower),
        typeof(HastyFusePower), typeof(CarefulFusePower), typeof(LonelyFusePower), typeof(LastingFusePower),
        typeof(AlarmPower), typeof(SecondWindPower), typeof(RescuePower),
    ];

    /// <summary>
    ///     You lose 10 HP, and hit back with a Strike or with an attack. Nobody follows either.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(CounterPower), 34)]
    [InlineData(typeof(LashPower), 36)]
    public void AnAttackThatAnswersAHitLeavesAMark(Type power, int hp)
    {
        using Fight fight = new();
        fight.Give(fight.You, power, 4);

        AssertMarked(fight.Play(), power);

        fight.EndTurn().Enemies[0].CurrentHp.ShouldBe(hp);
    }

    [GameFact]
    public void AnAttackThatWaitsForAHitLeavesNoMarkWithoutOne()
    {
        using Fight fight = new(damage: 0);
        fight.Attack(fight.Enemies[0], 0, 0).Give<CounterPower>(fight.You, 4);

        fight.AssertRight(80);
    }

    /// <summary>
    ///     Poison kills the first enemy, and the power then plays a Strike on the other.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(AvengePower))]
    [InlineData(typeof(OmenPower))]
    public void ACardThatAnswersADeathLeavesAMark(Type power)
    {
        using Fight fight = new(2);
        Creature other = fight.Enemies[1];
        fight.Give(fight.You, power, 4).Give<PoisonPower>(fight.Enemies[0], 50);

        AssertMarked(fight.Play(), power);

        fight.EndTurn();
        other.CurrentHp.ShouldBe(34);
    }

    /// <summary>
    ///     The enemy names itself as the dealer of the damage, and the game lets the dead deal none.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DoomPower), 60)]
    [InlineData(typeof(PoisonPower), 70)]
    public void ADeadDealerDealsNoDamage(Type cause, int hp)
    {
        using Fight fight = new(2);
        fight.Give(fight.Enemies[0], cause, 99).Give<BoomPower>(fight.Enemies[0], 4);

        fight.AssertRight(hp);
    }

    /// <summary>
    ///     The power on you names whoever gave it to you as its dealer. That is the first enemy, and you
    ///     killed it before the round.
    /// </summary>
    [GameFact]
    public void ADealerWhoDiedEarlierDealsNoDamage()
    {
        using Fight fight = new(2);
        Creature dealer = fight.Enemies[0];
        Fight.SetHp(dealer, 1, 40);
        fight.Give<VendettaPower>(fight.You, 4);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), dealer);

        fight.AssertRight(70);
    }

    /// <summary>
    ///     The power loses a stack as your turn ends. It hits every enemy for 7 when it goes.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(FusePower), 1, 33)]
    [InlineData(typeof(FusePower), 2, 40)]
    [InlineData(typeof(HastyFusePower), 1, 33)]
    public void APowerThatHitsAsItGoesIsForecast(Type power, int turns, int hp)
    {
        using Fight fight = new(2);
        fight.Give(fight.You, power, turns);

        fight.AssertRight(60);

        fight.Enemies.ShouldAllBe(e => e.CurrentHp == hp);
    }

    /// <summary>
    ///     The enemy kills the other player before the power has worn off. It hits the enemy as it goes
    ///     with them.
    /// </summary>
    [GameFact]
    public void APowerThatHitsAsItsOwnerDiesIsForecast()
    {
        using Fight fight = new(playerCount: 2);
        Creature other = fight.Others.Single();
        Fight.SetHp(other, 5, 80);
        fight.Give<FusePower>(other, 9);

        fight.AssertRight(70);

        fight.Enemies[0].CurrentHp.ShouldBe(33);
    }

    /// <summary>
    ///     One looks whether its owner is dead, one stays with them, and one only stops listening.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(CarefulFusePower))]
    [InlineData(typeof(LastingFusePower))]
    [InlineData(typeof(AlarmPower))]
    public void APowerThatDoesNothingAsItsOwnerDiesLeavesNoMark(Type power)
    {
        using Fight fight = new(playerCount: 2);
        Creature other = fight.Others.Single();
        Fight.SetHp(other, 5, 80);
        fight.Give(other, power, 9);

        fight.AssertRight(70);

        fight.Enemies[0].CurrentHp.ShouldBe(40);
    }

    /// <summary>
    ///     The power only makes up its mind to save you as you die.
    /// </summary>
    [GameTheory]
    [InlineData(5, true, 20)]
    [InlineData(80, false, 70)]
    public void WhatDecidesAsYouDieWhetherToSaveYouLeavesAMark(int hp, bool isMarked, int left)
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, hp, 80);
        fight.Give<SecondWindPower>(fight.You, 20);

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.Count.ShouldBe(isMarked ? 1 : 0);
        fight.You.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     The Poison kills the first enemy. The game has taken that out of the fight before its power
    ///     goes, so the power finds nobody to hit.
    /// </summary>
    [GameFact]
    public void APowerOfAnEnemyFindsNobodyOnceThatIsDead()
    {
        using Fight fight = new(2);
        fight.Give<LonelyFusePower>(fight.Enemies[0], 9).Give<PoisonPower>(fight.Enemies[0], 50);

        fight.AssertRight(70);
    }

    /// <summary>
    ///     The first enemy would kill the other player, whose power then weakens both enemies. The second
    ///     one hits you for less.
    /// </summary>
    [GameFact]
    public void WhatActsOnOthersAsItSavesItsOwnerMarksThemToo()
    {
        using Fight fight = new(2, playerCount: 2);
        Creature other = fight.Others.Single();
        Fight.SetHp(other, 5, 80);
        fight.Give<RescuePower>(other, 50);

        fight.Play().Differences.ShouldBeEmpty();
        fight.Forecast()!.For(CreatureMap.IdOf(fight.You)).NotPreviewed.ShouldNotBeEmpty();

        fight.EndTurn().You.CurrentHp.ShouldBe(63);
    }

    /// <summary>
    ///     It gives the enemies Strength as it goes, before they attack or once they have.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(BequestPower), 1, true, 54)]
    [InlineData(typeof(BequestPower), 2, false, 60)]
    [InlineData(typeof(LateBequestPower), 1, false, 60)]
    public void APowerThatGivesAnotherAsItGoesLeavesAMarkOnlyInTime(Type power, int turns, bool isMarked, int hp)
    {
        using Fight fight = new(2);
        fight.Give(fight.You, power, turns);

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.Count.ShouldBe(isMarked ? 1 : 0);
        if (isMarked)
            fight.EndTurn();
        fight.You.CurrentHp.ShouldBe(hp);
    }

    private static void AssertMarked(Comparison comparison, Type power)
    {
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBe([ModelDb.GetId(power).ToString()]);
    }

    private abstract class Answer : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        protected Task Strike(PlayerChoiceContext choiceContext, Creature target)
        {
            return CardCmd.AutoPlay(choiceContext, CombatState.CreateCard<StrikeIronclad>(Owner.Player!), target);
        }
    }

    private sealed class CounterPower : Answer
    {
        public override async Task AfterDamageReceived(
            PlayerChoiceContext choiceContext,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource
        )
        {
            if (target == Owner && dealer is not null)
                await Strike(choiceContext, dealer);
        }
    }

    private sealed class LashPower : Answer
    {
        public override async Task AfterDamageReceived(
            PlayerChoiceContext choiceContext,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource
        )
        {
            if (target == Owner && dealer is not null)
            {
                await DamageCmd
                    .Attack(Amount)
                    .FromCard(CombatState.CreateCard<StrikeIronclad>(Owner.Player!), null)
                    .Targeting(dealer)
                    .Execute(choiceContext);
            }
        }
    }

    private sealed class AvengePower : Answer
    {
        public override async Task AfterDeath(
            PlayerChoiceContext choiceContext,
            Creature creature,
            CardModel? source,
            bool wasRemovalPrevented,
            float deathAnimLength
        )
        {
            if (creature.IsEnemy)
                await Strike(choiceContext, CombatState.HittableEnemies.First());
        }
    }

    private sealed class OmenPower : Answer
    {
        public override async Task BeforeDeath(Creature creature)
        {
            if (creature.IsEnemy)
                await Strike(new BlockingPlayerChoiceContext(), CombatState.HittableEnemies.First(e => e != creature));
        }
    }

    private sealed class BoomPower : Answer
    {
        public override async Task AfterDeath(
            PlayerChoiceContext choiceContext,
            Creature creature,
            CardModel? source,
            bool wasRemovalPrevented,
            float deathAnimLength
        )
        {
            if (creature == Owner)
                await CreatureCmd.Damage(choiceContext, CombatState.PlayerCreatures, Amount, ValueProp.Move, Owner);
        }
    }

    private sealed class VendettaPower : Answer
    {
        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == CombatSide.Player)
                await CreatureCmd.Damage(choiceContext, Owner, Amount, ValueProp.Unpowered, Applier, null, null);
        }
    }

    /// <summary>Loses a stack as a turn ends.</summary>
    private abstract class Brief : Answer
    {
        protected virtual CombatSide Turn => CombatSide.Player;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == Turn)
                await Wane(choiceContext);
        }

        protected virtual Task Wane(PlayerChoiceContext choiceContext)
        {
            return PowerCmd.Decrement(this);
        }
    }

    private class FusePower : Brief
    {
        public override async Task AfterRemoved(Creature oldOwner)
        {
            await CreatureCmd.Damage(
                new ThrowingPlayerChoiceContext(),
                oldOwner.CombatState!.GetOpponentsOf(oldOwner),
                7m,
                ValueProp.Unpowered,
                null,
                null,
                null
            );
        }
    }

    private class BequestPower : Brief
    {
        public override async Task AfterRemoved(Creature oldOwner)
        {
            await PowerCmd.Apply<StrengthPower>(
                new ThrowingPlayerChoiceContext(),
                oldOwner.CombatState!.GetOpponentsOf(oldOwner),
                3m,
                null,
                null
            );
        }
    }

    private sealed class LateBequestPower : BequestPower
    {
        protected override CombatSide Turn => CombatSide.Enemy;
    }

    private sealed class HastyFusePower : FusePower
    {
        protected override Task Wane(PlayerChoiceContext choiceContext)
        {
            return PowerCmd.ModifyAmount(choiceContext, this, -3m, null, null);
        }
    }

    private sealed class CarefulFusePower : FusePower
    {
        public override Task AfterRemoved(Creature oldOwner)
        {
            return oldOwner.IsDead ? Task.CompletedTask : base.AfterRemoved(oldOwner);
        }
    }

    private sealed class LonelyFusePower : FusePower
    {
        public override Task AfterRemoved(Creature oldOwner)
        {
            return oldOwner.CombatState is null ? Task.CompletedTask : base.AfterRemoved(oldOwner);
        }
    }

    private sealed class LastingFusePower : FusePower
    {
        public override bool ShouldPowerBeRemovedAfterOwnerDeath()
        {
            return false;
        }
    }

    /// <summary>
    ///     Gives its owner block when the alarm rings, which waits for the end of the fight.
    /// </summary>
    private sealed class AlarmPower : Answer
    {
        private static event Action? Rang;

        public override Task AfterApplied(Creature? applier, CardModel? cardSource)
        {
            Rang += OnRang;
            return Task.CompletedTask;
        }

        public override Task AfterRemoved(Creature oldOwner)
        {
            Rang -= OnRang;
            return Task.CompletedTask;
        }

        public override Task AfterCombatEnd(CombatRoom room)
        {
            Rang?.Invoke();
            return Task.CompletedTask;
        }

        private void OnRang()
        {
            _ = CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }

    /// <summary>
    ///     Saves its owner once, and leaves them with as much HP as it has stacks.
    /// </summary>
    private class SecondWindPower : Answer
    {
        private bool isReady;

        public override Task BeforeDeath(Creature creature)
        {
            isReady = creature == Owner;
            return Task.CompletedTask;
        }

        public override bool ShouldDie(Creature creature)
        {
            return creature != Owner || !isReady;
        }

        public override async Task AfterPreventingDeath(Creature creature)
        {
            isReady = false;
            await CreatureCmd.Heal(creature, Amount);
        }
    }

    private sealed class RescuePower : SecondWindPower
    {
        public override async Task AfterPreventingDeath(Creature creature)
        {
            await base.AfterPreventingDeath(creature);
            await PowerCmd.Apply<WeakPower>(
                new ThrowingPlayerChoiceContext(),
                creature.CombatState!.GetOpponentsOf(creature),
                2m,
                creature,
                null
            );
        }
    }
}

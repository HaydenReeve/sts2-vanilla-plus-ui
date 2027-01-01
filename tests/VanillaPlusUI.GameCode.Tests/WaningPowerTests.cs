using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn with another mod's powers that hurt their owner, and go on with something else
///     when that leaves the owner alive.
/// </summary>
public class WaningPowerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(ScaldPower), typeof(ScabPower), typeof(GrudgePower), typeof(FesterPower), typeof(SpitePower),
    ];

    /// <summary>
    ///     Scald hurts an enemy as its turn starts, before it attacks you for 10. Doom counts what that
    ///     leaves as the enemy's turn ends.
    /// </summary>
    [GameTheory]
    [InlineData(129, 0, 0, 119, 70)]
    [InlineData(8, 0, 0, 0, 80)]
    [InlineData(38, 30, 0, 0, 70)]
    [InlineData(39, 30, 0, 31, 70)]
    [InlineData(129, 0, 1, 128, 70)]
    public void AnEnemyLosesHpBeforeItActs(int hp, int doom, int intangible, int left, int yours)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, hp, 200);
        fight.Give<ScaldPower>(enemy, 8).Give<DoomPower>(enemy, doom).Give<IntangiblePower>(enemy, intangible);

        fight.AssertRight(yours);

        enemy.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     It hits you as your turn ends, and uses up your block before the enemy attacks for 10.
    /// </summary>
    [GameTheory]
    [InlineData(80, 0, 62)]
    [InlineData(80, 5, 67)]
    [InlineData(80, 12, 74)]
    [InlineData(8, 0, 0)]
    public void YouLoseHpAsYourTurnEnds(int hp, int block, int left)
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, hp, 80);
        fight.You.GainBlockInternal(block);
        fight.Give<ScaldPower>(fight.You, 8);

        fight.AssertRight(left);
    }

    /// <summary>
    ///     It loses a stack each time. The enemy loses 10 HP, then 9, and then 8.
    /// </summary>
    [GameFact]
    public void EachRoundTakesLess()
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        fight.Give<ScaldPower>(enemy, 10);

        foreach (int left in (int[])[30, 21, 13])
        {
            fight.AssertRight();
            enemy.CurrentHp.ShouldBe(left);
        }
    }

    /// <summary>
    ///     Scald and Poison act in the order the enemy gained them. Scald hits for 10 before the Poison,
    ///     and for 9 after it.
    /// </summary>
    [GameTheory]
    [InlineData(0, 10, 109)]
    [InlineData(10, 0, 110)]
    public void PoisonWaitsItsTurn(int before, int after, int left)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 129, 200);
        fight.Give<PoisonPower>(enemy, before).Give<ScaldPower>(enemy, 8).Give<PoisonPower>(enemy, after);

        fight.AssertRight();

        enemy.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     Scald hurts Osty as your turn ends. The enemy then attacks you for 10, and Osty takes what he
    ///     can of that if he still stands.
    /// </summary>
    [GameTheory]
    [InlineData(30, 30 - 8 - 10, 80)]
    [InlineData(12, 0, 80 - 6)]
    [InlineData(8, 0, 80 - 10)]
    public void OstyLosesHpBeforeHeTakesAHitForYou(int hp, int left, int yours)
    {
        using Fight fight = new();
        fight.SummonOsty(hp);
        Creature osty = fight.Me.Osty!;
        fight.Give<ScaldPower>(osty, 8);

        fight.AssertRight(yours);

        osty.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     The game leaves Osty out of whose turn ends, so his Plating doesn't give him block.
    /// </summary>
    [GameFact]
    public void OstyOnlyActsForAPowerThatAsksNobody()
    {
        using Fight fight = new(damage: 0);
        fight.SummonOsty(30).Give<PlatingPower>(fight.Me.Osty!, 4).Give<ScaldPower>(fight.Me.Osty!, 8);

        fight.AssertRight();

        fight.Me.Osty!.CurrentHp.ShouldBe(30 - 8);
    }

    /// <summary>
    ///     Osty only steps in for an attack, and Scald isn't one.
    /// </summary>
    [GameFact]
    public void OstyDoesNotTakeWhatHurtsYou()
    {
        using Fight fight = new();
        fight.SummonOsty(30);
        fight.Give<ScaldPower>(fight.You, 8);

        fight.AssertRight(80 - 8);

        fight.Me.Osty!.CurrentHp.ShouldBe(30 - 10);
    }

    /// <summary>
    ///     Scab also gives its owner a power that nobody can follow. Fester goes by its owner's Strength
    ///     once the hit has landed, and Spite answers the hit with more of that.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(ScabPower), false, true)]
    [InlineData(typeof(FesterPower), false, false)]
    [InlineData(typeof(FesterPower), true, true)]
    public void WhatCannotBeFollowedStaysInDoubt(Type power, bool isSpiteful, bool isInDoubt)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        fight.Give(enemy, power, 8).Give<SpitePower>(enemy, isSpiteful ? 1 : 0);

        (fight.Forecast()!.For(CreatureMap.IdOf(enemy)).NotPreviewed.Count > 0).ShouldBe(isInDoubt);
        if (!isInDoubt)
            fight.AssertRight();
    }

    /// <summary>
    ///     Calls the game for every power, as a mod's own helper does. Only its caller says which power it
    ///     gives, and to whom.
    /// </summary>
    private static class Helper
    {
        public static Task Give<T>(Creature target, decimal amount) where T : PowerModel
        {
            return PowerCmd.Apply<T>(new ThrowingPlayerChoiceContext(), target, amount, null, null);
        }
    }

    private abstract class Waning : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override Task AfterSideTurnStart(
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            return side == CombatSide.Enemy && Owner.Side == side ? Act(ValueProp.Unblockable) : Task.CompletedTask;
        }

        public override Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            return side == CombatSide.Player && Owner.Side == side ? Act(default(ValueProp)) : Task.CompletedTask;
        }

        private async Task Act(ValueProp props)
        {
            if (Amount <= 0 || !Owner.IsAlive)
                return;

            int lost = Math.Max(Amount, (Owner.CurrentHp * Amount) / 100);
            await CreatureCmd.Damage(
                new ThrowingPlayerChoiceContext(),
                Owner,
                lost,
                ValueProp.Unpowered | props,
                null,
                null
            );

            if (Owner.IsAlive)
                await Survive();
            else
                await Cmd.CustomScaledWait(0.1f, 0.2f);
        }

        protected abstract Task Survive();
    }

    private sealed class ScaldPower : Waning
    {
        protected override Task Survive()
        {
            return Helper.Give<ScaldPower>(Owner, -1m);
        }
    }

    private sealed class ScabPower : Waning
    {
        protected override Task Survive()
        {
            return Helper.Give<GrudgePower>(Owner, 1m);
        }
    }

    private sealed class FesterPower : Waning
    {
        protected override Task Survive()
        {
            return Helper.Give<FesterPower>(Owner, -1m - Owner.GetPowerAmount<StrengthPower>());
        }
    }

    /// <summary>
    ///     Hits every player as its owner's turn ends.
    /// </summary>
    private sealed class GrudgePower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == Owner.Side)
                await CreatureCmd.Damage(choiceContext, CombatState.PlayerCreatures, 3m, ValueProp.Unpowered, Owner);
        }
    }

    /// <summary>
    ///     Makes its owner stronger each time that it is hurt.
    /// </summary>
    private sealed class SpitePower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override Task AfterDamageReceived(
            PlayerChoiceContext choiceContext,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource
        )
        {
            return target == Owner && result.UnblockedDamage > 0
                ? Helper.Give<StrengthPower>(Owner, Amount)
                : Task.CompletedTask;
        }
    }
}

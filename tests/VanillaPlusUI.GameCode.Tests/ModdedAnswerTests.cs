using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds with another mod's powers that do something when a creature is hit, when one dies, or
///     as they go.
/// </summary>
public class ModdedAnswerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(CounterPower), typeof(LashPower), typeof(AvengePower), typeof(OmenPower), typeof(BoomPower),
        typeof(FusePower), typeof(BequestPower),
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
    ///     The power loses a stack as your turn ends. It hits every enemy for 7 when it goes.
    /// </summary>
    [GameTheory]
    [InlineData(1, 33)]
    [InlineData(2, 40)]
    public void APowerThatHitsAsItGoesIsForecast(int turns, int hp)
    {
        using Fight fight = new(2);
        fight.Give<FusePower>(fight.You, turns);

        fight.AssertRight(60);

        fight.Enemies.ShouldAllBe(e => e.CurrentHp == hp);
    }

    /// <summary>
    ///     The enemy kills the other player before the power has worn off. It hits the enemy as it goes with
    ///     them.
    /// </summary>
    [GameFact]
    public void APowerThatHitsAsItsOwnerDiesLeavesAMark()
    {
        using Fight fight = new(playerCount: 2);
        Creature other = fight.Others.Single();
        Fight.SetHp(other, 5, 80);
        fight.Give<FusePower>(other, 9);

        AssertMarked(fight.Play(), typeof(FusePower));

        fight.EndTurn().Enemies[0].CurrentHp.ShouldBe(33);
    }

    /// <summary>
    ///     It gives the enemies Strength as it goes, before they attack.
    /// </summary>
    [GameTheory]
    [InlineData(1, 54)]
    [InlineData(2, 60)]
    public void APowerThatGivesAnotherAsItGoesLeavesAMarkOnlyThen(int turns, int hp)
    {
        using Fight fight = new(2);
        fight.Give<BequestPower>(fight.You, turns);

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.Count.ShouldBe(turns == 1 ? 1 : 0);
        if (turns == 1)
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

    /// <summary>
    ///     Loses a stack as the players' turn ends.
    /// </summary>
    private abstract class Brief : Answer
    {
        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == CombatSide.Player)
                await PowerCmd.Decrement(this);
        }
    }

    private sealed class FusePower : Brief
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

    private sealed class BequestPower : Brief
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
}

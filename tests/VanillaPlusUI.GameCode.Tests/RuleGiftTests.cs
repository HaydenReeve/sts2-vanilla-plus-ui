using System;
using System.Collections.Generic;
using System.Linq;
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

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds where a rule of the run gives every enemy a power.
/// </summary>
public class RuleGiftTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(ToxinRule), typeof(LateToxinRule), typeof(SqueezeRule), typeof(GreaseRule), typeof(ThiefPower),
        typeof(WitnessPower), typeof(SparklePower),
    ];

    /// <summary>
    ///     The Poison kills the first enemy before it attacks you for 10. Constrict would only kill it
    ///     afterwards, and so would Poison that it gets once it has attacked.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(ToxinRule), 70, true)]
    [InlineData(typeof(SqueezeRule), 60, false)]
    [InlineData(typeof(LateToxinRule), 60, false)]
    public void OnlyPoisonBeforeTheMoveCastsDoubtOnYou(Type rule, int hp, bool isInDoubt)
    {
        using Fight fight = new(2, rule: rule);
        Fight.SetHp(fight.Enemies[0], 2, 40);

        IsInDoubt(fight).ShouldBe(isInDoubt);

        fight.Play().Differences.ShouldBeEmpty();
        if (isInDoubt)
            fight.EndTurn();
        fight.You.CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     A power of yours raises what each enemy gains by one, and gives you 3 block for it. The last only
    ///     lights up.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(ThiefPower), 66, true)]
    [InlineData(typeof(WitnessPower), 66, true)]
    [InlineData(typeof(SparklePower), 60, false)]
    public void APowerThatChangesWhatARuleGivesCastsDoubtOnYou(Type power, int hp, bool isInDoubt)
    {
        using Fight fight = new(2, rule: typeof(GreaseRule));
        fight.Give(fight.You, power, 1);

        IsInDoubt(fight).ShouldBe(isInDoubt);

        fight.Play().Differences.ShouldBeEmpty();
        if (isInDoubt)
            fight.EndTurn();
        fight.You.CurrentHp.ShouldBe(hp);
    }

    private static bool IsInDoubt(Fight fight)
    {
        CreatureForecast you = fight.Forecast()!.For(CreatureMap.IdOf(fight.You));
        return you.NotPreviewed.Count > 0;
    }

    /// <summary>
    ///     Gives every enemy a power right before their turn starts.
    /// </summary>
    private abstract class GiftRule : ModifierModel
    {
        public override async Task BeforeSideTurnStart(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            if (side != CombatSide.Enemy)
                return;

            foreach (Creature enemy in combatState.Enemies.ToList())
                await Give(choiceContext, enemy);
        }

        protected abstract Task Give(PlayerChoiceContext context, Creature enemy);
    }

    private sealed class ToxinRule : GiftRule
    {
        protected override Task Give(PlayerChoiceContext context, Creature enemy)
        {
            return PowerCmd.Apply<PoisonPower>(context, enemy, 3m, enemy, null);
        }
    }

    private sealed class SqueezeRule : GiftRule
    {
        protected override Task Give(PlayerChoiceContext context, Creature enemy)
        {
            return PowerCmd.Apply<ConstrictPower>(context, enemy, 3m, enemy, null);
        }
    }

    private sealed class GreaseRule : GiftRule
    {
        protected override Task Give(PlayerChoiceContext context, Creature enemy)
        {
            return PowerCmd.Apply<SlipperyPower>(context, enemy, 3m, enemy, null);
        }
    }

    /// <summary>
    ///     Poisons every enemy right before their turn ends.
    /// </summary>
    private sealed class LateToxinRule : ModifierModel
    {
        public override async Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side != CombatSide.Enemy)
                return;

            foreach (Creature enemy in participants.ToList())
                await PowerCmd.Apply<PoisonPower>(choiceContext, enemy, 3m, enemy, null);
        }
    }

    /// <summary>
    ///     Adds one to what an enemy gains.
    /// </summary>
    private abstract class Meddler : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        protected Task Shield()
        {
            return CreatureCmd.GainBlock(Owner, 3m, ValueProp.Unpowered, null);
        }
    }

    private sealed class ThiefPower : Meddler
    {
        public override bool TryModifyPowerAmountReceived(
            PowerModel canonicalPower,
            Creature target,
            decimal amount,
            Creature? applier,
            out decimal modifiedAmount
        )
        {
            modifiedAmount = target.IsEnemy ? amount + 1m : amount;
            return target.IsEnemy;
        }

        public override Task AfterModifyingPowerAmountReceived(PowerModel power)
        {
            return Shield();
        }
    }

    private sealed class WitnessPower : Meddler
    {
        public override decimal ModifyPowerAmountGivenAdditive(
            PowerModel power,
            Creature giver,
            decimal amount,
            Creature? target,
            CardModel? cardSource
        )
        {
            return giver.IsEnemy ? 1m : 0m;
        }

        public override Task AfterModifyingPowerAmountGiven(PowerModel power)
        {
            return Shield();
        }
    }

    private sealed class SparklePower : Meddler
    {
        public override bool TryModifyPowerAmountReceived(
            PowerModel canonicalPower,
            Creature target,
            decimal amount,
            Creature? applier,
            out decimal modifiedAmount
        )
        {
            modifiedAmount = target.IsEnemy ? amount + 1m : amount;
            return target.IsEnemy;
        }

        public override Task AfterModifyingPowerAmountReceived(PowerModel power)
        {
            Flash();
            return Task.CompletedTask;
        }
    }
}

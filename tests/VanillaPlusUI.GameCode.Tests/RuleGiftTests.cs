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
        typeof(ToxinRule), typeof(LateToxinRule), typeof(SqueezeRule), typeof(EmberRule), typeof(TrapRule),
        typeof(GreaseRule), typeof(ThiefPower), typeof(WitnessPower), typeof(SparklePower), typeof(SelfishPower),
        typeof(EmberPower),
    ];

    /// <summary>
    ///     The Poison kills the first enemy before it attacks you for 10. Constrict would only kill it
    ///     afterwards, and so would another mod's power of that kind, and Poison that it gets once it has
    ///     attacked.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(ToxinRule), 70, true)]
    [InlineData(typeof(SqueezeRule), 60, false)]
    [InlineData(typeof(EmberRule), 60, false)]
    [InlineData(typeof(LateToxinRule), 60, false)]
    public void OnlyPoisonBeforeTheMoveCastsDoubtOnYou(Type rule, int hp, bool isInDoubt)
    {
        using Fight fight = new(2, rule: rule);
        Fight.SetHp(fight.Enemies[0], 2, 40);

        AssertDoubt(fight, isInDoubt, hp);
    }

    /// <summary>
    ///     The Poison costs the first enemy HP, and what the rule gave it then stuns it.
    /// </summary>
    [GameFact]
    public void AGiftThatMayStunCastsDoubtOnYou()
    {
        using Fight fight = new(2, rule: typeof(TrapRule));
        fight.Give<PoisonPower>(fight.Enemies[0], 3);

        AssertDoubt(fight, true, 70);
    }

    /// <summary>
    ///     A power of yours raises what each enemy gains by one, and gives you 3 block for it. One only
    ///     lights up, and one only raises what you gain.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(ThiefPower), 66, true)]
    [InlineData(typeof(WitnessPower), 66, true)]
    [InlineData(typeof(SparklePower), 60, false)]
    [InlineData(typeof(SelfishPower), 60, false)]
    public void APowerThatChangesWhatARuleGivesCastsDoubtOnYou(Type power, int hp, bool isInDoubt)
    {
        using Fight fight = new(2, rule: typeof(GreaseRule));
        fight.Give(fight.You, power, 1);

        AssertDoubt(fight, isInDoubt, hp);
    }

    private static void AssertDoubt(Fight fight, bool isInDoubt, int hp)
    {
        fight.Forecast()!.For(CreatureMap.IdOf(fight.You)).NotPreviewed.Any().ShouldBe(isInDoubt);
        fight.Play().Differences.ShouldBeEmpty();
        if (isInDoubt)
            fight.EndTurn();
        fight.You.CurrentHp.ShouldBe(hp);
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

    private sealed class EmberRule : GiftRule
    {
        protected override Task Give(PlayerChoiceContext context, Creature enemy)
        {
            return PowerCmd.Apply<EmberPower>(context, enemy, 3m, enemy, null);
        }
    }

    private sealed class TrapRule : GiftRule
    {
        protected override Task Give(PlayerChoiceContext context, Creature enemy)
        {
            return PowerCmd.Apply<PlowPower>(context, enemy, 50m, enemy, null);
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

    /// <summary>Hurts its owner as their turn ends.</summary>
    private sealed class EmberPower : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == Owner.Side)
                await CreatureCmd.Damage(choiceContext, Owner, Amount, ValueProp.Unpowered, null, null, null);
        }
    }

    /// <summary>Adds one to what a creature gains.</summary>
    private abstract class Meddler : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        protected Task Shield()
        {
            return CreatureCmd.GainBlock(Owner, 3m, ValueProp.Unpowered, null);
        }
    }

    private class ThiefPower : Meddler
    {
        protected virtual bool Raises(Creature target)
        {
            return target.IsEnemy;
        }

        public override bool TryModifyPowerAmountReceived(
            PowerModel canonicalPower,
            Creature target,
            decimal amount,
            Creature? applier,
            out decimal modifiedAmount
        )
        {
            modifiedAmount = Raises(target) ? amount + 1m : amount;
            return Raises(target);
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

    private sealed class SelfishPower : ThiefPower
    {
        protected override bool Raises(Creature target)
        {
            return target == Owner;
        }
    }

    private sealed class SparklePower : ThiefPower
    {
        public override Task AfterModifyingPowerAmountReceived(PowerModel power)
        {
            Flash();
            return Task.CompletedTask;
        }
    }
}

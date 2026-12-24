using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays cards that add to a power from another mod before they hit for 6.
/// </summary>
public class ModdedPowerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(BruisedPower), typeof(CountedPower), typeof(BruisingBlow), typeof(CountingBlow),
    ];

    [GameTheory]
    [InlineData(0, 32)]
    [InlineData(3, 29)]
    public void AHitCountsWhatTheCardHasAdded(int held, int left)
    {
        using Fight fight = new();
        Fight.SetHp(fight.Enemies[0], 40, 40);
        fight.Give<BruisedPower>(fight.Enemies[0], held);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(BruisingBlow)), fight.Enemies[0]);

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
        Assert.Equal(left, fight.Enemies[0].CurrentHp);
    }

    /// <summary>
    ///     A copy of this power would run the mod's own code.
    /// </summary>
    [GameTheory]
    [InlineData(0, false)]
    [InlineData(3, true)]
    public void AddingToAPowerThatCannotBeCopiedHasNoPreview(int held, bool isRefused)
    {
        using Fight fight = new();
        fight.Give<CountedPower>(fight.Enemies[0], held);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(CountingBlow)), fight.Enemies[0]);

        Assert.Equal(isRefused, comparison.Refused is not null);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     Adds its amount to every attack its owner takes.
    /// </summary>
    private abstract class Bruise : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override decimal ModifyDamageAdditive(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            return target == Owner && props.IsPoweredAttack() ? Amount : 0m;
        }
    }

    private sealed class BruisedPower : Bruise;

    private sealed class CountedPower : Bruise
    {
        private static int Copies { get; set; }

        protected override void AfterCloned()
        {
            base.AfterCloned();
            Copies++;
        }
    }

    private abstract class Blow<T>() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
        where T : PowerModel
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await PowerCmd.Apply<T>(choiceContext, cardPlay.Target!, 2m, Owner.Creature, this);
            await DamageCmd.Attack(6m).FromCard(this, cardPlay).Targeting(cardPlay.Target!).Execute(choiceContext);
        }
    }

    private sealed class BruisingBlow : Blow<BruisedPower>;

    private sealed class CountingBlow : Blow<CountedPower>;
}

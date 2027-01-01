using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn with relics of a mod whose base class has the game's hooks, and hands each one on to
///     a method of the relic.
/// </summary>
public class HiddenCodeTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } = [typeof(Verdict), typeof(Omen), typeof(Ruling), typeof(Volley)];

    /// <summary>
    ///     Poison takes the enemy below half of its HP before its attack meets your Thorns, which then hurt
    ///     it for 6.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Verdict))]
    [InlineData(typeof(Omen))]
    [InlineData(typeof(Ruling))]
    public void ARelicThatWeighsADamagedEnemySeesTheHpThatIsLeft(Type relic)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 22, 40);
        fight.Give<PoisonPower>(enemy, 4).Give<ThornsPower>(fight.You, 4).GiveRelic(relic);

        fight.AssertRight();

        enemy.CurrentHp.ShouldBe(22 - 4 - 6);
    }

    /// <summary>
    ///     The relic plays the Strikes in your hand as the turn ends.
    /// </summary>
    [GameFact]
    public void ARelicThatPlaysCardsLeavesAMarkOnEveryone()
    {
        using Fight fight = new(2);
        fight.GiveRelic(typeof(Volley)).Add(PileType.Hand, typeof(StrikeIronclad));

        ForecastResult result = fight.Forecast()!;

        foreach (Creature creature in fight.Enemies.Append(fight.You))
            result.For(CreatureMap.IdOf(creature)).NotPreviewed.ShouldBe(["RELIC.VOLLEY"]);
    }

    /// <summary>
    ///     Has the hooks for the relics here.
    /// </summary>
    private abstract class Keepsake : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public sealed override decimal ModifyDamageMultiplicative(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            return target is null ? 1m : Weigh(target);
        }

        public sealed override Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            return side == CombatSide.Player ? BeforeTurnEnd(choiceContext) : Task.CompletedTask;
        }

        protected virtual decimal Weigh(Creature target)
        {
            return 1m;
        }

        protected virtual Task BeforeTurnEnd(PlayerChoiceContext choiceContext)
        {
            return Task.CompletedTask;
        }
    }

    /// <summary>
    ///     Adds half to what a creature takes while it is below half of its HP.
    /// </summary>
    private sealed class Verdict : Keepsake
    {
        protected override decimal Weigh(Creature target)
        {
            return target.CurrentHp * 2 < target.MaxHp ? 1.5m : 1m;
        }
    }

    /// <summary>
    ///     Does what <see cref="Verdict"/> does, and asks the game for the share that is left.
    /// </summary>
    private sealed class Omen : Keepsake
    {
        protected override decimal Weigh(Creature target)
        {
            return target.GetHpPercentRemaining() < 0.5 ? 1.5m : 1m;
        }
    }

    /// <summary>
    ///     Does what <see cref="Verdict"/> does, and leaves it to another object of the mod.
    /// </summary>
    private sealed class Ruling : Keepsake
    {
        private readonly Scales scales = new HalfScales();

        protected override decimal Weigh(Creature target)
        {
            return scales.Weigh(target);
        }
    }

    private abstract class Scales
    {
        public abstract decimal Weigh(Creature target);
    }

    private sealed class HalfScales : Scales
    {
        public override decimal Weigh(Creature target)
        {
            return target.CurrentHp * 2 < target.MaxHp ? 1.5m : 1m;
        }
    }

    /// <summary>
    ///     Plays and exhausts each Attack that is still in its owner's hand as the turn ends, and goes on
    ///     when another mod stops one.
    /// </summary>
    private sealed class Volley : Keepsake
    {
        protected override async Task BeforeTurnEnd(PlayerChoiceContext choiceContext)
        {
            List<CardModel> attacks = PileType.Hand.GetPile(Owner).Cards.Where(c => c.Type == CardType.Attack).ToList();
            foreach (CardModel attack in attacks)
            {
                attack.ExhaustOnNextPlay = true;
                Creature? target = Owner.Creature.CombatState!.HittableEnemies.FirstOrDefault();
                await Play(choiceContext, attack, target);
            }
        }

        private static async Task Play(PlayerChoiceContext choiceContext, CardModel card, Creature? target)
        {
            try
            {
                await CardCmd.AutoPlay(choiceContext, card, target);
            }
            catch (Exception ex) when (ex is MissingMethodException or AggregateException)
            {
                await card.MoveToResultPileWithoutPlaying(choiceContext);
            }
        }
    }
}

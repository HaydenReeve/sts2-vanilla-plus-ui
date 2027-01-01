using System;
using System.Collections.Generic;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn with a relic of a mod that changes damage by how much HP a creature has left.
/// </summary>
public class PlayerHpTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } = [typeof(Gavel), typeof(Anvil)];

    /// <summary>
    ///     The first hit takes you below half of your HP. The second one then hurts more than it would
    ///     have as the round began.
    /// </summary>
    [GameFact]
    public void AHitThatGoesByWhatIsLeftOfYouLeavesAMark()
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, 2).GiveRelic(typeof(Gavel));
        Fight.SetHp(fight.You, 45, 80);

        ForecastResult result = fight.Forecast()!;

        result.For(CreatureMap.IdOf(fight.You)).NotPreviewed.ShouldBe(["RELIC.GAVEL"]);
        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBeEmpty();
    }

    /// <summary>
    ///     Each hit keeps its damage while you stay on the same side of half of your HP, and the relic
    ///     that you hold leaves your enemies' hits alone.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Gavel), 80, 80 - 10 - 10)]
    [InlineData(typeof(Gavel), 39, 39 - 15 - 15)]
    [InlineData(typeof(Anvil), 45, 45 - 10 - 10)]
    public void AHitThatComesToTheSameLeavesNoMark(Type relic, int hp, int left)
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, 2).GiveRelic(relic);
        Fight.SetHp(fight.You, hp, 80);

        fight.AssertRight(left);
    }

    /// <summary>
    ///     Constrict takes you below half of your HP as your turn ends, and Osty then takes the hit that
    ///     goes by your HP.
    /// </summary>
    [GameFact]
    public void AHitThatOstyTakesForYouLeavesAMarkOnHimToo()
    {
        using Fight fight = new();
        fight.SummonOsty(30).Give<ConstrictPower>(fight.You, 8).GiveRelic(typeof(Gavel));
        Fight.SetHp(fight.You, 45, 80);

        ForecastResult result = fight.Forecast()!;
        fight.EndTurn();

        fight.Me.Osty!.CurrentHp.ShouldBe(30 - 15);
        result.For(CreatureMap.IdOf(fight.Me.Osty)).NotPreviewed.ShouldBe(["RELIC.GAVEL"]);
    }

    /// <summary>
    ///     Graft heals you for what your Thorns does to each of the two hits. The first takes you below
    ///     half of your HP. That makes the second hurt more, and the heal then takes you back above half.
    /// </summary>
    [GameFact]
    public void AHealBetweenTheDamageAndTheHitHidesNothing()
    {
        using Fight fight = new();
        fight
            .Attack(fight.Enemies[0], 4, 2)
            .Give<ThornsPower>(fight.You, 3)
            .GiveRelic(typeof(Gavel))
            .GiveRelic(typeof(ModdedRelicTests.Graft));
        Fight.SetHp(fight.You, 41, 80);

        ForecastResult result = fight.Forecast()!;
        fight.EndTurn();

        fight.You.CurrentHp.ShouldBe((((41 + 2) - 4) + 2) - 6);
        result.For(CreatureMap.IdOf(fight.You)).NotPreviewed.ShouldBe(["RELIC.GAVEL"]);
    }

    /// <summary>
    ///     Demise takes you below half of your HP. Your block then stops a hit that goes by your HP, and
    ///     Reflect deals that damage to the enemy.
    /// </summary>
    [GameFact]
    public void AHitThatYouReflectLeavesAMarkOnTheEnemyToo()
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, 1).Give<DemisePower>(fight.You, 8).Give<ReflectPower>(fight.You, 1);
        fight.GiveRelic(typeof(Gavel));
        fight.You.GainBlockInternal(20);
        Fight.SetHp(fight.You, 45, 80);
        int hp = fight.Enemies[0].CurrentHp;

        ForecastResult result = fight.Forecast()!;
        fight.EndTurn();

        fight.Enemies[0].CurrentHp.ShouldBe(hp - 15);
        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBe(["RELIC.GAVEL"]);
    }

    /// <summary>
    ///     Your Thorns hurts more once the first hit has taken you below half of your HP.
    /// </summary>
    [GameFact]
    public void AHitOfYoursThatGoesByWhatIsLeftOfYouLeavesAMark()
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, 2).Give<ThornsPower>(fight.You, 4).GiveRelic(typeof(Anvil));
        Fight.SetHp(fight.You, 45, 80);

        ForecastResult result = fight.Forecast()!;

        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBe(["RELIC.ANVIL"]);
        result.For(CreatureMap.IdOf(fight.You)).NotPreviewed.ShouldBeEmpty();
    }

    /// <summary>
    ///     Adds half to what a creature takes while it is below half of its HP.
    /// </summary>
    private sealed class Gavel : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override decimal ModifyDamageMultiplicative(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            return target is not null && target.CurrentHp * 2 < target.MaxHp ? 1.5m : 1m;
        }
    }

    /// <summary>
    ///     Adds half to what its owner deals while they are below half of their HP.
    /// </summary>
    private sealed class Anvil : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override decimal ModifyDamageMultiplicative(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            return dealer == Owner.Creature && dealer.CurrentHp * 2 < dealer.MaxHp ? 1.5m : 1m;
        }
    }
}

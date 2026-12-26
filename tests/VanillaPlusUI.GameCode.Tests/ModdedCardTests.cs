using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds with a card from another mod that gives Plating as the turn ends, while it is in
///     the hand. It does so as a listener, and not in the way the game's own cards do.
/// </summary>
public class ModdedCardTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(Scrap), typeof(ScrapMaker), typeof(Blank), typeof(BlankMaker), typeof(Shelter), typeof(Combo),
        typeof(DoubleGuard), typeof(StrongGuard), typeof(HandmadeShot),
    ];

    [GameTheory]
    [InlineData(typeof(ScrapMaker), true)]
    [InlineData(typeof(BlankMaker), false)]
    public void ACardThatCreatesOneThatActsAtTheEndOfTheTurnHasNoPreview(Type type, bool isRefused)
    {
        using Fight fight = new();

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, type));

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    [GameTheory]
    [InlineData(typeof(Scrap), 1)]
    [InlineData(typeof(Blank), 0)]
    public void ACardInTheHandThatActsAtTheEndOfTheTurnIsMarked(Type type, int marks)
    {
        using Fight fight = new();
        fight.Add(PileType.Hand, type);

        fight.Play().Unread.Count.ShouldBe(marks);
    }

    /// <summary>
    ///     The mod writes something down before the card is played, and only one of the two goes by it.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Combo), true)]
    [InlineData(typeof(Shelter), false)]
    public void ACardThatGoesByWhatItsPlayWritesDownHasNoPreview(Type type, bool isRefused)
    {
        using Fight fight = new();

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, type));

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The first card asks for a power after it has added block, which can't have changed any power. The
    ///     second asks once it has given that power itself.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DoubleGuard), false, false)]
    [InlineData(typeof(DoubleGuard), true, false)]
    [InlineData(typeof(StrongGuard), false, true)]
    public void ACardCanAskForAPowerThatItHasLeftAlone(Type type, bool isStrong, bool isRefused)
    {
        using Fight fight = new();
        if (isStrong)
            fight.Give<StrengthPower>(fight.You, 2);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, type));

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    [GameFact]
    public void AnAttackThatAModMakesItselfHasAPreview()
    {
        using Fight fight = new();

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(HandmadeShot)), fight.Enemies[0]);

        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
    }

    private class DoubleGuard() : CardModel(1, CardType.Skill, CardRarity.Common, TargetType.Self)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await CreatureCmd.GainBlock(Owner.Creature, 4m, ValueProp.Move, cardPlay);
            if (Owner.Creature.GetPower<StrengthPower>() is not null)
                await CreatureCmd.GainBlock(Owner.Creature, 3m, ValueProp.Move, cardPlay);
        }
    }

    private sealed class StrongGuard : DoubleGuard
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await PowerCmd.Apply<StrengthPower>(choiceContext, Owner.Creature, 2m, Owner.Creature, this);
            await base.OnPlay(choiceContext, cardPlay);
        }
    }

    /// <summary>
    ///     Makes the attack without the game's own command for that, and names its card in a way that works
    ///     with more than one version of the game.
    /// </summary>
    private sealed class HandmadeShot() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
    {
        private static readonly MethodInfo from = typeof(AttackCommand).GetMethod(nameof(AttackCommand.FromCard))!;

        protected override Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            object[] given = from.GetParameters().Length == 2 ? [this, cardPlay] : [this];
            AttackCommand attack = (AttackCommand)from.Invoke(new AttackCommand(6m), given)!;
            return attack.Targeting(cardPlay.Target!).Execute(choiceContext);
        }
    }

    private class Shelter() : CardModel(1, CardType.Skill, CardRarity.Common, TargetType.Self)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await CreatureCmd.GainBlock(Owner.Creature, 4m, ValueProp.Move, cardPlay);
        }
    }

    private sealed class Combo : Shelter
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            int times = OtherMod.HasBegun(cardPlay) ? 2 : 1;
            for (int i = 0; i < times; i++)
                await base.OnPlay(choiceContext, cardPlay);
        }
    }

    private class Blank() : CardModel(0, CardType.Status, CardRarity.Status, TargetType.None);

    private sealed class Scrap : Blank
    {
        public override async Task BeforeSideTurnEndVeryEarly(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (participants.Contains(Owner.Creature) && Pile?.Type == PileType.Hand)
                await PowerCmd.Apply<PlatingPower>(choiceContext, Owner.Creature, 1m, Owner.Creature, this);
        }
    }

    private abstract class Maker<T>() : CardModel(1, CardType.Skill, CardRarity.Common, TargetType.Self)
        where T : CardModel
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await CardPileCmd.AddGeneratedCardToCombat(CombatState!.CreateCard<T>(Owner), PileType.Hand, Owner);
        }
    }

    private sealed class ScrapMaker : Maker<Scrap>;

    private sealed class BlankMaker : Maker<Blank>;
}

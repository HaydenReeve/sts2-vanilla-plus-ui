using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds with a card from another mod that gives Plating as the turn ends, while it is in the
///     hand. It does so as a listener, and not in the way the game's own cards do.
/// </summary>
public class ModdedCardTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(Scrap), typeof(ScrapMaker), typeof(Blank), typeof(BlankMaker),
    ];

    [GameTheory]
    [InlineData(typeof(ScrapMaker), true)]
    [InlineData(typeof(BlankMaker), false)]
    public void ACardThatCreatesOneThatActsAtTheEndOfTheTurnHasNoPreview(Type type, bool isRefused)
    {
        using Fight fight = new();

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, type), null);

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

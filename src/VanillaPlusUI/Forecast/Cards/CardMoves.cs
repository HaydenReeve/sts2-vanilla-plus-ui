using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     Knows the commands that draw, move, create, or change cards. None of them changes HP or block,
///     so each one matters only through the hooks it raises.
/// </summary>
/// <param name="card">
///     The card being played, or <see langword="null"/> to read code without looking at the fight.
/// </param>
internal sealed class CardMoves(CardModel? card)
{
    private static readonly string[] drawing =
    [
        nameof(AbstractModel.AfterCardDrawnEarly), nameof(AbstractModel.AfterCardDrawn),
        nameof(AbstractModel.AfterShuffle), nameof(AbstractModel.AfterPreventingDraw),
    ];

    private static readonly string[] creating =
    [
        nameof(AbstractModel.AfterCardGeneratedForCombat), nameof(AbstractModel.AfterCardEnteredCombat),
    ];

    /// <summary>
    ///     The hooks each command raises, on top of those for a card that changes piles.
    /// </summary>
    private static readonly Dictionary<string, string[]> hooks = new()
    {
        [nameof(CardPileCmd.Draw)] = drawing,
        [nameof(CardPileCmd.DrawWithoutBlockingOnOtherPlayers)] = drawing,
        [nameof(CardPileCmd.Shuffle)] = [nameof(AbstractModel.AfterShuffle)],
        [nameof(CardPileCmd.ShuffleIfNecessary)] = [nameof(AbstractModel.AfterShuffle)],
        [nameof(CardPileCmd.Add)] = [],
        [nameof(CardPileCmd.RemoveFromCombat)] = [],
        [nameof(CardPileCmd.AddGeneratedCardToCombat)] = creating,
        [nameof(CardPileCmd.AddGeneratedCardsToCombat)] = creating,
        [nameof(CardCmd.Discard)] = [nameof(AbstractModel.AfterCardDiscarded)],
        [nameof(CardCmd.DiscardAndDraw)] = [nameof(AbstractModel.AfterCardDiscarded), .. drawing],
        [nameof(CardCmd.Exhaust)] = [nameof(AbstractModel.AfterCardExhausted)],
        [nameof(CardCmd.Transform)] = creating,
        [nameof(CardCmd.TransformTo)] = creating,
        [nameof(CardCmd.Upgrade)] = [],
        [nameof(CardCmd.ApplySingleTurnSly)] = [],
        // An Ethereal card left in the hand exhausts as the turn ends.
        [nameof(CardCmd.ApplyKeyword)] = [nameof(AbstractModel.AfterCardExhausted)],
        [nameof(CardCmd.RemoveKeyword)] = [],
        [nameof(CardCmd.ApplySingleTurnRetain)] = [],
        [nameof(CardCmd.Preview)] = [],
        [nameof(CardCmd.PreviewCardPileAdd)] = [],
    };

    /// <summary>
    ///     The hooks raised so far, on any path through the code.
    /// </summary>
    public HashSet<string> Raised { get; } = [];

    /// <summary>
    ///     Reads the command called <paramref name="name"/>, and returns whether nothing but its hooks can
    ///     matter to the round.
    /// </summary>
    public bool Read(string name, IReadOnlyDictionary<string, object?> arguments)
    {
        if (!hooks.TryGetValue(name, out string[]? raised))
            return false;

        // Discarding a card with Sly plays it.
        bool discards = name is nameof(CardCmd.Discard) or nameof(CardCmd.DiscardAndDraw);
        if (discards && AnyCard(c => c.IsSlyThisTurn))
            return false;

        if ((raised.Contains(drawing[0]) || MayReachHand(arguments)) && MayActInHand(arguments, raised == creating))
            return false;

        Raise(raised);
        return true;
    }

    /// <summary>
    ///     Notes that the code creates cards, which a command such as Forge does by itself.
    /// </summary>
    public void Create()
    {
        Raise(creating);
    }

    private void Raise(IEnumerable<string> raised)
    {
        Raised.UnionWith(raised);
        Raised.Add(nameof(AbstractModel.AfterCardChangedPiles));
        Raised.Add(nameof(AbstractModel.AfterCardChangedPilesLate));
    }

    private static bool MayReachHand(IReadOnlyDictionary<string, object?> arguments)
    {
        if (!arguments.TryGetValue("newPileType", out object? pile) && !arguments.TryGetValue("newPile", out pile))
            return false;

        return pile switch
        {
            int type => type == (int)PileType.Hand,
            CardPile known => known.Type == PileType.Hand,
            _ => true,
        };
    }

    /// <summary>
    ///     Whether the card that moves may act at the end of the turn from the hand. Only statuses and
    ///     curses do, and the game never picks one of those when it creates a card at random.
    /// </summary>
    private bool MayActInHand(IReadOnlyDictionary<string, object?> arguments, bool isNew)
    {
        object? moved = arguments.GetValueOrDefault("card") ?? arguments.GetValueOrDefault("cards");
        return moved switch
        {
            CardModel live => live.HasTurnEndInHandEffect,
            Stub
            {
                Type:
                { } type,
            } when type.IsAssignableTo(typeof(CardModel)) && !type.IsAbstract => ModelDb
                .GetById<CardModel>(ModelDb.GetId(type))
                .HasTurnEndInHandEffect,
            _ => !isNew && AnyCard(c => c.HasTurnEndInHandEffect && c.Pile?.Type is PileType.Draw or PileType.Discard),
        };
    }

    /// <summary>
    ///     Whether any card the player has in this fight passes <paramref name="test"/>. Without a fight
    ///     to look at, one might.
    /// </summary>
    private bool AnyCard(Func<CardModel, bool> test)
    {
        return card?.Owner.PlayerCombatState?.AllCards.Any(test) != false;
    }
}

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
    };

    /// <summary>
    ///     What makes the card unreadable after all when it holds. The game asks every listener for a
    ///     card's keywords, which only the main thread may do.
    /// </summary>
    private readonly List<Func<bool>> doubts = [];

    /// <summary>
    ///     Whether something that a move rests on turns out against it. Ask on the main thread.
    /// </summary>
    public bool AreInDoubt => doubts.Any(d => d());

    /// <summary>
    ///     The hooks raised so far, on any path through the code.
    /// </summary>
    public HashSet<string> Raised { get; } = [];

    /// <summary>
    ///     What answers the card with the code being read, or <see langword="null"/> for the card's own.
    /// </summary>
    public AbstractModel? Answering { get; set; }

    /// <summary>
    ///     Whether the code of another mod moves a card, which it may take from a pile of its own.
    /// </summary>
    public bool AreByAnotherMod { get; private set; }

    /// <summary>
    ///     Whether any card but the one being played may change piles.
    /// </summary>
    public bool MovesCards => Raised.Contains(nameof(AbstractModel.AfterCardChangedPiles));

    /// <summary>
    ///     Reads <paramref name="command"/>, and returns whether nothing but its hooks can matter to the
    ///     round.
    /// </summary>
    public bool Read(Command command)
    {
        string name = command.Name;
        if (!hooks.TryGetValue(name, out string[]? raised))
            return false;

        // Discarding a card with Sly plays it.
        bool discards = name is nameof(CardCmd.Discard) or nameof(CardCmd.DiscardAndDraw);
        if (discards && AnyCard(c => c.IsSlyThisTurn))
            return false;

        if ((raised.Contains(drawing[0]) || MayReachHand(command)) && MayActInHand(command, raised == creating))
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
        AreByAnotherMod |= (Answering ?? card) is
                { } mover
            && !LedgerListeners.IsFromGame(mover);
        Raised.UnionWith(raised);
        Raised.Add(nameof(AbstractModel.AfterCardChangedPiles));
        Raised.Add(nameof(AbstractModel.AfterCardChangedPilesLate));
    }

    private static bool MayReachHand(Command command)
    {
        if (!command.Has("newPileType") && !command.Has("newPile"))
            return false;

        return (command["newPileType"] ?? command["newPile"]) switch
        {
            int type => type == (int)PileType.Hand,
            CardPile known => known.Type == PileType.Hand,
            _ => true,
        };
    }

    /// <summary>
    ///     Whether the card that moves may act at the end of the turn from the hand. Of the game's own
    ///     cards only statuses and curses do, and the game never picks one of those when it creates a card
    ///     at random.
    /// </summary>
    private bool MayActInHand(Command command, bool isNew)
    {
        object? moved = command["card"] ?? command["cards"];
        return moved switch
        {
            CardModel live => ActsInHand(live),
            Stub
            {
                Type:
                { } type,
            } when type.IsAssignableTo(typeof(CardModel)) && !type.IsAbstract => ActsInHand(
                ModelDb.GetById<CardModel>(ModelDb.GetId(type))
            ),
            _ => !isNew && AnyCard(c => ActsInHand(c) && c.Pile?.Type is PileType.Draw or PileType.Discard),
        };
    }

    /// <summary>
    ///     Whether <paramref name="card"/> does something at the end of the turn while it is in the hand.
    ///     A mod's card can also do it as a listener.
    /// </summary>
    private static bool ActsInHand(CardModel card)
    {
        return card.HasTurnEndInHandEffect
            || (!LedgerListeners.IsFromGame(card) && UnreadEffects.MayChangeHpOrBlock(card.GetType()));
    }

    /// <summary>
    ///     Whether any card the player has may pass <paramref name="test"/>, when there is no fight to
    ///     look at. In one, <see cref="AreInDoubt"/> says so later.
    /// </summary>
    private bool AnyCard(Func<CardModel, bool> test)
    {
        if (card?.Owner.PlayerCombatState is not
            { } state)
            return true;

        doubts.Add(() => state.AllCards.Any(test));
        return false;
    }
}

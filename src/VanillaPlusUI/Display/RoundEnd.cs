using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Display;

/// <summary>
///     How the worst way the round can go leaves a creature.
/// </summary>
/// <param name="Block">
///     The block the shield shows: what the creature has now, and what the hovered card gives.
/// </param>
/// <param name="Loss">
///     The HP lost, plus all that would still have to be stopped after a death. It is below zero for a
///     creature that ends with more.
/// </param>
/// <param name="PoisonLoss">
///     The part of the HP lost that Poison takes.
/// </param>
/// <param name="BlockLeft">
///     The block left before the next turn clears it, or <see langword="null"/> when nobody asks.
/// </param>
/// <param name="InDoubt">
///     Whether something that may not happen changes the HP or the block left.
/// </param>
internal sealed record RoundEnd(int Block, int Loss, int PoisonLoss, int? BlockLeft, bool InDoubt)
{
    /// <summary>
    ///     Adds up <paramref name="worst"/>.
    /// </summary>
    /// <param name="worst">
    ///     The receipt of the worst way the round can go.
    /// </param>
    /// <param name="card">
    ///     The hovered card's identifier, whose block is in the shield already.
    /// </param>
    /// <param name="poison">The identifier of the game's Poison.</param>
    /// <param name="hasBlockLeft">
    ///     Whether to tell the block left. An enemy's clears before its own turn, so it has none to tell.
    /// </param>
    public static RoundEnd Of(Receipt worst, string? card, string poison, bool hasBlockLeft)
    {
        List<ReceiptLine> counted = hasBlockLeft
            ? worst.Lines.TakeWhile(l => l.Event != ReceiptEvent.BlockCleared).ToList()
            : [];
        int fromCard = worst
            .Lines.Where(l => card is not null && l.Source == card && l.Event == ReceiptEvent.BlockGained)
            .Sum(l => l.BlockChange);
        return new RoundEnd(
            worst.Block + fromCard,
            worst.Lines.Sum(Cost),
            -worst.Lines.Where(l => l.Source == poison).Sum(l => l.HpChange),
            hasBlockLeft ? counted.LastOrDefault()?.BlockAfter ?? worst.Block : null,
            worst.Lines.Any(l => !l.Certain && Cost(l) != 0) || counted.Exists(l => !l.Certain && l.BlockChange != 0)
        );
    }

    private static int Cost(ReceiptLine line)
    {
        return line.Overkill - line.HpChange;
    }
}

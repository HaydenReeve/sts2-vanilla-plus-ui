using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Display;

/// <summary>
///     How a creature ends in the worst way the round can go.
/// </summary>
/// <param name="Block">
///     The block the bar's shield shows: what the creature has now, and what the hovered card gives.
/// </param>
/// <param name="Loss">
///     The HP lost, plus the damage left over after a death. It is below zero for a creature that ends
///     with more.
/// </param>
/// <param name="PoisonLoss">
///     The part of the HP lost that Poison takes.
/// </param>
/// <param name="BlockLeft">
///     The block left before the next turn clears it, or <see langword="null"/> for an enemy.
/// </param>
/// <param name="InDoubt">
///     Whether something that may not happen changes the HP or the block left.
/// </param>
internal sealed record RoundEnd(int Block, int Loss, int PoisonLoss, int? BlockLeft, bool InDoubt)
{
    /// <summary>
    ///     What takes <see cref="Block"/> to <see cref="BlockLeft"/> less <see cref="Loss"/>. It is empty
    ///     for an enemy.
    /// </summary>
    public Sum Sum { get; init; }

    /// <summary>Adds up <paramref name="worst"/>.</summary>
    /// <param name="worst">The worst way the round can go.</param>
    /// <param name="card">
    ///     The hovered card. Its block is in the shield already.
    /// </param>
    /// <param name="poison">The identifier of the game's Poison.</param>
    /// <param name="hasBlockLeft">
    ///     Whether to tell the block left. An enemy's clears before its own turn, so it has none to tell.
    /// </param>
    public static RoundEnd Of(Receipt worst, string? card, string poison, bool hasBlockLeft)
    {
        List<ReceiptLine> counted = hasBlockLeft
            ? worst.Lines.Where(l => l.Moment < ReceiptMoment.PlayerTurnStart).ToList()
            : [];
        ILookup<bool, ReceiptLine> lines = worst.Lines.ToLookup(l =>
            card is not null && l.Source == card && l.Event == ReceiptEvent.BlockGained
        );
        return new RoundEnd(
            worst.Block + lines[true].Sum(l => l.BlockChange),
            worst.Lines.Sum(Cost),
            -worst.Lines.Where(l => l.Source == poison).Sum(l => l.HpChange),
            hasBlockLeft ? counted.LastOrDefault()?.BlockAfter ?? worst.Block : null,
            worst.Lines.Any(l => !l.Certain && Cost(l) != 0) || counted.Exists(l => !l.Certain && l.BlockChange != 0)
        )
        {
            Sum = hasBlockLeft
                ? Sum.Of(lines[false].Select(l => (l.Cards, (counted.Contains(l) ? l.BlockChange : 0) - Cost(l))))
                : default(Sum),
        };
    }

    private static int Cost(ReceiptLine line)
    {
        return line.Overkill - line.HpChange;
    }
}

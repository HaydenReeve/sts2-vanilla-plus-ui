using System.Collections.Generic;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     The worst way the round can go for one creature: what happens to it, in order, from its HP and
///     block now to <see cref="CreatureForecast.WorstHp"/>.
/// </summary>
/// <remarks>
///     A round that turns on chance can go many ways. This is one that can happen from start to end,
///     so its lines always add up, and those with a chance are the ones that may not happen. Among the
///     ways that kill, it is the one that would take the most HP or block to live through.
/// </remarks>
/// <param name="Hp">The creature's HP now.</param>
/// <param name="Block">Its block now.</param>
/// <param name="Lines">
///     What happens to it. After its death, only what it would still have had to survive is here, so
///     the HP lost and the <see cref="ReceiptLine.Overkill"/> add up to its whole loss.
/// </param>
public sealed record Receipt(int Hp, int Block, IReadOnlyList<ReceiptLine> Lines)
{
    /// <summary>
    ///     The ways the round can go for the creature, with the chance of each. When there are many, these
    ///     are the likeliest and the worst.
    /// </summary>
    internal IReadOnlyDictionary<Trail, double> Ways { get; init; } = new Dictionary<Trail, double>();
}

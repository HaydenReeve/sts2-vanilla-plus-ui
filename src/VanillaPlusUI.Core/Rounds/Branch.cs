using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     One possible state of the round and how likely it is.
/// </summary>
/// <param name="Ledger">The creatures' state in this branch.</param>
/// <param name="Probability">
///     The chance of this branch, between 0 and 1.
/// </param>
public sealed record Branch(Ledger Ledger, double Probability)
{
    /// <summary>
    ///     The ways each creature with a receipt can have come to this branch, or <see langword="null"/>
    ///     when the forecast writes none.
    /// </summary>
    internal IReadOnlyList<Trails>? Trails { get; init; }

    /// <summary>
    ///     Returns this branch merged with <paramref name="other"/>, whose ledger is equal.
    /// </summary>
    internal Branch MergedWith(Branch other)
    {
        double probability = Probability + other.Probability;
        double share = other.Probability / probability;
        return new Branch(Ledger.MergedWith(other.Ledger, share), probability)
        {
            Trails = Trails?.Zip(other.Trails!, (mine, theirs) => mine.MergedWith(theirs, share)).ToList(),
        };
    }
}

using VanillaPlusUI.Core.Ledgers;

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
    ///     Returns this branch merged with <paramref name="other"/>, whose ledger is equal.
    /// </summary>
    internal Branch MergedWith(Branch other)
    {
        double probability = Probability + other.Probability;
        return new Branch(Ledger.MergedWith(other.Ledger, other.Probability / probability), probability);
    }
}

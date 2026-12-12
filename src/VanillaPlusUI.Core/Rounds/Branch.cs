using CombatForecast.Core.Ledgers;

namespace CombatForecast.Core.Rounds
{
    /// <summary>
    /// One possible state of the round and how likely it is.
    /// </summary>
    /// <param name="Ledger">The creatures' state in this branch.</param>
    /// <param name="Probability">The chance of this branch, between 0 and 1.</param>
    public sealed record Branch(Ledger Ledger, double Probability);
}

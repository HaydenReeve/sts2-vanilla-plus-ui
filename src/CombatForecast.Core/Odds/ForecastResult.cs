using System.Collections.Generic;
using System.Linq;
using CombatForecast.Core.Ledgers;
using CombatForecast.Core.Rounds;

namespace CombatForecast.Core.Odds
{
    /// <summary>
    /// Every way the round can end, with the chance of each, and what that means for each creature.
    /// </summary>
    public sealed class ForecastResult
    {
        /// <summary>Creates a result from the round's starting state and its final branches.</summary>
        public ForecastResult(Ledger start, IReadOnlyList<Branch> outcomes, bool truncated)
        {
            Start = start;
            Outcomes = outcomes;
            Truncated = truncated;
        }

        /// <summary>The creatures' state when the round began.</summary>
        public Ledger Start { get; }

        /// <summary>Every final state of the round, with its chance.</summary>
        public IReadOnlyList<Branch> Outcomes { get; }

        /// <summary>Whether the runner dropped its least likely branches to stay within its branch limit.</summary>
        public bool Truncated { get; }

        /// <summary>Summarises the round for one creature.</summary>
        public CreatureForecast For(CreatureId id)
        {
            Dictionary<int, double> hp = Outcomes
                .GroupBy(b => b.Ledger[id].Hp)
                .ToDictionary(g => g.Key, g => g.Sum(b => b.Probability));
            double total = hp.Values.Sum();
            Dictionary<int, double> normalised = hp.ToDictionary(p => p.Key, p => p.Value / total);
            KeyValuePair<int, double> likeliest = normalised
                .OrderByDescending(p => p.Value)
                .ThenBy(p => p.Key)
                .First();
            double dies = normalised.Where(p => p.Key == 0).Sum(p => p.Value);
            return new CreatureForecast(id, Start[id].Hp, likeliest.Key, likeliest.Value, dies, normalised);
        }
    }
}

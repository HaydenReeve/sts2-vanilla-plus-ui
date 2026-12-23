using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     Adds up one creature's chances over the outcomes of a round.
/// </summary>
internal sealed class CreatureTally
{
    private readonly Dictionary<int, List<History>> breakdowns = new();
    private readonly Dictionary<int, double> hpChances = new();
    private readonly CreatureId id;
    private double deathBeforeActing;

    public CreatureTally(CreatureId id)
    {
        this.id = id;
    }

    public void Add(Branch outcome)
    {
        CreatureState state = outcome.Ledger[id];
        hpChances[state.Hp] = hpChances.GetValueOrDefault(state.Hp) + outcome.Probability;

        if (!breakdowns.TryGetValue(state.Hp, out List<History>? seen))
            breakdowns[state.Hp] = seen = new List<History>();

        foreach (History history in state.Histories)
        {
            double chance = history.Weight * outcome.Probability;
            if (history.DiedBeforeActing)
                deathBeforeActing += chance;

            int same = seen.FindIndex(history.HasBreakdownOf);
            if (same < 0)
                seen.Add(history with { Weight = chance });
            else
                seen[same] = seen[same] with { Weight = seen[same].Weight + chance };
        }
    }

    public CreatureForecast Summary()
    {
        int likeliest = hpChances.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key;
        History breakdown = breakdowns[likeliest].MaxBy(h => h.Weight);
        return new CreatureForecast(
            id,
            likeliest,
            hpChances.GetValueOrDefault(0),
            hpChances,
            breakdown.HpLosses,
            breakdown.BlockArriving,
            deathBeforeActing
        );
    }
}

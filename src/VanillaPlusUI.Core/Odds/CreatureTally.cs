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
        deathBeforeActing += state.DeathBeforeActingChance * outcome.Probability;

        if (!breakdowns.TryGetValue(state.Hp, out List<History>? seen))
            breakdowns[state.Hp] = seen = new List<History>();

        foreach (History history in state.Histories)
            History.Add(seen, history, outcome.Probability);
    }

    public CreatureForecast Summary()
    {
        double most = hpChances.Values.Max() - CreatureForecast.ROUNDING;
        int likeliest = hpChances.Where(p => p.Value >= most).Min(p => p.Key);
        History breakdown = breakdowns[likeliest].MaxBy(h => h.Weight);
        return new CreatureForecast(
            id,
            likeliest,
            hpChances.GetValueOrDefault(0),
            hpChances,
            breakdown.HpLosses,
            breakdown.BlockArriving,
            breakdown.Overkill,
            deathBeforeActing
        );
    }
}

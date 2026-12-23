using System;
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

    /// <summary>
    ///     The breakdowns that lead to death, kept apart by their overkill.
    /// </summary>
    private readonly List<History> deaths = new();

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
        {
            // Breakdowns that differ only in overkill count as one, so overkill doesn't decide the likeliest.
            History.Add(seen, history with { Overkill = 0 }, outcome.Probability);
            if (!state.IsAlive)
                History.Add(deaths, history, outcome.Probability);
        }
    }

    public CreatureForecast Summary()
    {
        // Equal chances can differ by a rounding error, so every chance this close to the best ties with it.
        double most = hpChances.Values.Max() - HpOutcome.ROUNDING;
        return new CreatureForecast(
            hpChances
                .OrderByDescending(p => Math.Min(p.Value, most))
                .ThenBy(p => p.Key)
                .Select(p => Outcome(p.Key, p.Value))
                .ToList(),
            deathBeforeActing
        );
    }

    private HpOutcome Outcome(int hp, double chance)
    {
        History breakdown = breakdowns[hp].MaxBy(h => h.Weight);
        int overkill = hp > 0
            ? 0
            : deaths.Where(h => breakdown.HasBreakdownOf(h with { Overkill = 0 })).MaxBy(h => h.Weight).Overkill;
        return new HpOutcome(hp, chance, breakdown.HpLosses, breakdown.BlockArriving, overkill);
    }
}

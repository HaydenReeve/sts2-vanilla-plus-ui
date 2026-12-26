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
    ///     The breakdowns that lead to death, kept apart by their aftermath.
    /// </summary>
    private readonly List<History> deaths = new();

    private readonly Dictionary<int, double> hpChances = new();
    private readonly CreatureId id;
    private double deathBeforeActing;

    /// <summary>
    ///     Creates an empty tally of the creature <paramref name="id"/> names.
    /// </summary>
    public CreatureTally(CreatureId id)
    {
        this.id = id;
    }

    /// <summary>Counts one way the round can end.</summary>
    public void Add(Branch outcome)
    {
        CreatureState state = outcome.Ledger[id];
        hpChances[state.Hp] = hpChances.GetValueOrDefault(state.Hp) + outcome.Probability;
        deathBeforeActing += state.DeathBeforeActingChance * outcome.Probability;

        if (!breakdowns.TryGetValue(state.Hp, out List<History>? seen))
            breakdowns[state.Hp] = seen = new List<History>();

        foreach (History history in state.Histories)
        {
            // Breakdowns that differ only in what follows a death count as one, so that doesn't decide the likeliest.
            History.Add(seen, history with { Aftermath = default(Aftermath) }, outcome.Probability);
            if (state.Hp == 0)
                History.Add(deaths, history, outcome.Probability);
        }
    }

    /// <summary>
    ///     Returns what the outcomes added so far mean for the creature.
    /// </summary>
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
        Aftermath aftermath = hp > 0
            ? default(Aftermath)
            : deaths
                .Where(h => breakdown.HasBreakdownOf(h with { Aftermath = default(Aftermath) }))
                .MaxBy(h => h.Weight)
                .Aftermath;
        return new HpOutcome(hp, chance, breakdown.HpLosses, breakdown.BlockArriving, aftermath.Overkill)
        {
            AttackOverkill = aftermath.Attacks,
        };
    }
}

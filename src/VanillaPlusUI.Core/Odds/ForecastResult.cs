using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     Every way the round can end, with the chance of each, and what that means for each creature.
/// </summary>
/// <param name="Start">
///     The creatures' state when the round began.
/// </param>
/// <param name="Outcomes">
///     Every final state of the round, with its chance.
/// </param>
/// <param name="Truncated">
///     Whether the runner dropped its least likely branches to stay within its branch limit. The
///     chances of the kept outcomes then sum to less than one, and the shortfall is the chance the
///     forecast can't show.
/// </param>
/// <param name="DeathBeforeActingChances">
///     Each creature's chance of being dead when its turn comes in
///     <see cref="RoundStep.EnemyActions"/>.
/// </param>
// Start is part of the result shape; a later change reads it.
// ReSharper disable NotAccessedPositionalProperty.Global
public sealed record ForecastResult
(
    Ledger Start,
    IReadOnlyList<Branch> Outcomes,
    bool Truncated,
    IReadOnlyDictionary<CreatureId, double> DeathBeforeActingChances
)
// ReSharper restore NotAccessedPositionalProperty.Global
{
    /// <summary>Summarises the round for one creature.</summary>
    public CreatureForecast For(CreatureId id)
    {
        Dictionary<int, double> hp = Outcomes
            .GroupBy(b => b.Ledger[id].Hp)
            .ToDictionary(g => g.Key, g => g.Sum(b => b.Probability));
        int likeliest = hp.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key;
        CreatureState end = Outcomes.Where(b => b.Ledger[id].Hp == likeliest).MaxBy(b => b.Probability)!.Ledger[id];
        return new CreatureForecast(
            id,
            likeliest,
            hp.GetValueOrDefault(0),
            hp,
            end.HpLosses,
            end.BlockArriving,
            DeathBeforeActingChances.GetValueOrDefault(id)
        );
    }
}

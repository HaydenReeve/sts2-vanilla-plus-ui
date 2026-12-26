using System.Collections.Generic;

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
/// <param name="Creatures">Each creature's summary.</param>
// Start is part of the result shape; a later change reads it.
// ReSharper disable NotAccessedPositionalProperty.Global
public sealed record ForecastResult
(
    Ledger Start,
    IReadOnlyList<Branch> Outcomes,
    bool Truncated,
    IReadOnlyDictionary<CreatureId, CreatureForecast> Creatures
)
// ReSharper restore NotAccessedPositionalProperty.Global
{
    /// <summary>
    ///     Returns the summary of the round for one creature.
    /// </summary>
    public CreatureForecast For(CreatureId id)
    {
        return Creatures[id];
    }
}

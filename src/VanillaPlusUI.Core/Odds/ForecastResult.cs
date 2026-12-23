using System.Collections.Generic;
using System.Collections.Immutable;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     Every way the round can end, with the chance of each, and what that means for each creature.
/// </summary>
/// <param name="Outcomes">
///     Every final state of the round, with its chance.
/// </param>
/// <param name="Truncated">
///     Whether the runner dropped its least likely branches to stay within its branch limit. The
///     chances of the kept outcomes then sum to less than one, and the shortfall is the chance the
///     forecast can't show.
/// </param>
/// <param name="Creatures">Each creature's summary.</param>
public sealed record ForecastResult
    (IReadOnlyList<Branch> Outcomes, bool Truncated, IReadOnlyDictionary<CreatureId, CreatureForecast> Creatures)
{
    /// <summary>
    ///     The game's model identifiers of what each creature holds that can change HP or block this round
    ///     in a way the forecast can't work out. A creature with nothing of the kind has no entry.
    /// </summary>
    public IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> NotPreviewed { get; init; }
        = ImmutableDictionary<CreatureId, IReadOnlyList<string>>.Empty;

    /// <summary>
    ///     Returns the summary of the round for one creature.
    /// </summary>
    public CreatureForecast For(CreatureId id)
    {
        return Creatures[id];
    }
}

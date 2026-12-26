using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;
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
    ///     The receipt of the creature the forecast recorded, or <see langword="null"/> when it recorded
    ///     none.
    /// </summary>
    public Receipt? Receipt { get; init; }

    /// <summary>
    ///     The receipt of the worst way the round can go for each creature that it can cost HP or bring
    ///     block. The caller fills it from forecasts of their own.
    /// </summary>
    public IReadOnlyDictionary<CreatureId, Receipt> Worst { get; init; } = new Dictionary<CreatureId, Receipt>();

    /// <summary>
    ///     Returns the summary of the round for one creature.
    /// </summary>
    public CreatureForecast For(CreatureId id)
    {
        return Creatures[id];
    }
}

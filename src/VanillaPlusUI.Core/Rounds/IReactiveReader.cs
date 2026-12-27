using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     Forecasts what an effect does in response to a change, such as Beacon of Hope sharing block a
///     player gains. Other mods implement this interface to forecast their own reactions.
/// </summary>
public interface IReactiveReader
{
    /// <summary>
    ///     Returns the effects this reader forecasts in response to <paramref name="change"/>.
    /// </summary>
    IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger);

    /// <summary>
    ///     Returns what answers <paramref name="hit"/> before the same hit reaches the next creature. The
    ///     hit comes to <see cref="React"/> as well once it has landed on them all, marked as
    ///     <see cref="HitLanded.IsAnsweredAhead"/> when anything did.
    /// </summary>
    IEnumerable<ForecastEffect> ReactAhead(HitLanded hit, Ledger ledger)
    {
        return [];
    }
}

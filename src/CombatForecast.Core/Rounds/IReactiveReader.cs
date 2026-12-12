using System.Collections.Generic;
using CombatForecast.Core.Ledgers;

namespace CombatForecast.Core.Rounds
{
    /// <summary>
    /// Forecasts what an effect does in response to a change, such as Beacon of Hope sharing block a player gains.
    /// Other mods implement this interface to forecast their own reactions.
    /// </summary>
    public interface IReactiveReader
    {
        /// <summary>Returns the effects this reader forecasts in response to <paramref name="change"/>.</summary>
        IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger);
    }
}

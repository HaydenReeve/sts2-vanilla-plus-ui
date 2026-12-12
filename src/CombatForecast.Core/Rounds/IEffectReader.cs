using System.Collections.Generic;
using CombatForecast.Core.Ledgers;

namespace CombatForecast.Core.Rounds
{
    /// <summary>
    /// Reads one kind of effect, such as an orb or an enemy's intent, and forecasts what it does at each step.
    /// Other mods implement this interface to forecast their own effects.
    /// </summary>
    public interface IEffectReader
    {
        /// <summary>Returns the effects this reader forecasts at <paramref name="step"/>, given the branch's state.</summary>
        IEnumerable<ForecastEffect> Read(RoundStep step, Ledger ledger);
    }
}

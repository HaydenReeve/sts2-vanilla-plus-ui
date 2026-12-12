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
        /// <summary>
        /// Returns the effects this reader forecasts for <paramref name="actor"/> at <paramref name="step"/>,
        /// given the branch's state. The runner asks once per creature, in combat order.
        /// </summary>
        IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger);
    }
}

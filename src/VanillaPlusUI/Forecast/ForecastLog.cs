using System;
using System.Diagnostics;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Debug builds only: logs the forecast and a dispatch parity check at the start of each player turn, so the
    /// forecast can be checked against the game before any display exists.
    /// </summary>
    internal static class ForecastLog
    {
        [Conditional("DEBUG")]
        public static void Attach()
        {
            try
            {
                CombatManager.Instance.TurnStarted += OnTurnStarted;
            }
            catch (Exception ex)
            {
                Log.Warn($"[VanillaPlusUI] Couldn't attach the debug forecast log: {ex.Message}");
            }
        }

        private static void OnTurnStarted(CombatState combat)
        {
            // The game raises this event inside its turn start, so nothing may escape the handler.
            try
            {
                Write(combat);
            }
            catch (Exception ex)
            {
                Log.Warn($"[VanillaPlusUI] The debug forecast log failed: {ex.Message}");
            }
        }

        private static void Write(CombatState combat)
        {
            if (combat.CurrentSide != CombatSide.Player || ForecastService.TryForecast() is not { } result)
            {
                return;
            }

            string lines = string.Join("\n", combat.Creatures.Select(c =>
            {
                CreatureForecast f = result.For(CreatureMap.IdOf(c));
                return $"  {c.Name} #{c.CombatId}: {c.CurrentHp} -> {f.LikeliestHp} (death {f.DeathChance:P0}, outcomes {f.HpChances.Count})";
            }));
            Log.Info($"[VanillaPlusUI] Forecast at round {combat.RoundNumber} (truncated {result.Truncated}):\n{lines}");
            if (RunManager.Instance.DebugOnlyGetState() is { } run)
            {
                DispatchParity.Check(run, combat);
            }
        }
    }
}

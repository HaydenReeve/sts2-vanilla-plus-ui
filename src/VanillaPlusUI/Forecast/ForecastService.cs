using System;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Forecasts the rest of the round from the live combat. It reads the game and never changes it, so the mod
    /// works when only one player in the party runs it.
    /// </summary>
    internal static class ForecastService
    {
        private static readonly RoundStep[] Round = Enum.GetValues<RoundStep>();

        /// <summary>
        /// Returns the forecast, or <see langword="null"/> when no combat is in progress or a reader fails,
        /// in which case the display shows the round as not previewed.
        /// </summary>
        public static ForecastResult? TryForecast()
        {
            if (!CombatManager.Instance.IsInProgress || CombatManager.Instance.IsOverOrEnding)
            {
                return null;
            }

            try
            {
                Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
                if (me?.Creature.CombatState is not { } combat)
                {
                    return null;
                }

                return WithPurityCheck(me.RunState, () => Forecast(me.RunState, combat));
            }
            catch (Exception ex)
            {
                Log.Warn($"[VanillaPlusUI] The forecast failed and shows as not previewed: {ex}");
                return null;
            }
        }

        private static ForecastResult Forecast(IRunState run, ICombatState combat)
        {
            (var ledger, CreatureMap map) = LedgerReader.Read(combat);
            var runner = new ForecastRunner(
                new DamageResolver(new GameDamageStages(run, combat, map)),
                [new BlockClearReader(map), new PoisonReader(map), new IntentReader(map), new DoomReader()],
                []);
            return runner.Run(ledger, Round);
        }

        /// <summary>
        /// In debug builds, confirms the forecast left the combat checksum unchanged, which co-op sync depends on.
        /// </summary>
        private static ForecastResult WithPurityCheck(IRunState run, Func<ForecastResult> forecast)
        {
#if DEBUG
            uint before = Checksum(run);
            ForecastResult result = forecast();
            uint after = Checksum(run);
            if (before != after)
            {
                Log.Error($"[VanillaPlusUI] The forecast changed the combat checksum from {before} to {after}.");
            }

            return result;
#else
            return forecast();
#endif
        }

#if DEBUG
        private static uint Checksum(IRunState run) =>
            RunManager.Instance.ChecksumTracker.GenerateChecksum(MegaCrit.Sts2.Core.Entities.Multiplayer.NetFullCombatState.FromRun(run, null));
#endif
    }
}

using System;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Forecast.Readers;
using VanillaPlusUI.Overlay;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Forecasts the rest of the round from the live combat. It reads the game and never changes it, so the mod
    /// works when only one player in the party runs it. Call it on the main thread only.
    /// </summary>
    internal static class ForecastService
    {
        private static readonly RoundStep[] Round = Enum.GetValues<RoundStep>();

        private static CombatId? _lastFailedCombat;
        private static CombatId? _selfTestedCombat;

        /// <summary>
        /// Returns the forecast, or <see langword="null"/> outside the players' turn of a combat, off the main
        /// thread, or when a reader fails, in which case the display shows the round as not previewed.
        /// </summary>
        public static ForecastResult? TryForecast()
        {
            try
            {
                if (!NGame.IsMainThread() || !CombatManager.Instance.IsInProgress || CombatManager.Instance.IsOverOrEnding)
                {
                    return null;
                }

                Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
                if (me?.Creature.CombatState is not { CurrentSide: CombatSide.Player } combat)
                {
                    return null;
                }

                return WithPurityCheck(me.RunState, () => Forecast(me.RunState, combat));
            }
            catch (Exception ex)
            {
                // A failing reader fails on every frame, so log it once per combat.
                CombatId? combatId = CombatManager.Instance.CurrentCombatId;
                if (combatId != _lastFailedCombat)
                {
                    _lastFailedCombat = combatId;
                    Log.Warn($"[VanillaPlusUI] The forecast failed and shows as not previewed: {ex}");
                }

                return null;
            }
        }

        private static ForecastResult Forecast(IRunState run, ICombatState combat)
        {
            (var ledger, CreatureMap map) = LedgerReader.Read(combat);
            SelfTestOnce(combat, ledger);
            var runner = new ForecastRunner(
                new DamageResolver(new GameDamageStages(run, combat, map, new OverlayFrame(ledger))),
                [new BlockClearReader(map), new PoisonReader(), new IntentReader(map), new DoomReader(), new DurationReader(map)],
                [new SlipperyReader(), new BufferReader()]);
            return runner.Run(ledger, Round);
        }

        /// <summary>
        /// Turns the overlay on once its self-test passes in a combat. A failure removes the patches for the session.
        /// </summary>
        private static void SelfTestOnce(ICombatState combat, Ledger ledger)
        {
            CombatId? combatId = CombatManager.Instance.CurrentCombatId;
            if (!OverlayPatches.Applied || _selfTestedCombat == combatId)
            {
                return;
            }

            PowerOverlay.Enabled = false;
            bool? passed;
            try
            {
                passed = OverlaySelfTest.Run(combat, ledger);
            }
            catch
            {
                OverlayPatches.Remove();
                throw;
            }

            if (passed is null)
            {
                return;
            }

            _selfTestedCombat = combatId;
            if (passed.Value)
            {
                PowerOverlay.Enabled = true;
            }
            else
            {
                OverlayPatches.Remove();
            }
        }

        /// <summary>
        /// In debug builds, confirms the forecast left the combat's synced state unchanged. The comparison covers
        /// what the co-op checksum covers: HP, block, power amounts, RNG, card piles, orbs, and relics. It does
        /// not cover power internal data or monster fields.
        /// </summary>
        private static ForecastResult WithPurityCheck(IRunState run, Func<ForecastResult> forecast)
        {
#if DEBUG
            byte[] before = SyncedState(run);
            ForecastResult result = forecast();
            if (!before.AsSpan().SequenceEqual(SyncedState(run)))
            {
                Log.Error("[VanillaPlusUI] The forecast changed the combat's synced state.");
            }

            return result;
#else
            return forecast();
#endif
        }

#if DEBUG
        /// <summary>Serialises the state the co-op checksum hashes, with a writer of our own so the game's is untouched.</summary>
        private static byte[] SyncedState(IRunState run)
        {
            var writer = new MegaCrit.Sts2.Core.Multiplayer.Serialization.PacketWriter();
            writer.Write(MegaCrit.Sts2.Core.Entities.Multiplayer.NetFullCombatState.FromRun(run, null));
            writer.ZeroByteRemainder();
            return writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
        }
#endif
    }
}

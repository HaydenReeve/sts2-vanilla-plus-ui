using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Overlay;
using VanillaPlusUI.Settings;

namespace VanillaPlusUI
{
    /// <summary>
    /// Entry point the game calls when it loads the mod.
    /// </summary>
    [ModInitializer(nameof(Initialize))]
    public static class ModEntry
    {
        /// <summary>The mod's ID, which also names its settings folder.</summary>
        public const string Id = "VanillaPlusUI";

        /// <summary>
        /// Runs once during Slay the Spire 2 mod initialization.
        /// </summary>
        public static void Initialize()
        {
            VanillaPlusSettings settings = VanillaPlusSettings.Load();
            if (settings.LedgerAwareHooks)
            {
                ForecastService.OverlayPatched = OverlayPatches.TryApply(new Harmony("HaydenReeve.VanillaPlusUI"));
            }

#if DEBUG
            ForecastLog.Attach();
#endif
            Log.Info($"[VanillaPlusUI] Initialized; ledger-aware hooks {(ForecastService.OverlayPatched ? "patched" : "off")}.");
        }
    }
}

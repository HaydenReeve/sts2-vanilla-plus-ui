using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI
{
    /// <summary>
    /// Entry point the game calls when it loads the mod.
    /// </summary>
    [ModInitializer(nameof(Initialize))]
    public static class ModEntry
    {
        /// <summary>
        /// Runs once during Slay the Spire 2 mod initialization.
        /// </summary>
        public static void Initialize()
        {
            ForecastLog.Attach();
            Log.Info("[VanillaPlusUI] Initialized.");
        }
    }
}

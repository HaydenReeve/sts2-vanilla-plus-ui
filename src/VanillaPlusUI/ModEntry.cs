using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace CombatForecast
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
            Log.Info("[CombatForecast] Initialized.");
        }
    }
}

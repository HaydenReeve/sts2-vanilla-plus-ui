using System;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace VanillaPlusUI.Settings
{
    /// <summary>
    /// The mod's settings, stored as JSON in the game's per-mod storage. A missing or unreadable file means the defaults.
    /// </summary>
    /// <param name="LedgerAwareHooks">Whether the game's hooks see the forecast's power amounts.</param>
    internal sealed record VanillaPlusSettings(bool LedgerAwareHooks = true)
    {
        private const string FileName = "settings.json";

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static VanillaPlusSettings Load()
        {
            try
            {
                string? text = ModStorage.For(ModEntry.Id).ReadText(FileName);
                return text is null ? new VanillaPlusSettings() : JsonSerializer.Deserialize<VanillaPlusSettings>(text, Json) ?? new VanillaPlusSettings();
            }
            catch (Exception ex)
            {
                Log.Warn($"[VanillaPlusUI] Couldn't read {FileName}, so the defaults apply: {ex.Message}");
                return new VanillaPlusSettings();
            }
        }
    }
}

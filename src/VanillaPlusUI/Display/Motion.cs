using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace VanillaPlusUI.Display;

/// <summary>
///     Whether the display moves. The game has no setting for reduced motion, so its fast mode
///     decides.
/// </summary>
internal static class Motion
{
    /// <summary>
    ///     Whether a change plays out. When it doesn't, the display goes straight to the end state.
    /// </summary>
    public static bool Plays =>
        SaveManager.Instance.PrefsSave.FastMode is not (FastModeType.Fast or FastModeType.Instant);
}

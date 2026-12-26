using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace VanillaPlusUI.Display;

/// <summary>
///     Whether the display moves. The game has no setting for reduced motion, so its speed decides, as
///     it does for the game's own animation for new block.
/// </summary>
internal static class Motion
{
    /// <summary>
    ///     Whether a change plays out, as it does at every speed but Instant. When it doesn't, the display
    ///     goes straight to the end state. What moves at rest does so at every speed, as the game's
    ///     intents do.
    /// </summary>
    public static bool Plays => SaveManager.Instance.PrefsSave.FastMode != FastModeType.Instant;
}

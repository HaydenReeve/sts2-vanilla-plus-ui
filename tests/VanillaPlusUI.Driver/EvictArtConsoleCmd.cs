using Godot;

using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Loads and evicts <c>skull.png</c> from <see cref="AssetCache"/>. Verifies that the cache
///     disposes its copy while <see cref="Art.SkullIcon"/> and <see cref="Art.ArrowIcon"/> stay usable
///     and <see cref="ModEntry.Failsafe"/> stays armed.
/// </summary>
public sealed class EvictArtConsoleCmd : AbstractConsoleCmd
{
    private const string SKULL_PATH = "res://images/ui/emote/skull.png";

    private static Texture2D? cachedSkull;

    /// <inheritdoc/>
    public override string CmdName => "evictart";

    /// <inheritdoc/>
    public override string Args => "<stage|check>";

    /// <inheritdoc/>
    public override string Description => "Loads and evicts skull.png from AssetCache, then checks Art isolation.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is not ["stage" or "check"])
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        if (!DriverEntry.HasDisplay)
            return new CmdResult(true, "No display mod loaded.");

        return args[0] == "stage" ? Stage() : Check();
    }

    private static CmdResult Stage()
    {
        cachedSkull = PreloadManager.Cache.GetTexture2D(SKULL_PATH);
        PreloadManager.Cache.UnloadMissedCacheAssets();
        Log.Info($"[Driver] Staged eviction of {SKULL_PATH}; valid={GodotObject.IsInstanceValid(cachedSkull)}.");
        return new CmdResult(true, "Eviction staged.");
    }

    private static CmdResult Check()
    {
        bool cacheDisposed = cachedSkull is not null && !GodotObject.IsInstanceValid(cachedSkull);
        bool skullValid = Art.IsUsable(Art.SkullIcon.Texture) && !ReferenceEquals(Art.SkullIcon.Texture, Art.Missing);
        bool arrowValid = Art.IsUsable(Art.ArrowIcon.Texture);
        bool armed = !ModEntry.Failsafe.Tripped;

        string summary
            = $"cacheDisposed={cacheDisposed}, skullValid={skullValid}, arrowValid={arrowValid}, armed={armed}";

        if (cacheDisposed && skullValid && arrowValid && armed)
        {
            Log.Info($"[Driver] evictart check passed: {summary}");
            return new CmdResult(true, summary);
        }

        Log.Error($"[VanillaPlusUI] evictart check failed: {summary}");
        return new CmdResult(false, summary);
    }
}

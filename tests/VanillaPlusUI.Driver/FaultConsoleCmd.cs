using System;

using HarmonyLib;

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Makes the display throw each time the game sets a health bar out, to prove that the fight
///     carries on without the mod, or stops it from throwing.
/// </summary>
public sealed class FaultConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "fault";

    /// <inheritdoc/>
    public override string Args => "<on|off>";

    /// <inheritdoc/>
    public override string Description => "Makes the forecast's display throw, or stops it.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is not ["on" or "off"])
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        if (DriverEntry.HasDisplay)
            Break(args[0] == "on");

        return new CmdResult(true, $"Fault {args[0]}.");
    }

    private static void Break(bool on)
    {
        Harmony harmony = new("VanillaPlusUI.Driver.Fault");
        harmony.UnpatchAll(harmony.Id);
        if (!on)
            return;

        // A release build can inline the small Layout.Place, and a patch on it then does nothing.
        harmony.Patch(
            AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Refresh)),
            new HarmonyMethod(typeof(FaultConsoleCmd), nameof(BeforeRefresh))
        );
    }

    private static void BeforeRefresh()
    {
        throw new InvalidOperationException("The fault command broke the display.");
    }
}

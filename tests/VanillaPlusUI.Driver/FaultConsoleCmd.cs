using System;

using HarmonyLib;

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Makes the display throw the next time the game sets a health bar out, to prove that the fight
///     carries on without the mod.
/// </summary>
public sealed class FaultConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "fault";

    /// <inheritdoc/>
    public override string Args => "";

    /// <inheritdoc/>
    public override string Description => "Makes the forecast's display throw.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (DriverEntry.HasDisplay)
            Break();

        return new CmdResult(true, "The display throws from now on.");
    }

    private static void Break()
    {
        new Harmony("VanillaPlusUI.Driver.Fault").Patch(
            AccessTools.Method(typeof(Layout), nameof(Layout.Place)),
            new HarmonyMethod(typeof(FaultConsoleCmd), nameof(BeforePlace))
        );
    }

    private static void BeforePlace()
    {
        throw new InvalidOperationException("The fault command broke the display.");
    }
}

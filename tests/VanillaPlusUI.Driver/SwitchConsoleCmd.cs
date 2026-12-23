using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Does what the player's key does: switches the forecast off, or on again.
/// </summary>
public sealed class SwitchConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "switch";

    /// <inheritdoc/>
    public override string Args => "";

    /// <inheritdoc/>
    public override string Description => "Switches the forecast off or on, as the key does.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (DriverEntry.HasDisplay)
            Switch();

        return new CmdResult(true, "Switched.");
    }

    private static void Switch()
    {
        ModEntry.Failsafe.Run(ForecastDisplay.Toggle);
    }
}

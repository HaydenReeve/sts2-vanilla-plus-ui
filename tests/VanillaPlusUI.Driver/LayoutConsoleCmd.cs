using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Switches the forecast's layout while the game runs, on every copy that has the display.
/// </summary>
public sealed class LayoutConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "layout";

    /// <inheritdoc/>
    public override string Args => "<a|b|c|vanilla>";

    /// <inheritdoc/>
    public override string Description => "Switches between the forecast's layouts and the plain game.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is not ["a" or "b" or "c" or "vanilla"])
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        if (DriverEntry.HasDisplay)
            Use(args[0]);

        return new CmdResult(true, $"Layout {args[0]}.");
    }

    private static void Use(string name)
    {
        ForecastDisplay.Use(
            name switch
            {
                "a" => new BesideTheBarLayout(),
                "b" => new BarAndCaptionLayout(),
                "c" => new PriceOfEndTurnLayout(),
                _ => null,
            }
        );
    }
}

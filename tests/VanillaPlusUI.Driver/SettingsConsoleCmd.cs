using Godot;

using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Opens the game's settings, during a run or from the main menu, and presses the mod's tickbox in
///     them. The game makes that screen from its own scenes, so only a running game can show whether
///     the row still fits in it.
/// </summary>
public sealed class SettingsConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "settings";

    /// <inheritdoc/>
    public override string Args => "<open|row|press|close> [reports]";

    /// <inheritdoc/>
    public override string Description =>
        "Opens or closes the settings, or goes to the Vanilla+ UI tickbox in them or presses it.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        NRun? run = NRun.Instance;
        Node? screen = run is null ? NGame.Instance!.MainMenu : run;
        string row = args is [_, "reports"] ? "VanillaPlusUIReports" : "VanillaPlusUI";
        NTickbox? tickbox = screen?.FindChild(row, owned: false)?.GetNode<NTickbox>("SettingsTickbox");

        switch (args is [.. var first, "reports"] ? first : args)
        {
            case ["open"] when run is null:
                NGame.Instance!.MainMenu!.OpenSettingsMenu();
                return new CmdResult(true, "Opened the settings of the main menu.");

            case ["open"]:
                _ = run.GlobalUi.SubmenuStack.ShowScreen(CapstoneSubmenuType.Settings);
                return new CmdResult(true, "Opened the settings.");

            case ["row"] when tickbox is not null:
                // The page scrolls to whatever a controller goes to.
                PointConsoleCmd.SetInput(InputType.Controller);
                tickbox.GrabFocus();
                return new CmdResult(true, "Went to the tickbox.");

            case ["press"] when tickbox is not null:
                tickbox.ForceToggleTick();
                return new CmdResult(true, $"The tickbox is {(tickbox.IsTicked ? "ticked" : "empty")}.");

            case ["row" or "press"]:
                return new CmdResult(false, "The settings have no Vanilla+ UI row.");

            case ["close"] when run is null:
                NGame.Instance!.MainMenu!.SubmenuStack.Pop();
                return new CmdResult(true, "Closed the settings of the main menu.");

            case ["close"]:
                NCapstoneContainer.Instance?.Close();
                return new CmdResult(true, "Closed the settings.");

            default:
                return new CmdResult(false, $"Usage: {CmdName} {Args}");
        }
    }
}

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Answers the question about bug reports. The game's own <c>press</c> needs the focus, which a
///     window in the background doesn't have.
/// </summary>
public sealed class QuestionConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "question";

    /// <inheritdoc/>
    public override string Args => "<yes|no>";

    /// <inheritdoc/>
    public override string Description => "Answers the question about bug reports on the main menu.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is not ["yes" or "no"])
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        if (NModalContainer.Instance?.OpenModal is not NGenericPopup box)
            return new CmdResult(false, "No question is open.");

        NVerticalPopup popup = box.GetNode<NVerticalPopup>("VerticalPopup");
        NPopupYesNoButton button = args[0] == "yes" ? popup.YesButton : popup.NoButton;
        if (!button.IsEnabled)
            return new CmdResult(false, "The answers don't work yet.");

        button.ForceClick();
        return new CmdResult(true, $"Answered {args[0]}.");
    }
}

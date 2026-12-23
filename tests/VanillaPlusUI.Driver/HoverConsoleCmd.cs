using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Shows the current board as if a card were hovered: one that gives you block, one that costs you
///     HP, or one that hits the first enemy.
/// </summary>
public sealed class HoverConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "hover";

    /// <inheritdoc/>
    public override string Args => "<block|cost|hit|off> [amount:int]";

    /// <inheritdoc/>
    public override string Description => "Shows the board as if a card were hovered, or lets go of it.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        int amount = 0;
        if (args is not ["off"]
            && !(args is ["block" or "cost" or "hit", { } number] && int.TryParse(number, out amount)))
            return new CmdResult(false, $"Usage, after a board: {CmdName} {Args}");

        if (DriverEntry.HasDisplay)
            BoardConsoleCmd.Hover(args[0], amount);

        return new CmdResult(true, $"Hover {string.Join(' ', args)}.");
    }
}

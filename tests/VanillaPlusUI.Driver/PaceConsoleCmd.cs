using System;

using Godot;

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Sets the game's fast mode, and slows the game down so that a screenshot lands on a chosen
///     moment of an animation. The script's own waits stay in real seconds.
/// </summary>
public sealed class PaceConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "pace";

    /// <inheritdoc/>
    public override string Args => "<normal|fast|instant> [percent:int]";

    /// <inheritdoc/>
    public override string Description => "Sets the game's fast mode, and its speed as a percentage.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        int percent = 100;
        if (args.Length is < 1 or > 2
            || !Enum.TryParse(args[0], true, out FastModeType mode)
            || (args.Length == 2 && (!int.TryParse(args[1], out percent) || percent is < 1 or > 100)))
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        SaveManager.Instance.PrefsSave.FastMode = mode;
        Engine.TimeScale = percent / 100d;
        return new CmdResult(true, $"Fast mode {mode}, at {percent}% speed.");
    }
}

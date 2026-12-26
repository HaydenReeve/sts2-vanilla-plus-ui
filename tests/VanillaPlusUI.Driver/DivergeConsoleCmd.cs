using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Breaks a co-op run on purpose, to prove that a divergence is noticed. The command runs on every
///     copy of the game, and only the named player's copy takes 1 HP from the player who sent it.
/// </summary>
public sealed class DivergeConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "diverge";

    /// <inheritdoc/>
    public override string Args => "<net-id:ulong>";

    /// <inheritdoc/>
    public override string Description => "Makes one player's copy of the game disagree with the others.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (issuingPlayer is null || args.Length != 1 || !ulong.TryParse(args[0], out ulong netId))
            return new CmdResult(false, $"Usage, during a run: {CmdName} {Args}");
        if (LocalContext.NetId != netId)
            return new CmdResult(true, $"Left this copy alone. {netId} diverges.");

        issuingPlayer.Creature.SetCurrentHpInternal(issuingPlayer.Creature.CurrentHp - 1);
        return new CmdResult(true, "Took 1 HP on this copy only.");
    }
}

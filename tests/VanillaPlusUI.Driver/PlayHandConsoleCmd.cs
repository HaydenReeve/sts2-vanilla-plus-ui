using System.Linq;
using System.Threading.Tasks;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Plays a turn as a hasty player would: every card that can be played, from left to right, on the
///     first enemy.
/// </summary>
public sealed class PlayHandConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "playhand";

    /// <inheritdoc/>
    public override string Args => "";

    /// <inheritdoc/>
    public override string Description => "Plays every card in your hand that can be played.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        return issuingPlayer?.PlayerCombatState is null
            ? new CmdResult(false, "This needs a fight.")
            : new CmdResult(Play(issuingPlayer), true, "Played the hand.");
    }

    private static async Task Play(Player player)
    {
        const double PAUSE = 0.9;

        while (CombatManager.Instance.IsInProgress)
        {
            Creature? enemy = player.Creature.CombatState?.Enemies.FirstOrDefault(e => e.IsHittable);
            if (enemy is null
                || !player.PlayerCombatState!
                    .Hand.Cards.ToList()
                    .Any(c => c.TryManualPlay(c.IsValidTarget(enemy) ? enemy : null)))
                return;

            SceneTree tree = (SceneTree)Engine.GetMainLoop();
            await tree.ToSignal(tree.CreateTimer(PAUSE), SceneTreeTimer.SignalName.Timeout);
        }
    }
}

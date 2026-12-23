using System;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Answers what turn effects ask from the live combat. The block modifiers are the ones the game's
///     own card previews run, so they only read. They run over the listeners
///     <see cref="LedgerListeners"/> has for the ledger, so they see the forecast's power amounts.
/// </summary>
internal sealed class GameTurnStages : ITurnStages
{
    private readonly ICombatState combat;

    /// <summary>
    ///     Whether something holds the fight open after its last enemy dies, such as a monster that
    ///     splits.
    /// </summary>
    private readonly Lazy<bool> heldOpen;

    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    public GameTurnStages(ICombatState combat, CreatureMap map, LedgerListeners listeners)
    {
        this.combat = combat;
        this.map = map;
        this.listeners = listeners;
        heldOpen = new Lazy<bool>(() => combat
            .IterateHookListeners()
            .Any(l => LedgerListeners.IsFromGame(l) && l.ShouldStopCombatFromEnding())
        );
    }

    public decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return Hook.ModifyBlock(
            listeners.For(ledger).Combat,
            map[target],
            amount,
            ValueProp.Unpowered,
            null,
            null,
            out _
        );
    }

    public bool CanBeHit(CreatureId target)
    {
        return Hook.ShouldAllowHitting(combat, map[target]);
    }

    public bool FightContinues(Ledger ledger)
    {
        return ledger.Alive(Side.Enemy).Any(e => map[e.Id].IsPrimaryEnemy) || heldOpen.Value;
    }
}

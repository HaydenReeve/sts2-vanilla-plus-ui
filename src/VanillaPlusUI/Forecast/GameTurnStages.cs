using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Answers what turn effects ask through the game's own dispatchers, over the listeners
///     <see cref="LedgerListeners"/> has for the ledger, so they see the forecast's power amounts. The
///     block modifiers are the ones the game's own card previews run, so they only read.
/// </summary>
internal sealed class GameTurnStages : ITurnStages
{
    /// <summary>
    ///     Whether something holds the fight open after its last enemy dies, such as a monster that
    ///     splits. It goes by the start of the round, because the game asks while the dead enemy still has
    ///     its powers, and <see cref="LedgerListeners"/> leaves those out.
    /// </summary>
    private readonly Lazy<bool> heldOpen;

    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    public GameTurnStages(ICombatState combat, CreatureMap map, LedgerListeners listeners)
    {
        this.map = map;
        this.listeners = listeners;
        heldOpen = new Lazy<bool>(() => combat
            .IterateHookListeners()
            .Any(l => LedgerListeners.IsFromGame(l) && l.ShouldStopCombatFromEnding())
        );
    }

    public decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return ModifyBlock(target, amount, listeners.For(ledger), out _);
    }

    public bool CanBeHit(CreatureId target, Ledger ledger)
    {
        return Hook.ShouldAllowHitting(listeners.For(ledger).Combat, map[target]);
    }

    public bool FightContinues(Ledger ledger)
    {
        return ledger.Alive(Side.Enemy).Any(e => map[e.Id].IsPrimaryEnemy) || heldOpen.Value;
    }

    /// <summary>
    ///     Runs the game's block modifiers over the hook listeners of <paramref name="states"/>.
    /// </summary>
    public decimal ModifyBlock(
        CreatureId target,
        decimal amount,
        HookStates states,
        out IEnumerable<AbstractModel> modifiers
    )
    {
        return Hook.ModifyBlock(states.Combat, map[target], amount, ValueProp.Unpowered, null, null, out modifiers);
    }
}

using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Answers what turn effects ask through the game's own dispatchers, over the listeners
///     <see cref="LedgerListeners"/> has for the ledger, so they see the forecast's power amounts. The
///     block modifiers are the ones the game's own card previews run, so they only read.
/// </summary>
internal sealed class GameTurnStages : ITurnStages
{
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    /// <summary>
    ///     Whether something holds the fight open after its last enemy dies, such as a monster that
    ///     splits. It goes by the start of the round, because the game asks while the dead enemy still has
    ///     its powers, and <see cref="LedgerListeners"/> leaves those out.
    /// </summary>
    public bool HeldOpen { get; }

    /// <summary>Creates the stages for one forecast.</summary>
    public GameTurnStages(ICombatState combat, CreatureMap map, LedgerListeners listeners)
    {
        this.map = map;
        this.listeners = listeners;
        HeldOpen = KnownAnswers.Keep(
            combat,
            nameof(HeldOpen),
            () => combat
                .IterateHookListeners()
                .Any(l => LedgerListeners.IsFromGame(l) && l.ShouldStopCombatFromEnding())
        );
    }

    /// <inheritdoc/>
    public decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return ModifyBlock(target, amount, listeners.For(ledger), out _);
    }

    /// <inheritdoc/>
    public bool CanBeHit(CreatureId target, Ledger ledger)
    {
        // One that has come back in the round is done with what kept it from being hit.
        return map[target].IsDead || Hook.ShouldAllowHitting(listeners.For(ledger).Combat, map[target]);
    }

    /// <inheritdoc/>
    public bool FightContinues(Ledger ledger)
    {
        if (HeldOpen)
            return true;

        foreach (CreatureState creature in ledger.Creatures)
        {
            if (creature.Side == Side.Enemy && creature.IsAlive && map[creature.Id].IsPrimaryEnemy)
                return true;
        }

        return false;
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

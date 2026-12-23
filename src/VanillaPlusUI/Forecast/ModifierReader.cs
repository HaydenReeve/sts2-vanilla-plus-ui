using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Reads what each modifier does from the game's own dispatchers, which it runs over ever shorter
///     lists of hook listeners. A power, a relic, and any listener from another mod all come out the
///     same way.
/// </summary>
internal sealed class ModifierReader : IModifierReader
{
    private readonly GameDamageStages damage;
    private readonly LedgerListeners listeners;
    private readonly ModifierTrace<AbstractModel> trace = new();
    private readonly GameTurnStages turns;

    private HookStates? cut;
    private HookStates? whole;

    public ModifierReader(LedgerListeners listeners, GameDamageStages damage, GameTurnStages turns)
    {
        this.listeners = listeners;
        this.damage = damage;
        this.turns = turns;
    }

    public IReadOnlyList<Modifier> OfDamage(DamageRequest request, Ledger ledger)
    {
        return Read(
            request.Amount,
            ledger,
            states => (damage.ModifyDamage(request, states, out IEnumerable<AbstractModel> changed), changed.Count())
        );
    }

    public IReadOnlyList<Modifier> OfHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger
    )
    {
        return Read(
            amount,
            ledger,
            states => (
                damage.ModifyHpLost(request, receiver, amount, phase, states, out IEnumerable<AbstractModel> changed),
                changed.Count())
        );
    }

    public IReadOnlyList<Modifier> OfBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return Read(
            amount,
            ledger,
            states => (turns.ModifyBlock(target, amount, states, out IEnumerable<AbstractModel> changed),
                changed.Count())
        );
    }

    private IReadOnlyList<Modifier> Read(
        decimal amount,
        Ledger ledger,
        Func<HookStates, (decimal Result, int Count)> calculate
    )
    {
        HookStates states = CutOf(listeners.For(ledger));
        return trace.Read(amount, () => calculate(states), l => (l.Id.ToString(), CreatureMap.TryIdOf(HolderOf(l))));
    }

    /// <summary>
    ///     Returns <paramref name="states"/> with the hook listeners cut where the trace says.
    /// </summary>
    private HookStates CutOf(HookStates states)
    {
        if (cut is not null && ReferenceEquals(states, whole))
            return cut;

        whole = states;
        cut = new HookStates(
            StandIn.For(
                states.Run,
                nameof(IRunState.IterateHookListeners),
                trace.Cut(states.Run.IterateHookListeners(states.Combat).ToList())
            ),
            StandIn.For(
                states.Combat,
                nameof(ICombatState.IterateHookListeners),
                trace.Cut(states.Combat.IterateHookListeners().ToList())
            )
        );
        return cut;
    }

    private static Creature? HolderOf(AbstractModel listener)
    {
        return listener switch
        {
            PowerModel power => LedgerListeners.OwnerOf(power),
            RelicModel relic => relic.Owner?.Creature,
            _ => null,
        };
    }
}

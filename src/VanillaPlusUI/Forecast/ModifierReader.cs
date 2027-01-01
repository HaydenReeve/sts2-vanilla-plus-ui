using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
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
///     same way. Many branches ask the same thing, so <see cref="LedgerListeners"/> keeps each answer.
/// </summary>
internal sealed class ModifierReader : IModifierReader
{
    private readonly GameDamageStages damage;

    private readonly LedgerListeners listeners;
    private readonly ModifierTrace<AbstractModel> trace = new();
    private readonly GameTurnStages turns;

    private HookStates? cut;
    private HookStates? whole;

    /// <summary>
    ///     Creates a reader for one forecast, over the stages it asks.
    /// </summary>
    public ModifierReader(LedgerListeners listeners, GameDamageStages damage, GameTurnStages turns)
    {
        this.listeners = listeners;
        this.damage = damage;
        this.turns = turns;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Modifier> OfDamage(DamageRequest request, Ledger ledger)
    {
        return Read(
            (request, GameDamageStages.Card(request)),
            request.Amount,
            listeners.ForDamage(ledger),
            states => (damage.ModifyDamage(request, states, out IEnumerable<AbstractModel> changed), Count(changed))
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<Modifier> OfHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger
    )
    {
        return Read(
            (request, GameDamageStages.Card(request), receiver, amount, phase),
            amount,
            listeners.For(ledger),
            states => (
                damage.ModifyHpLost(request, receiver, amount, phase, states, out IEnumerable<AbstractModel> changed),
                Count(changed))
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<Modifier> OfBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return Read(
            (target, amount),
            amount,
            listeners.For(ledger),
            states => (turns.ModifyBlock(target, amount, states, out IEnumerable<AbstractModel> changed),
                Count(changed))
        );
    }

    /// <summary>
    ///     Counts the modifiers that a hook of the game says it <paramref name="found"/>. Harmony empties
    ///     that argument when a mod's patch on the hook asks for all the arguments at once.
    /// </summary>
    private static int Count(IEnumerable<AbstractModel>? found)
    {
        return found?.Count() ?? 0;
    }

    private IReadOnlyList<Modifier> Read(
        object asked,
        decimal amount,
        HookStates states,
        Func<HookStates, (decimal Result, int Count)> calculate
    )
    {
        if (!listeners.Modifiers.TryGetValue((states, asked), out IReadOnlyList<Modifier>? found))
        {
            HookStates walked = CutOf(states);
            listeners.Modifiers[(states, asked)] = found
                = trace.Read(amount, () => calculate(walked), l => l.Id.ToString());
        }

        return found;
    }

    /// <summary>
    ///     Returns <paramref name="states"/> with the hook listeners cut where the trace says.
    /// </summary>
    private HookStates CutOf(HookStates states)
    {
        if (cut is not null && ReferenceEquals(states, whole))
            return cut;

        whole = states;
        cut = states with
        {
            Run = StandIn.For(
                states.Run,
                nameof(IRunState.IterateHookListeners),
                trace.Cut(states.Run.IterateHookListeners(states.Combat).ToList())
            ),
            Combat = StandIn.For(
                states.Combat,
                nameof(ICombatState.IterateHookListeners),
                trace.Cut(states.Combat.IterateHookListeners().ToList())
            ),
        };
        return cut;
    }
}

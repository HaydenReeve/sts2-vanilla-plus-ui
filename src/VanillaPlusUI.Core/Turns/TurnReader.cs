using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     What a power does at one point of its owner's turn, on every creature that has it.
///     <paramref name="Effects"/> gets the owner and the power's amount as the point comes.
/// </summary>
public sealed record PowerEffect
    (TurnPoint Point, string Power, Func<CreatureState, int, IReadOnlyList<ForecastEffect>> Effects);

/// <summary>
///     What one relic, or one of several separate copies of a power, does at one step.
///     <paramref name="Effects"/> reads the state as the step comes, which only happens while the
///     owner lives. <paramref name="Power"/> names the power it comes from, if it comes from one.
/// </summary>
public sealed record OwnedEffect
    (RoundStep Step, CreatureId Owner, Func<Ledger, IReadOnlyList<ForecastEffect>> Effects, string? Power = null);

/// <summary>
///     Forecasts effects that act at a set point of the round. Within a step, a creature's powers act
///     in the order it gained them, then its relics act in theirs.
/// </summary>
public sealed class TurnReader : IEffectReader
{
    private readonly IReadOnlyList<OwnedEffect> owned;
    private readonly IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> held;
    private readonly ILookup<TurnPoint, PowerEffect> powers;

    /// <summary>
    ///     Creates a reader for <paramref name="powers"/> and <paramref name="owned"/>.
    ///     <paramref name="held"/> lists the powers each creature has as the round begins, in the order it
    ///     gained them. The rest act after those, in the order given here.
    /// </summary>
    public TurnReader(
        IEnumerable<PowerEffect> powers,
        IEnumerable<OwnedEffect> owned,
        IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> held
    )
    {
        this.held = held;
        this.powers = powers.ToLookup(p => p.Point);
        this.owned = owned.ToList();
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState owner = ledger[actor];
        if (!owner.IsAlive)
            return [];

        List<(int Place, IReadOnlyList<ForecastEffect> Effects)>? acting = null;

        foreach (IGrouping<TurnPoint, PowerEffect> point in powers)
        {
            if (point.Key.StepFor(owner.Side) != step)
                continue;

            foreach (PowerEffect power in point)
            {
                if (owner.PowerAmount(power.Power) is var amount and > 0)
                    (acting ??= []).Add((PlaceOf(actor, power.Power), power.Effects(owner, amount)));
            }
        }

        foreach (OwnedEffect effect in owned)
        {
            if (effect.Owner == actor && effect.Step == step)
                (acting ??= []).Add((PlaceOf(actor, effect.Power), effect.Effects(ledger)));
        }

        return acting?.OrderBy(a => a.Place).SelectMany(a => a.Effects) ?? [];
    }

    private int PlaceOf(CreatureId owner, string? power)
    {
        IReadOnlyList<string> order = held.GetValueOrDefault(owner) ?? [];

        for (int i = 0; i < order.Count; i++)
        {
            if (order[i] == power)
                return i;
        }

        return order.Count;
    }
}

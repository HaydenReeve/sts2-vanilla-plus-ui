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
///     owner lives.
/// </summary>
public sealed record OwnedEffect(RoundStep Step, CreatureId Owner, Func<Ledger, IReadOnlyList<ForecastEffect>> Effects);

/// <summary>
///     Forecasts effects that act at a set point of the round.
/// </summary>
public sealed class TurnReader : IEffectReader
{
    private readonly IReadOnlyList<OwnedEffect> owned;
    private readonly ILookup<TurnPoint, PowerEffect> powers;

    /// <summary>
    ///     Creates a reader for <paramref name="powers"/>, then <paramref name="owned"/>, which act in the
    ///     order given.
    /// </summary>
    public TurnReader(IEnumerable<PowerEffect> powers, IEnumerable<OwnedEffect> owned)
    {
        this.powers = powers.ToLookup(p => p.Point);
        this.owned = owned.ToList();
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState owner = ledger[actor];
        if (!owner.IsAlive)
            return [];

        List<ForecastEffect>? effects = null;

        foreach (IGrouping<TurnPoint, PowerEffect> point in powers)
        {
            if (point.Key.StepFor(owner.Side) != step)
                continue;

            foreach (PowerEffect power in point)
            {
                if (owner.PowerAmount(power.Power) is var amount and > 0)
                    (effects ??= []).AddRange(power.Effects(owner, amount));
            }
        }

        foreach (OwnedEffect effect in owned)
        {
            if (effect.Owner == actor && effect.Step == step)
                (effects ??= []).AddRange(effect.Effects(ledger));
        }

        return effects ?? (IEnumerable<ForecastEffect>)[];
    }
}

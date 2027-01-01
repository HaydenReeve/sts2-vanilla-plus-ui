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
    (RoundStep Step, CreatureId Owner, Func<Ledger, IReadOnlyList<ForecastEffect>> Effects, string? Power = null)
{
    /// <summary>
    ///     Which pass of the step it comes in. See <see cref="TurnPoints.Pass"/>.
    /// </summary>
    public int Pass { get; init; }
}

/// <summary>
///     Forecasts effects that act at a set point of the round. Within one pass of a step, a creature's
///     powers act in the order it gained them, then its relics act in theirs. The game leaves pets out
///     of the players' turn, so a pet's <see cref="PowerEffect"/>s don't act in it.
/// </summary>
public sealed class TurnReader : IEffectReader
{
    private readonly Func<CreatureState, IEnumerable<OwnedEffect>>? gained;
    private readonly IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> held;
    private readonly OwnedEffect[] owned;
    private readonly (TurnPoint Point, PowerEffect[] Effects)[] powers;

    /// <summary>
    ///     The powers that still count once the players' next turn starts, or <see langword="null"/> when
    ///     everything does.
    /// </summary>
    public IReadOnlyList<string>? NextTurn { get; init; }

    /// <summary>
    ///     Creates a reader for <paramref name="powers"/> and <paramref name="owned"/>.
    ///     <paramref name="held"/> lists the powers each creature has as the round begins, in the order it
    ///     gained them. The rest act after those, in the order given here. <paramref name="gained"/>
    ///     returns what the powers do that a creature has gained since.
    /// </summary>
    public TurnReader(
        IEnumerable<PowerEffect> powers,
        IEnumerable<OwnedEffect> owned,
        IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> held,
        Func<CreatureState, IEnumerable<OwnedEffect>>? gained = null
    )
    {
        this.gained = gained;
        this.held = held;
        this.powers = powers.GroupBy(p => p.Point).Select(p => (p.Key, p.ToArray())).ToArray();
        this.owned = owned.ToArray();
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        CreatureState owner = ledger[actor];
        if (!owner.IsAlive)
            return [];

        IReadOnlyList<string>? only = step >= RoundStep.PlayerTurnStartBefore ? NextTurn : null;

        List<(int Pass, int Place, IReadOnlyList<ForecastEffect> Effects)>? acting = null;
        bool isLeftOut = owner.OwnerId is not null && step.IsTurnOf(owner.Side);

        foreach ((TurnPoint point, PowerEffect[] effects) in powers)
        {
            if (isLeftOut || point.StepFor(owner.Side) != step)
                continue;

            foreach (PowerEffect power in effects)
            {
                if (only?.Contains(power.Power) == false)
                    continue;

                int amount = owner.PowerAmount(power.Power);
                if (amount == 0 && point.IsSideWide())
                    amount = owner.Removed.GetValueOrDefault(power.Power);

                if (amount > 0)
                    Add(power.Power, point.Pass(owner.Side), power.Effects(owner, amount));
            }
        }

        foreach (OwnedEffect effect in owned)
        {
            if (effect.Owner == actor)
                AddOwned(effect);
        }

        foreach (OwnedEffect effect in gained?.Invoke(owner) ?? [])
            AddOwned(effect);

        return acting?.OrderBy(a => a.Pass).ThenBy(a => a.Place).SelectMany(a => a.Effects) ?? [];

        void AddOwned(OwnedEffect effect)
        {
            if (effect.Step == step && only is null)
                Add(effect.Power, effect.Pass, effect.Effects(ledger));
        }

        void Add(string? power, int pass, IReadOnlyList<ForecastEffect> effects)
        {
            // A power that the round has given comes after those before it, and still ahead of any relic.
            (acting ??= []).Add((pass, power is null ? int.MaxValue : PlaceOf(actor, power), effects));
        }
    }

    private int PlaceOf(CreatureId owner, string power)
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

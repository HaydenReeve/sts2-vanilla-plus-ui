using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     Forecasts the orbs' passives, in slot order, as each player's turn ends. Loop triggers the
///     first orb again as its owner draws their next hand.
/// </summary>
public sealed class OrbReader : IEffectReader
{
    private readonly TurnEffects effects;
    private readonly Func<CreatureId, bool> isHibernateFirst;
    private readonly string loop;
    private readonly OrbEffects orbs;

    /// <inheritdoc cref="InfernoReader.Until"/>
    public RoundStep? Until { get; init; }

    /// <summary>
    ///     Creates a reader for the orbs each player holds. <paramref name="isHibernateFirst"/> says
    ///     whether a player's Hibernate counts down before their Loop acts, which follows the order they
    ///     got the two in.
    /// </summary>
    public OrbReader(OrbEffects orbs, string loop, Func<CreatureId, bool> isHibernateFirst, TurnEffects effects)
    {
        this.orbs = orbs;
        this.loop = loop;
        this.isHibernateFirst = isHibernateFirst;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        return step is RoundStep.PlayerTurnEndActions or RoundStep.PlayerSetUp
            && !(step >= Until)
            && ledger[actor].Orbs is
            {
                Orbs: [_, ..] held,
            }
                ? Triggers(step, actor, held, ledger)
                : [];
    }

    // Apart from Read, where the lambdas' captures would be made at every step.
    private IEnumerable<ForecastEffect> Triggers(
        RoundStep step,
        CreatureId actor,
        ImmutableArray<Orb> held,
        Ledger ledger
    )
    {
        if (step == RoundStep.PlayerTurnEndActions)
            return held.Select(o => orbs.Passives(actor, o, step)).ToList();

        int spent = isHibernateFirst(actor) ? 1 : 0;
        ForecastEffect again = effects.While(
            actor,
            now => now[actor].Orbs is
            {
                Orbs: [var first, ..],
            }
                ? [orbs.Passive(actor, first, null, spent)]
                : []
        );
        return Enumerable.Repeat(again, Math.Max(0, ledger[actor].PowerAmount(loop)));
    }
}

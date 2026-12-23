using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     What an orb's passive does to HP and block.
/// </summary>
public enum OrbPassive
{
    /// <summary>
    ///     Nothing, as with Dark, which only charges its evoke, and Plasma, which gives energy.
    /// </summary>
    None,

    /// <summary>Lightning hits one enemy at random.</summary>
    HitRandom,

    /// <summary>
    ///     Frost gives its owner block, and gives the other players the same while its owner has
    ///     Hibernate.
    /// </summary>
    Block,

    /// <summary>
    ///     Glass hits every enemy, for less each time it triggers.
    /// </summary>
    HitAll,
}

/// <summary>One orb a player holds.</summary>
/// <param name="Source">
///     The adapter's identifier for the kind of orb.
/// </param>
/// <param name="Passive">What its passive does.</param>
/// <param name="Triggers">
///     How many times its passive triggers as the owner's turn ends.
/// </param>
/// <param name="Amount">
///     The passive's amount, with Focus, once it has triggered the given number of times this round.
/// </param>
public sealed record Orb(string Source, OrbPassive Passive, int Triggers, Func<Ledger, int, decimal> Amount);

/// <summary>
///     Forecasts the orbs' passives, in slot order, as each player's turn ends. Loop triggers the
///     first orb again as its owner draws their next hand.
/// </summary>
public sealed class OrbReader : IEffectReader
{
    private readonly TurnEffects effects;
    private readonly string hibernate;
    private readonly string loop;
    private readonly IReadOnlyDictionary<CreatureId, IReadOnlyList<Orb>> orbs;

    /// <summary>
    ///     Creates a reader for the orbs each player holds.
    /// </summary>
    public OrbReader(
        IReadOnlyDictionary<CreatureId, IReadOnlyList<Orb>> orbs,
        string hibernate,
        string loop,
        TurnEffects effects
    )
    {
        this.orbs = orbs;
        this.hibernate = hibernate;
        this.loop = loop;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        if (step is not (RoundStep.PlayerTurnEndActions or RoundStep.PlayerSetUp)
            || !orbs.TryGetValue(actor, out IReadOnlyList<Orb>? held)
            || held.Count == 0)
            return [];

        if (step == RoundStep.PlayerTurnEndActions)
            return held.SelectMany(orb => Enumerable.Range(0, orb.Triggers).Select(past => Trigger(actor, orb, past)));

        Orb first = held[0];
        int loops = ledger[actor].PowerAmount(loop);
        return Enumerable.Range(first.Triggers, Math.Max(0, loops)).Select(past => Trigger(actor, first, past));
    }

    private ForecastEffect Trigger(CreatureId owner, Orb orb, int past)
    {
        return effects.While(
            owner,
            ledger =>
            {
                decimal amount = orb.Amount(ledger, past);
                return amount <= 0m
                    ? []
                    : orb.Passive switch
                    {
                        OrbPassive.HitRandom => [effects.HitRandom(owner, amount, orb.Source)],
                        OrbPassive.HitAll => [effects.HitAll(owner, amount, orb.Source)],
                        OrbPassive.Block => Sharers(owner, ledger)
                            .Select(p => effects.Block(p, amount, orb.Source))
                            .ToList(),
                        _ => [],
                    };
            }
        );
    }

    private IEnumerable<CreatureId> Sharers(CreatureId owner, Ledger ledger)
    {
        return ledger[owner].PowerAmount(hibernate) > 0 ? orbs.Keys.OrderByDescending(p => p == owner) : [owner];
    }
}

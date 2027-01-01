using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     The things a power, relic, orb, or card does to HP and block outside a card play. Each one
///     reads the state as it applies, and does nothing once its owner is dead or the fight is over.
/// </summary>
public sealed class TurnEffects
{
    private readonly ITurnStages stages;

    /// <summary>
    ///     Creates the effects over the game's rules.
    /// </summary>
    public TurnEffects(ITurnStages stages)
    {
        this.stages = stages;
    }

    /// <summary>
    ///     <paramref name="target"/> gains block from <paramref name="source"/>, after the game's
    ///     modifiers. <paramref name="shared"/> marks block that Beacon of Hope passes on.
    ///     <paramref name="cards"/> is how many cards in a hand the amount counts.
    /// </summary>
    public ForecastEffect Block(CreatureId target, decimal amount, string source, bool shared = false, int cards = 0)
    {
        return While(
            target,
            ledger =>
            [
                new GainBlock(target, (int)stages.ModifyBlock(target, amount, ledger), shared, source)
                {
                    Unmodified = amount, Cards = cards,
                },
            ]
        );
    }

    /// <summary>
    ///     <paramref name="owner"/> hits itself, or is hit by nobody when <paramref name="isDealt"/> is
    ///     <see langword="false"/>. What raises the damage that a creature deals leaves such a hit alone.
    /// </summary>
    public ForecastEffect HitSelf(
        CreatureId owner,
        decimal amount,
        string source,
        DamageFlags flags = DamageFlags.Unpowered,
        bool isDealt = true
    )
    {
        return While(owner, _ => [new Hit(new DamageRequest(owner, amount, isDealt ? owner : null, flags, source))]);
    }

    /// <summary>
    ///     <paramref name="owner"/> hits every opponent.
    /// </summary>
    public ForecastEffect HitAll(
        CreatureId owner,
        decimal amount,
        string source,
        DamageFlags flags = DamageFlags.Unpowered
    )
    {
        return While(
            owner,
            ledger =>
            [
                new Hit(
                    Opponents(owner, ledger)
                        .Select(t => new DamageRequest(t, amount, owner, flags, source))
                        .ToList()
                ),
            ]
        );
    }

    /// <summary>
    ///     <paramref name="owner"/> hits <paramref name="target"/>, unless something has killed it.
    /// </summary>
    public ForecastEffect HitOne(CreatureId owner, CreatureId target, decimal amount, string source)
    {
        return While(
            owner,
            ledger => ledger[target].IsAlive
                ? [new Hit(new DamageRequest(target, amount, owner, DamageFlags.Unpowered, source))]
                : []
        );
    }

    /// <summary>
    ///     <paramref name="owner"/> hits one opponent at random. <paramref name="then"/> returns what comes
    ///     after the hit on the one that chance picked, or on nobody. <paramref name="cards"/> is how many
    ///     cards in a hand the amount counts.
    /// </summary>
    public ForecastEffect HitRandom(
        CreatureId owner,
        decimal amount,
        string source,
        Func<IReadOnlyList<CreatureId>, IReadOnlyList<ForecastEffect>>? then = null,
        int cards = 0
    )
    {
        return While(
            owner,
            now => then is not null && Opponents(owner, now).Count == 0
                ? then([])
                :
                [
                    new RandomChoice(
                        ledger => Opponents(owner, ledger),
                        t =>
                        [
                            new Hit(
                                new DamageRequest(t, amount, owner, DamageFlags.Unpowered, source) { Cards = cards }
                            ),
                            .. then?.Invoke([t]) ?? [],
                        ]
                    ),
                ]
        );
    }

    /// <summary>
    ///     <paramref name="owner"/> gains stars, for which <paramref name="blackHole"/> hits every
    ///     opponent for its amount.
    /// </summary>
    public IReadOnlyList<ForecastEffect> HitsForStars(CreatureState owner, string blackHole)
    {
        return owner.PowerAmount(blackHole) is var amount and > 0 ? [HitAll(owner.Id, amount, blackHole)] : [];
    }

    /// <summary>
    ///     <paramref name="owner"/> hits back at <paramref name="dealer"/>, even with its last breath.
    /// </summary>
    public ForecastEffect HitBack(CreatureId owner, CreatureId dealer, decimal amount, string source)
    {
        Hit hit = new(new DamageRequest(dealer, amount, owner, DamageFlags.Unpowered, source));
        return new Deferred(ledger => ledger[dealer].IsAlive ? [hit] : []);
    }

    /// <summary>
    ///     Returns <paramref name="effects"/> as one effect that does nothing unless
    ///     <paramref name="creature"/> lives and the fight continues.
    /// </summary>
    public ForecastEffect While(CreatureId creature, Func<Ledger, IReadOnlyList<ForecastEffect>> effects)
    {
        return new Deferred(ledger => ledger[creature].IsAlive && stages.FightContinues(ledger) ? effects(ledger) : []);
    }

    /// <summary>
    ///     Returns the opponents of <paramref name="owner"/> that can be hit.
    /// </summary>
    public IReadOnlyList<CreatureId> Opponents(CreatureId owner, Ledger ledger)
    {
        Side side = ledger[owner].Side == Side.Enemy ? Side.Player : Side.Enemy;
        return ledger.Alive(side).Select(c => c.Id).Where(t => stages.CanBeHit(t, ledger)).ToList();
    }
}

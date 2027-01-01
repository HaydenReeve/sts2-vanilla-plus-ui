using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     The game's rules for relics that act at a set point of the round, and for powers a creature can
///     hold several separate copies of. The adapter reads every number from the live relic or power.
/// </summary>
public sealed class OwnedRules
{
    private readonly TurnEffects effects;

    /// <summary>
    ///     Creates the rules over <paramref name="effects"/>.
    /// </summary>
    public OwnedRules(TurnEffects effects)
    {
        this.effects = effects;
    }

    /// <summary>
    ///     The owner gains block. <paramref name="cards"/> is how many cards in a hand the amount counts.
    /// </summary>
    public OwnedEffect Block(RoundStep step, CreatureId owner, decimal amount, string source, int cards = 0)
    {
        return new OwnedEffect(step, owner, _ => [effects.Block(owner, amount, source, cards: cards)]);
    }

    /// <summary>
    ///     A summon grows by <paramref name="amount"/> while it lives, and comes back with only that much
    ///     HP when it is dead.
    /// </summary>
    public OwnedEffect Summon(RoundStep step, CreatureId owner, CreatureId summon, int amount, string source)
    {
        return new OwnedEffect(
            step,
            owner,
            _ =>
            [
                new Deferred(ledger => ledger[summon].IsAlive
                    ? [new GainMaxHp(summon, amount, source)]
                    : [new SetMaxHp(summon, amount), new Heal(summon, amount, source, true)]
                ),
            ]
        );
    }

    /// <summary>
    ///     Orichalcum gives block when its owner has none before anything else acts at the end of their
    ///     turn. The block comes after Plating's, so <paramref name="ready"/> names a note that the ledger
    ///     keeps until then.
    /// </summary>
    public IEnumerable<OwnedEffect> Orichalcum(CreatureId owner, decimal amount, string source, string ready)
    {
        yield return new OwnedEffect(
            RoundStep.PlayerTurnEndVeryEarly,
            owner,
            ledger => ledger[owner].Block == 0 ? [new ChangePower(owner, ready, 1)] : []
        );
        yield return new OwnedEffect(
            RoundStep.PlayerTurnEnd,
            owner,
            ledger => ledger[owner].PowerAmount(ready) > 0
                ? [new ChangePower(owner, ready, -1), effects.Block(owner, amount, source)]
                : []
        );
    }

    /// <summary>The owner hits every enemy.</summary>
    public OwnedEffect HitAll(RoundStep step, CreatureId owner, decimal damage, string source)
    {
        return new OwnedEffect(step, owner, _ => [effects.HitAll(owner, damage, source)]);
    }

    /// <summary>
    ///     The owner hits a random enemy. <paramref name="cards"/> is how many cards in a hand the damage
    ///     counts.
    /// </summary>
    public OwnedEffect HitRandom(RoundStep step, CreatureId owner, decimal damage, string source, int cards = 0)
    {
        return new OwnedEffect(step, owner, _ => [effects.HitRandom(owner, damage, source, cards: cards)]);
    }

    /// <summary>
    ///     The owner gains stars, which sets off <paramref name="blackHole"/>.
    /// </summary>
    public OwnedEffect GivesStars(RoundStep step, CreatureId owner, string blackHole)
    {
        return new OwnedEffect(step, owner, ledger => effects.HitsForStars(ledger[owner], blackHole));
    }

    /// <summary>
    ///     Parrying Shield hits a random enemy when its owner still has <paramref name="needed"/> block
    ///     after their turn.
    /// </summary>
    public OwnedEffect ParryingShield(CreatureId owner, decimal needed, decimal damage, string source)
    {
        return new OwnedEffect(
            RoundStep.PlayerAfterTurnEnd,
            owner,
            _ =>
            [
                effects.While(
                    owner,
                    ledger => ledger[owner].Block >= needed ? [effects.HitRandom(owner, damage, source)] : []
                ),
            ]
        );
    }

    /// <summary>
    ///     The owner takes damage after their turn, unless <paramref name="applier"/> has died. Nobody
    ///     deals it when <paramref name="isDealt"/> is <see langword="false"/>.
    /// </summary>
    public OwnedEffect HurtsAfterTurn(
        RoundStep step,
        CreatureId owner,
        CreatureId? applier,
        decimal damage,
        string source,
        bool isDealt = true
    )
    {
        return new OwnedEffect(
            step,
            owner,
            ledger => applier is
                    { } other
                && ledger.Contains(other)
                && !ledger[other].IsAlive
                    ? []
                    : [effects.HitSelf(owner, damage, source, isDealt: isDealt)]
        );
    }

    /// <summary>
    ///     Sandpit kills each of <paramref name="victims"/> as its owner's turn starts, once it has
    ///     counted down from one. Nothing brings them back.
    /// </summary>
    public OwnedEffect Sandpit(CreatureId owner, int turnsLeft, IReadOnlyList<CreatureId> victims, string source)
    {
        return new OwnedEffect(
            RoundStep.EnemyTurnStart,
            owner,
            _ => turnsLeft > 1
                ? []
                : [effects.While(owner, _ => victims.Select(v => new Kill(v, source, true)).ToList())]
        ) { Pass = 1 };
    }

    /// <summary>
    ///     A time limit takes its owner out of the fight as its turn ends, once it has counted down from
    ///     one.
    /// </summary>
    public OwnedEffect TimeLimit(CreatureId owner, int turnsLeft)
    {
        return new OwnedEffect(
            RoundStep.EnemyAfterTurnEnd,
            owner,
            _ => turnsLeft > 1 ? [] : [effects.While(owner, _ => [new Leave(owner)])]
        );
    }

    /// <summary>
    ///     Rampart gives block to each of <paramref name="allies"/> as the players' turn starts.
    /// </summary>
    public OwnedEffect Rampart(CreatureId owner, decimal amount, IReadOnlyList<CreatureId> allies, string source)
    {
        return new OwnedEffect(
            RoundStep.PlayerTurnStart,
            owner,
            _ => allies.Select(a => effects.Block(a, amount, source)).ToList()
        );
    }
}

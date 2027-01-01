using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     A card that hurts its owner when it is still in their hand as their turn ends, such as Burn.
/// </summary>
/// <param name="Source">The adapter's identifier for the card.</param>
/// <param name="Damage">The damage it deals its owner.</param>
/// <param name="Flags">
///     How block and modifiers treat the damage.
/// </param>
/// <param name="Exhausts">Whether the card exhausts afterwards.</param>
public sealed record HandCard(string Source, decimal Damage, DamageFlags Flags, bool Exhausts = false);

/// <summary>
///     The part of a player's hand that acts as their turn ends.
/// </summary>
/// <param name="Exhausted">
///     Counts the cards that exhaust from it before its other cards act, such as Ethereal ones. Everything
///     in the fight has a say in each card.
/// </param>
/// <param name="Cards">
///     The cards that hurt their owner, in hand order.
/// </param>
public sealed record Hand(Func<int> Exhausted, IReadOnlyList<HandCard> Cards);

/// <summary>
///     Forecasts the cards left in each player's hand as their turn ends, after their orbs.
/// </summary>
public sealed class HandReader : IEffectReader
{
    private readonly TurnEffects effects;
    private readonly IReadOnlyDictionary<CreatureId, Hand> hands;
    private readonly Func<CreatureId, Ledger, IReadOnlyList<ForecastEffect>> onExhaust;

    /// <summary>
    ///     Creates a reader for each player's hand. <paramref name="onExhaust"/> returns what the owner's
    ///     powers and relics do each time one of their cards exhausts.
    /// </summary>
    public HandReader(
        IReadOnlyDictionary<CreatureId, Hand> hands,
        Func<CreatureId, Ledger, IReadOnlyList<ForecastEffect>> onExhaust,
        TurnEffects effects
    )
    {
        this.hands = hands;
        this.onExhaust = onExhaust;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        return step == RoundStep.PlayerTurnEndActions && hands.TryGetValue(actor, out Hand? hand)
            ? [Play(actor, hand)]
            : [];
    }

    // Apart from Read, where the lambda's captures would be made at every step.
    private ForecastEffect Play(CreatureId owner, Hand hand)
    {
        return effects.While(owner, ledger => Effects(owner, hand, ledger).ToList());
    }

    /// <summary>
    ///     Returns what the hand does, once the fight has reached it. Its cards go on hitting their owner
    ///     when something that answers them kills the last enemy partway through.
    /// </summary>
    private IEnumerable<ForecastEffect> Effects(CreatureId owner, Hand hand, Ledger now)
    {
        // Few owners do anything when a card exhausts, and only those need the count.
        int exhausted = onExhaust(owner, now).Count > 0 ? hand.Exhausted() : 0;
        for (int i = 0; i < exhausted; i++)
            yield return Exhaust(owner);

        foreach (HandCard card in hand.Cards)
        {
            Hit hit = new(new DamageRequest(owner, card.Damage, owner, card.Flags, card.Source));
            yield return new Deferred(ledger => ledger[owner].IsAlive ? [hit] : []);

            if (card.Exhausts)
                yield return Exhaust(owner);
        }
    }

    private ForecastEffect Exhaust(CreatureId owner)
    {
        return effects.While(owner, ledger => onExhaust(owner, ledger));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Cards;

/// <summary>
///     Forecasts one card as if its owner had just played it. A card whose steps can't be read ends
///     the forecast as not previewed.
/// </summary>
public sealed class CardReader : IEffectReader
{
    private readonly Func<Ledger, bool> fightContinues;
    private readonly CardPlay play;
    private readonly ICardStages stages;

    /// <summary>
    ///     Creates a reader for <paramref name="play"/> over the game's modifiers.
    /// </summary>
    public CardReader(CardPlay play, ICardStages stages, Func<Ledger, bool> fightContinues)
    {
        this.fightContinues = fightContinues;
        this.play = play;
        this.stages = stages;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        if (step != RoundStep.CardPlay || actor != play.Owner)
            return [];

        return play.Steps is null ? [new NotPreviewed(play.CardId)] : play.Steps.SelectMany(Effects);
    }

    private IEnumerable<ForecastEffect> Effects(CardStep step)
    {
        // Each hit finds its targets anew, because the one before it may have killed some.
        int times = step is CardDamage damage ? damage.Hits : 1;
        return Enumerable.Repeat(new Deferred(ledger => ledger[play.Owner].IsAlive ? Aim(step, ledger) : []), times);
    }

    private IReadOnlyList<ForecastEffect> Aim(CardStep step, Ledger ledger)
    {
        return step.Target is CardTarget.One one ? [On(one.Id, step)] :
            step.Target == CardTarget.EveryEnemy ? step is CardDamage damage
                ? [Hit(damage, Enemies(ledger))]
                : Enemies(ledger).Select(e => On(e, step)).ToList() :
            [
                new RandomChoice(Enemies, target => [On(target, step)]),
            ];
    }

    private static IReadOnlyList<CreatureId> Enemies(Ledger ledger)
    {
        return ledger.Alive(Side.Enemy).Select(e => e.Id).ToList();
    }

    /// <summary>
    ///     Applies the step to one creature, unless something before it has killed that creature.
    /// </summary>
    private Deferred On(CreatureId target, CardStep step)
    {
        return step is CardDamage damage
            ? new Deferred(ledger => ledger[target].IsAlive ? [Hit(damage, [target])] : [])
            : Give(step, target, play.CardId, stages, fightContinues);
    }

    /// <summary>
    ///     Gives <paramref name="target"/> the block, power, or maximum HP of <paramref name="step"/>. The
    ///     dead get nothing, and nobody does once the fight is won. <paramref name="source"/> is what the
    ///     receipt names.
    /// </summary>
    public static Deferred Give(
        CardStep step,
        CreatureId target,
        string source,
        ICardStages stages,
        Func<Ledger, bool> fightContinues
    )
    {
        return new Deferred(ledger => step switch
            {
                _ when !ledger[target].IsAlive || !fightContinues(ledger) => [],
                CardBlock block =>
                [
                    new GainBlock(
                        target,
                        stages.ModifyBlock(target, block.Amount, Flags(step, block.Flags), ledger),
                        Source: source
                    ),
                ],
                CardPower power => stages.ModifyPower(
                    new ChangePower(target, power.PowerId, power.Amount) { Applier = power.Applier },
                    step.FromCard,
                    ledger
                ),
                CardMaxHp more => [new GainMaxHp(target, more.Amount, source)],
                _ => throw new InvalidOperationException($"There is no rule for {step}."),
            }
        );
    }

    private Hit Hit(CardDamage damage, IEnumerable<CreatureId> targets)
    {
        CreatureId dealer = damage.Dealer ?? play.Owner;
        DamageFlags flags = Flags(damage, damage.Flags);
        return new Hit(targets.Select(t => new DamageRequest(t, damage.Amount, dealer, flags, play.CardId)).ToList());
    }

    private static DamageFlags Flags(CardStep step, DamageFlags flags)
    {
        return step.FromCard ? flags | DamageFlags.Card : flags;
    }
}

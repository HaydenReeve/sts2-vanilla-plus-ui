using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Writes the receipts of creatures while one forecast runs. The forecast's
///     <see cref="DamageResolver"/> reads the game through this, which passes every stage on and notes
///     what the hit in progress asked.
/// </summary>
public sealed class ReceiptRecorder : IDamageStages
{
    private readonly IReadOnlyList<CreatureId> creatures;
    private readonly List<(CreatureId Receiver, decimal Amount, HpLossPhase Phase)> hpLosses = new();
    /// <summary>
    ///     The creatures that have no receipt, because something in theirs threw.
    /// </summary>
    private readonly HashSet<CreatureId> lost = [];

    private readonly IModifierReader modifiers;
    private readonly Action<Exception>? onFault;
    private readonly Dictionary<CreatureId, Receipt> receipts = new();
    private readonly IDamageStages stages;

    /// <summary>
    ///     Who took the hit in progress ahead of any block, if anyone did.
    /// </summary>
    private CreatureId? ahead;

    /// <summary>
    ///     The state the hit in progress reads. A hit after the creature's death reads it as alive.
    /// </summary>
    private Ledger? read;

    /// <summary>
    ///     The finished receipts, once the forecast finishes.
    /// </summary>
    internal IReadOnlyDictionary<CreatureId, Receipt> Receipts => receipts;

    /// <summary>
    ///     The trails of the branch that a forecast starts from, one for each creature, in the order that
    ///     every branch holds them.
    /// </summary>
    internal IReadOnlyList<Trails> Start => creatures.Select(_ => Trails.Start).ToList();

    /// <summary>
    ///     Creates a recorder for one forecast of <paramref name="creatures"/>, over the game's damage
    ///     stages and what it tells about its modifiers. An exception costs only the receipt it is in, when
    ///     <paramref name="onFault"/> is there to hear of it.
    /// </summary>
    public ReceiptRecorder(
        IReadOnlyList<CreatureId> creatures,
        IDamageStages stages,
        IModifierReader modifiers,
        Action<Exception>? onFault = null
    )
    {
        this.onFault = onFault;
        this.creatures = creatures;
        this.stages = stages;
        this.modifiers = modifiers;
    }

    /// <inheritdoc/>
    public decimal ModifyDamage(DamageRequest request, Ledger ledger)
    {
        hpLosses.Clear();
        read = ledger;
        return stages.ModifyDamage(request, ledger);
    }

    /// <inheritdoc/>
    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        return ahead = stages.RedirectBeforeBlock(request, amount, ledger);
    }

    /// <inheritdoc/>
    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        return stages.RedirectUnblocked(request, amount, ledger);
    }

    /// <inheritdoc/>
    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger,
        out IReadOnlyList<PowerRef> modifiers
    )
    {
        hpLosses.Add((receiver, amount, phase));
        return stages.ModifyHpLost(request, receiver, amount, phase, ledger, out modifiers);
    }

    /// <summary>
    ///     Returns <paramref name="trails"/> with a line for what the hit <paramref name="request"/> asks
    ///     for did to each creature that it did anything to. A hit that changed nothing still shows for
    ///     its target, and one for nothing, as from Doubt, doesn't.
    /// </summary>
    internal IReadOnlyList<Trails> Record(
        IReadOnlyList<Trails> trails,
        DamageRequest request,
        RoundStep step,
        Ledger before,
        Ledger after
    )
    {
        return Each(trails, (id, own) => Record(id, own, request, step, before, after));
    }

    /// <summary>
    ///     Returns <paramref name="trails"/> with a line for what any other <paramref name="effect"/> did
    ///     to each creature. A heal that found no room still shows.
    /// </summary>
    internal IReadOnlyList<Trails> Record(
        IReadOnlyList<Trails> trails,
        ForecastEffect effect,
        RoundStep step,
        Ledger before,
        Ledger after
    )
    {
        return Each(trails, (id, own) => Record(id, own, effect, step, before, after));
    }

    private IReadOnlyList<Trails> Each(IReadOnlyList<Trails> trails, Func<CreatureId, Trails, Trails> record)
    {
        Trails[]? changed = null;

        for (int i = 0; i < trails.Count; i++)
        {
            Trails own = trails[i];

            try
            {
                own = record(creatures[i], trails[i]);
            }
            catch (Exception ex) when (onFault is not null)
            {
                lost.Add(creatures[i]);
                onFault(ex);
            }

            // Most effects reach one creature.
            if (own != trails[i])
                (changed ??= [.. trails])[i] = own;
        }

        return changed ?? trails;
    }

    private Trails Record(
        CreatureId creature,
        Trails trails,
        DamageRequest request,
        RoundStep step,
        Ledger before,
        Ledger after
    )
    {
        CreatureState was = before[creature];
        CreatureState now = after[creature];
        return (was.IsAlive && HasChanged(was, now)) || (request.Target == creature && request.Amount > 0m)
            ? RecordHit(creature, trails, request, step, before, after)
            : trails;
    }

    // Apart from above, where the lambda's captures would be made for every creature.
    private Trails RecordHit(
        CreatureId creature,
        Trails trails,
        DamageRequest request,
        RoundStep step,
        Ledger before,
        Ledger after
    )
    {
        CreatureState was = before[creature];
        CreatureState now = after[creature];
        ReceiptLine line = Line(ReceiptEvent.Hit, request.Source, request.Amount, step, was, now);
        return trails.With(
            line with
            {
                Dealer = request.Dealer,
                Cards = request.Cards,
                Modifiers = modifiers.OfDamage(request, read!),
                OthersBlock = OthersBlock(creature, request, before, after),
                HpModifiers = Modifier.Totals(
                    hpLosses.SelectMany(l => modifiers.OfHpLost(request, l.Receiver, l.Amount, l.Phase, read!))
                ),
            },
            Aftermath(was, now)
        );
    }

    private Trails Record(
        CreatureId creature,
        Trails trails,
        ForecastEffect effect,
        RoundStep step,
        Ledger before,
        Ledger after
    )
    {
        CreatureState was = before[creature];
        CreatureState now = after[creature];

        if (!was.IsAlive && !now.IsAlive)
        {
            return effect is Kill again && again.Target == creature
                ? trails.With(
                    Line(ReceiptEvent.Killed, again.Source, 0m, step, was, now),
                    Aftermath(was, now, again.Above ?? 0)
                )
                : trails.With(null, Aftermath(was, now));
        }

        if (!HasChanged(was, now)
            && !(effect is Heal
                {
                    Amount: > 0,
                } full
                && full.Target == creature
                && was.IsAlive)
            && !(effect is Spare missed && missed.Target == creature))
            return trails;

        return trails.With(
            effect switch
            {
                GainBlock
                {
                    Unmodified:
                    { } unmodified,
                } gain => Line(ReceiptEvent.BlockGained, gain.Source, unmodified, step, was, now) with
                {
                    Cards = gain.Cards, Modifiers = modifiers.OfBlock(creature, unmodified, before),
                },
                GainBlock gain => Line(ReceiptEvent.BlockGained, gain.Source, gain.Amount, step, was, now),
                Heal heal => Line(ReceiptEvent.Healed, heal.Source, heal.Amount, step, was, now),
                GainMaxHp more => Line(ReceiptEvent.Healed, more.Source, more.Amount, step, was, now),
                SetMaxHp => Line(ReceiptEvent.Hit, null, was.Hp - now.Hp, step, was, now),
                Spare spare => Line(ReceiptEvent.Spared, spare.Source, spare.Amount, step, was, now),
                Kill kill => Line(ReceiptEvent.Killed, kill.Source, 0m, step, was, now),
                ClearBlock => Line(ReceiptEvent.BlockCleared, null, 0m, step, was, now),
                _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "The receipt has no line for this."),
            },
            Aftermath(was, now)
        );
    }

    /// <summary>
    ///     Writes each creature's receipt into <see cref="Receipts"/>. It pauses as the forecast does.
    /// </summary>
    internal IEnumerator Write(Ledger start, IReadOnlyList<Branch> outcomes)
    {
        for (int own = 0; own < creatures.Count; own++)
        {
            CreatureId creature = creatures[own];
            if (lost.Contains(creature))
                continue;

            Dictionary<Trail, double> trails = new();

            for (int i = 0; i < outcomes.Count; i++)
            {
                if (ForecastRun.PauseAt(i))
                    yield return null;

                outcomes[i].Trails![own].Add(trails, outcomes[i].Probability);
            }

            ReceiptWriter writer = new(start[creature].Hp, start[creature].Block, trails);
            int seen = 0;

            foreach ((Trail trail, double weight) in trails)
            {
                if (ForecastRun.PauseAt(seen++))
                    yield return null;

                writer.Add(trail, weight);
            }

            receipts[creature] = writer.Finish();
            yield return null;
        }
    }

    /// <summary>
    ///     Returns the block that stopped a part of the hit before it came to <paramref name="creature"/>,
    ///     when the block is another's. A summon shares its owner's.
    /// </summary>
    private int OthersBlock(CreatureId creature, DamageRequest request, Ledger before, Ledger after)
    {
        CreatureId holder = before[request.Target].OwnerId ?? request.Target;
        return creature == holder || creature == ahead ? 0 : before[holder].Block - after[holder].Block;
    }

    private static ReceiptMoment MomentOf(RoundStep step)
    {
        return step switch
        {
            < RoundStep.EnemyTurnStartBefore => ReceiptMoment.PlayerTurnEnd,
            < RoundStep.EnemyActions => ReceiptMoment.EnemyTurnStart,
            RoundStep.EnemyActions => ReceiptMoment.EnemyActions,
            < RoundStep.PlayerTurnStartBefore => ReceiptMoment.EnemyTurnEnd,
            _ => ReceiptMoment.PlayerTurnStart,
        };
    }

    private static bool HasChanged(CreatureState was, CreatureState now)
    {
        return was.Hp != now.Hp || was.Block != now.Block;
    }

    /// <summary>
    ///     Returns how the effect changed the creature's aftermath. Every history of a creature that was
    ///     alive has the same one, and the dead lose the same HP in each of theirs.
    /// </summary>
    private static Func<Aftermath, Aftermath> Aftermath(CreatureState was, CreatureState now, int above = 0)
    {
        return was.IsAlive || now.IsAlive
            ? _ => now.Histories[0].Aftermath
            : past => past.After(was.HpHadItStood - now.HpHadItStood, above);
    }

    private static ReceiptLine Line(
        ReceiptEvent happened,
        string? source,
        decimal amount,
        RoundStep step,
        CreatureState was,
        CreatureState now
    )
    {
        return new ReceiptLine(MomentOf(step), happened, source, (int)amount)
        {
            HpChange = now.Hp - was.Hp,
            BlockChange = now.Block - was.Block,
            HpAfter = now.Hp,
            BlockAfter = now.Block,
        };
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Writes one creature's receipt while one forecast runs. The forecast's
///     <see cref="DamageResolver"/> reads the game through this, which passes every stage on and notes
///     what the hit in progress asked.
/// </summary>
public sealed class ReceiptRecorder : IDamageStages
{
    private readonly List<(CreatureId Receiver, decimal Amount, HpLossPhase Phase)> hpLosses = new();
    private readonly IModifierReader modifiers;
    private readonly IDamageStages stages;
    private readonly bool worst;

    /// <summary>
    ///     The state the hit in progress reads. A hit after the creature's death reads it as alive.
    /// </summary>
    private Ledger? read;

    /// <summary>
    ///     The finished receipt, or <see langword="null"/> until the forecast finishes.
    /// </summary>
    internal Receipt? Receipt { get; private set; }

    internal CreatureId Creature { get; }

    /// <summary>
    ///     Creates a recorder for one forecast, over the game's damage stages and what it tells about its
    ///     modifiers. The receipt tells the worst way the round can go for the creature when
    ///     <paramref name="worst"/> is set, and the likeliest otherwise.
    /// </summary>
    public ReceiptRecorder(CreatureId creature, IDamageStages stages, IModifierReader modifiers, bool worst = false)
    {
        Creature = creature;
        this.worst = worst;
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
        return stages.RedirectBeforeBlock(request, amount, ledger);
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
    ///     for did to the creature, if it did anything. A hit that changed nothing still shows, and one
    ///     for nothing, as from Doubt, doesn't.
    /// </summary>
    internal Trails Record(Trails trails, DamageRequest request, RoundStep step, Ledger before, Ledger after)
    {
        CreatureState was = before[Creature];
        CreatureState now = after[Creature];
        if (!(was.IsAlive && HasChanged(was, now)) && (request.Target != Creature || request.Amount <= 0m))
            return trails;

        ReceiptLine line = Line(ReceiptEvent.Hit, request.Source, request.Amount, step, was, now);
        return trails.With(
            line with
            {
                Dealer = request.Dealer,
                Modifiers = modifiers.OfDamage(request, read!),
                HpModifiers = Modifier.Totals(
                    hpLosses.SelectMany(l => modifiers.OfHpLost(request, l.Receiver, l.Amount, l.Phase, read!))
                ),
            },
            Aftermath(was, now)
        );
    }

    /// <summary>
    ///     Returns <paramref name="trails"/> with a line for what any other <paramref name="effect"/> did
    ///     to the creature. A heal that found no room still shows.
    /// </summary>
    internal Trails Record(Trails trails, ForecastEffect effect, RoundStep step, Ledger before, Ledger after)
    {
        CreatureState was = before[Creature];
        CreatureState now = after[Creature];

        if (!was.IsAlive && !now.IsAlive)
        {
            return effect is Kill again && again.Target == Creature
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
                && full.Target == Creature
                && was.IsAlive))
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
                    Modifiers = modifiers.OfBlock(Creature, unmodified, before),
                },
                GainBlock gain => Line(ReceiptEvent.BlockGained, gain.Source, gain.Amount, step, was, now),
                Heal heal => Line(ReceiptEvent.Healed, heal.Source, heal.Amount, step, was, now),
                GainMaxHp more => Line(ReceiptEvent.Healed, more.Source, more.Amount, step, was, now),
                SetMaxHp => Line(ReceiptEvent.Hit, null, was.Hp - now.Hp, step, was, now),
                Kill kill => Line(ReceiptEvent.Killed, kill.Source, 0m, step, was, now),
                ClearBlock => Line(ReceiptEvent.BlockCleared, null, 0m, step, was, now),
                _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "The receipt has no line for this."),
            },
            Aftermath(was, now)
        );
    }

    /// <summary>
    ///     Writes the receipt of the outcome <paramref name="shown"/>, or of the worst way when the
    ///     recorder was asked for that, into <see cref="Receipt"/>. It pauses as the forecast does.
    /// </summary>
    internal IEnumerator Write(CreatureState start, IReadOnlyList<Branch> outcomes, HpOutcome shown)
    {
        Dictionary<Trail, double> trails = new();

        for (int i = 0; i < outcomes.Count; i++)
        {
            if (ForecastRun.PauseAt(i))
                yield return null;

            outcomes[i].Trails!.Add(trails, outcomes[i].Probability);
        }

        ReceiptWriter writer = new(start, trails, worst ? null : shown);
        int seen = 0;

        foreach ((Trail trail, double weight) in trails)
        {
            if (ForecastRun.PauseAt(seen++))
                yield return null;

            writer.Add(trail, weight);
        }

        Receipt = writer.Finish();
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
            : past => past.After(was.HpHadItStood - now.HpHadItStood, null, above);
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
